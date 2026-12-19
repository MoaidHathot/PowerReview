using System.Net;
using System.Net.Http.Headers;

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

    public static HttpClient Create(string header, HttpMessageHandler? handler = null)
    {
        var client = new HttpClient(new RetryReads(handler ?? Transport), disposeHandler: false);
        client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(header);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private sealed class RetryReads(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                var response = await base.SendAsync(request, ct);
                if (attempt >= 2 || request.Method != HttpMethod.Get || (int)response.StatusCode is not (429 or 502 or 503 or 504))
                    return response;
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromMilliseconds(300 << attempt);
                if (delay > TimeSpan.FromSeconds(20)) return response;
                response.Dispose();
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            }
        }
    }
}
