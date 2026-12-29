using System.Collections.Concurrent;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    // Starting Copilot takes longer than rewording a sentence. Keep it for the next one, but not forever.
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);
    private sealed class Writer(string key, Rewriter desk)
    {
        private int _closed;
        public readonly string Key = key;
        public readonly Rewriter Desk = desk;
        public int Users;
        public long Free;
        public Task CloseAsync() => Interlocked.Exchange(ref _closed, 1) == 0 ? Desk.DisposeAsync().AsTask() : Task.CompletedTask;
    }
    private readonly Lock _writing = new();
    private Writer? _writer;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _rewording = [];

    private Task<Reworded> RewordAsync(string url, string id, JsonElement p, CancellationToken ct) => WriteAsync(url, id, (desk, choice, stop) =>
        desk.RewordAsync(TextOf(p), p.Optional("style") ?? "voice", p.Optional("instruction"), ContextOf(p), choice.Model, choice.Effort, stop), ct);
    private Task<string> ContinueAsync(string url, string id, JsonElement p, CancellationToken ct) => WriteAsync(url, id, (desk, choice, stop) =>
        desk.ContinueAsync(TextOf(p), ContextOf(p), choice.Model, choice.Effort, stop), ct);
    private static string TextOf(JsonElement p) => p.GetProperty("text").GetString() ?? "";
    private static object? ContextOf(JsonElement p) => p.TryGetProperty("context", out var about) && about.ValueKind == JsonValueKind.Object ? about : null;

    private async Task<T> WriteAsync<T>(string url, string id, Func<Rewriter, Writing, CancellationToken, Task<T>> write, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!_rewording.TryAdd(id, stop)) throw new ArgumentException("An AI is working on this text already.");
        Writer? writer = null;
        try
        {
            writer = Borrow(Preview(IsDesk(url) ? null : url, null).Profile);
            return await write(writer.Desk, Settings.Writing!, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw new OperationCanceledException("Stopped."); }
        finally
        {
            _rewording.TryRemove(id, out _);
            if (writer != null) Return(writer);
        }
    }

    private Writer Borrow(ReviewerProfile profile)
    {
        var key = ReviewJson.Hash(new { profile.CopilotPath, profile.Processes, profile.TempDirectory, profile.Agents });
        lock (_writing)
        {
            if (_writer?.Key != key)
            {
                // Whoever still uses the old one disposes it.
                if (_writer is { Users: 0 } old) _ = old.CloseAsync();
                _writer = new(key, new(profile, _files.Reviewer.Services));
            }
            _writer.Users++;
            return _writer;
        }
    }

    private void Return(Writer writer)
    {
        lock (_writing)
        {
            if (--writer.Users > 0) return;
            if (writer == _writer)
            {
                writer.Free = Environment.TickCount64;
                _ = Task.Delay(Patience).ContinueWith(_ => Retire(writer), TaskScheduler.Default);
                return;
            }
        }
        _ = writer.CloseAsync();
    }

    private void Retire(Writer writer)
    {
        lock (_writing)
        {
            if (writer != _writer || writer.Users > 0 || Environment.TickCount64 - writer.Free < Patience.TotalMilliseconds - 1000) return;
            _writer = null;
        }
        _ = writer.CloseAsync();
    }

    private async Task StopWritingAsync()
    {
        foreach (var stop in _rewording.Values) stop.Cancel();
        Writer? writer;
        lock (_writing) (writer, _writer) = (_writer, null);
        if (writer != null) await writer.CloseAsync();
    }
}
