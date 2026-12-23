using System.Net;
using System.Net.Http.Headers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Diagnostics;

namespace PowerReview.Core.Providers.AzureDevOps;

internal static class AzureHttp
{
    // Separate headers for every account; pool only transport connections.
    private static readonly SocketsHttpHandler Transport = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
    };

    public static HttpClient Create(string header, string collection, HttpMessageHandler? handler = null)
    {
        var gate = handler == null ? AzureTraffic.For(collection) : new AzureTraffic();
        var client = new HttpClient(new RetryReads(handler ?? Transport, gate), disposeHandler: false)
        {
            // Allow Azure's documented delayed responses and Retry-After waits.
            // The caller's cancellation token still takes precedence.
            Timeout = TimeSpan.FromMinutes(4)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PowerReview/1.0");
        client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(header);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private sealed class RetryReads(HttpMessageHandler inner, AzureTraffic gate) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                await gate.BeforeAsync(request, ct);
                var started = Stopwatch.GetTimestamp();
                var response = await base.SendAsync(request, ct);
                gate.Observe(response, Stopwatch.GetElapsedTime(started));
                if (attempt >= 2 || request.Method != HttpMethod.Get || AzureTraffic.IsDiscovery || (int)response.StatusCode is not (429 or 502 or 503 or 504))
                    return response;
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromMilliseconds(300 << attempt);
                if (delay > TimeSpan.FromSeconds(60)) return response;
                response.Dispose();
                if (delay > TimeSpan.Zero) await AzureTraffic.WaitAsync(delay, ct);
            }
        }
    }
}

/// <summary>Share Azure's backoff signals across provider instances. Only aggregate
/// counters are exposed; never retain request parameters, identities or headers.</summary>
public sealed class AzureTraffic
{
    private static readonly ConcurrentDictionary<string, AzureTraffic> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AsyncLocal<bool> Discovery = new();
    private static readonly AsyncLocal<Action<TimeSpan>?> Delay = new();
    private sealed class Subscription(Action<TimeSpan>? previous) : IDisposable { public void Dispose() => Delay.Value = previous; }
    public static IDisposable ObserveWaits(Action<TimeSpan> credit)
    {
        var previous = Delay.Value;
        Delay.Value = credit;
        return new Subscription(previous);
    }
    internal static async Task WaitAsync(TimeSpan wait, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        await Task.Delay(wait, ct);
        Delay.Value?.Invoke(Stopwatch.GetElapsedTime(started));
    }
    private readonly Lock _gate = new();
    private DateTimeOffset _retryAt, _pauseUntil;
    private long _calls, _searches, _threads, _writes, _pressured;
    internal AzureTraffic() { }
    internal static AzureTraffic For(string collection) => Gates.GetOrAdd(collection.TrimEnd('/'), _ => new());
    internal static bool IsDiscovery => Discovery.Value;
    private sealed class Scope(bool previous) : IDisposable { public void Dispose() => Discovery.Value = previous; }
    public static IDisposable DiscoveryScope()
    {
        var previous = Discovery.Value;
        Discovery.Value = true;
        return new Scope(previous);
    }

    internal async Task BeforeAsync(HttpRequestMessage request, CancellationToken ct)
    {
        while (true)
        {
            TimeSpan delay;
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow;
                delay = _retryAt - now;
                if (IsDiscovery && _pauseUntil > now || delay > TimeSpan.FromSeconds(60))
                    throw new HttpRequestException($"Azure DevOps requested backoff until {(IsDiscovery ? _pauseUntil : _retryAt).LocalDateTime:T}.", null, HttpStatusCode.TooManyRequests);
                if (delay <= TimeSpan.Zero)
                {
                    _calls++;
                    var path = request.RequestUri!.AbsolutePath;
                    if (request.Method != HttpMethod.Get) _writes++;
                    else if (path.EndsWith("/pullrequests", StringComparison.OrdinalIgnoreCase)) _searches++;
                    else if (path.EndsWith("/threads", StringComparison.OrdinalIgnoreCase)) _threads++;
                    return;
                }
            }
            await WaitAsync(delay, ct);
        }
    }

    internal void Observe(HttpResponseMessage response, TimeSpan elapsed = default)
    {
        double Header(string name) => response.Headers.TryGetValues(name, out var values) &&
            double.TryParse(values.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var now = DateTimeOffset.UtcNow;
        var retry = response.Headers.RetryAfter;
        var wait = retry?.Delta ?? retry?.Date - now ?? TimeSpan.Zero;
        var low = response.Headers.Contains("X-RateLimit-Remaining") && Header("X-RateLimit-Limit") > 0 &&
            Header("X-RateLimit-Remaining") <= Header("X-RateLimit-Limit") * .1;
        var delay = Header("X-RateLimit-Delay");
        if (delay > 0 && elapsed > TimeSpan.Zero) Delay.Value?.Invoke(TimeSpan.FromSeconds(Math.Min(delay, elapsed.TotalSeconds)));
        if (response.StatusCode != HttpStatusCode.TooManyRequests && delay <= 0 && !low && wait <= TimeSpan.Zero) return;
        lock (_gate)
        {
            _pressured++;
            if (wait > TimeSpan.Zero && now + wait > _retryAt) _retryAt = now + wait;
            var until = now.AddMinutes(5);
            if (_retryAt > until) until = _retryAt;
            if (until > _pauseUntil) _pauseUntil = until;
        }
    }

    public sealed record Usage(long Requests, long Searches, long Threads, long Writes, long Delays, DateTimeOffset? PausedUntil);
    internal Usage Read()
    {
        lock (_gate) return new(_calls, _searches, _threads, _writes, _pressured, _pauseUntil > DateTimeOffset.UtcNow ? _pauseUntil : null);
    }
    public static Usage Snapshot()
    {
        var all = Gates.Values.Select(g => g.Read()).ToArray();
        return new(all.Sum(s => s.Requests), all.Sum(s => s.Searches), all.Sum(s => s.Threads), all.Sum(s => s.Writes),
            all.Sum(s => s.Delays), all.Max(s => s.PausedUntil));
    }
}
