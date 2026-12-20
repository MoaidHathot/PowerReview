using System.Diagnostics;
using System.Text;
using PowerReview.Core.Store;

namespace PowerReview.Core.Git;

/// <summary>
/// An optional long-lived Git object reader for a client host. One process,
/// serialized length-framed requests, and a bounded cache of immutable blobs.
/// Switching repositories, cancellation or a framing error closes the pipe.
/// </summary>
public sealed class GitObjectReader : IDisposable
{
    private const int MaxCachedChars = 4 * 1024 * 1024;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _fifo = new();
    private int _cachedChars;
    private Process? _git;
    private BufferedStream? _output;
    private string? _root;
    private bool _disposed;
    private bool _legacyGit;
    private readonly byte[] _one = new byte[1];
    internal int Starts { get; private set; }
    internal int ContentReads { get; private set; }

    private void Start(string root)
    {
        if (_root == root && _git is { HasExited: false }) return;
        Reset();
        var info = new ProcessStartInfo("git", "cat-file --batch-command")
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try { _git = Process.Start(info) ?? throw new GitException("Could not start git cat-file."); }
        catch (System.ComponentModel.Win32Exception ex) { throw new GitException("Could not start git cat-file.", ex); }
        Starts++;
        _git.BeginErrorReadLine(); // keep stderr draining even for a large packed repository
        _git.StandardInput.NewLine = "\n";
        _output = new BufferedStream(_git.StandardOutput.BaseStream, 16384);
        _root = root;
    }

    private void Reset()
    {
        if (_git != null)
        {
            try { _git.StandardInput.Close(); } catch (IOException) { }
            if (!_git.WaitForExit(250)) Terminate(_git);
            _output?.Dispose();
            _git.Dispose();
        }
        _git = null;
        _output = null;
        _root = null;
        _fifo.Clear();
        _cache.Clear();
        _cachedChars = 0;
    }

    private static void Terminate(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        _gate.Wait();
        try { _disposed = true; Reset(); }
        finally { _gate.Release(); }
    }

    private async Task<T> RunAsync<T>(string root, Func<CancellationToken, Task<T>> work, Func<Task<T>> legacy, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_legacyGit) return await legacy();
            Start(root);
            deadline.CancelAfter(30_000);
            using var registration = deadline.Token.Register(static target => Terminate((Process)target!), _git);
            return await work(deadline.Token);
        }
        catch (Exception ex)
        {
            // Older Git exits with usage status 129 for --batch-command.
            // Retry only this local, read-only operation with traditional cat-file.
            var unsupported = ex is IOException && _git?.WaitForExit(250) == true && _git.ExitCode == 129;
            Reset(); // never reuse a partially consumed frame
            ct.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) throw new GitException("Git object request timed out.", ex);
            if (unsupported)
            {
                _legacyGit = true;
                return await legacy();
            }
            if (ex is IOException) throw new GitException("Git object reader disconnected.", ex);
            throw;
        }
        finally { _gate.Release(); }
    }

    private sealed record Header(string Id, string Kind, long Size);

    private async Task<Header?> CommandAsync(string command, string spec, CancellationToken ct)
    {
        if (spec.AsSpan().ContainsAny('\n', '\r', '\0')) throw new ArgumentException("Invalid Git batch expression.");
        await _git!.StandardInput.WriteLineAsync($"{command} {spec}".AsMemory(), ct);
        await _git.StandardInput.FlushAsync(ct);
        var result = new StringBuilder();
        while (true)
        {
            await _output!.ReadExactlyAsync(_one, ct);
            if (_one[0] == '\n') break;
            if (result.Length > 64 * 1024) throw new GitException("Invalid Git batch header.");
            result.Append((char)_one[0]);
        }
        var line = result.ToString();
        if (line.EndsWith(" missing", StringComparison.Ordinal)) return null;
        var parts = line.Split(' ');
        if (parts.Length != 3 || !long.TryParse(parts[2], out var size) || size < 0) throw new GitException("Invalid Git object header.");
        return new(parts[0], parts[1], size);
    }

    internal Task<bool> HasRevisionsAsync(string root, string[] revisions, CancellationToken ct) => RunAsync(root, async token =>
    {
        foreach (var revision in revisions)
            if (await CommandAsync("info", revision, token) == null) return false;
        return true;
    }, async () =>
    {
        foreach (var revision in revisions)
            if (!(await GitOperations.TryRunAsync(["cat-file", "-e", revision], root, ct: ct)).Success) return false;
        return true;
    }, ct);

    internal sealed record Blob(string? Text, TextWindow? Window);

    internal Task<Blob?> ReadAsync(string root, string revision, string name, int maxChars, CancellationToken ct,
        LineRange? range = null, ReviewReadCache? shared = null, bool cache = true)
    {
        async Task<Blob?> Single()
        {
            var spec = $"{revision}:{name}";
            if (!(await GitOperations.TryRunAsync(["cat-file", "-e", spec], root, ct: ct)).Success)
            {
                await GitOperations.RunAsync(["cat-file", "-e", revision], root, ct: ct);
                return null;
            }
            var text = await GitOperations.RunAsync(["cat-file", "blob", spec], root, ct: ct, raw: true, maxChars: maxChars);
            return range == null ? new(text, null) : new(null, await TextWindow.ReadAsync(new StringReader(text), range, maxChars, ct));
        }
        // Line-oriented batch input cannot represent an embedded newline.
        if (name.AsSpan().ContainsAny('\r', '\n')) return Single();
        return RunAsync(root, token => ReadBatchAsync(revision, name, maxChars, range, token, shared, cache), Single, ct);
    }

    private async Task<Blob?> ReadBatchAsync(string revision, string name, int maxChars, LineRange? range, CancellationToken token,
        ReviewReadCache? shared, bool cache)
    {
        // Resolve the name on every request; never cache a ref, path or missing
        // object. Lookup by returned object ID also shares content across renames.
        var header = await CommandAsync("info", $"{revision}:{name}", token);
        if (header == null)
        {
            if (await CommandAsync("info", revision, token) == null) throw new GitException($"Missing revision: {revision}");
            return null;
        }
        if (header.Kind != "blob") throw new GitException($"Expected a blob: {name}");
        if (header.Size > 4L * maxChars + 4) throw TooLarge(maxChars);
        if (cache && shared != null)
            return await shared.ReadAsync(new { kind = "git-blob", root = Path.GetFullPath(_root!), header.Id, maxChars, range },
                t => ContentsAsync(header, maxChars, range, false, t), token);
        if (cache && _cache.TryGetValue(header.Id, out var cached))
        {
            if (cached.Length > maxChars) throw TooLarge(maxChars);
            return range == null ? new(cached, null) : new(null, await TextWindow.ReadAsync(new StringReader(cached), range, maxChars, token));
        }
        return await ContentsAsync(header, maxChars, range, cache, token);
    }

    private async Task<Blob> ContentsAsync(Header header, int maxChars, LineRange? range, bool cache, CancellationToken token)
    {
        if (await CommandAsync("contents", header.Id, token) != header) throw new GitException("Git object changed during read.");
        ContentReads++;
        using var reader = new StreamReader(new Frame(_output!, header.Size), Encoding.UTF8, true, 16384);
        Blob result;
        if (range == null)
        {
            var text = await GitOperations.ReadAsync(reader, maxChars, token);
            if (cache && text.Length <= MaxCachedChars / 2)
            {
                while (_fifo.Count >= 128 || _cachedChars + text.Length > MaxCachedChars)
                    if (_cache.Remove(_fifo.Dequeue(), out var old)) _cachedChars -= old.Length;
                _fifo.Enqueue(header.Id);
                _cache[header.Id] = text;
                _cachedChars += text.Length;
            }
            result = new(text, null);
        }
        else result = new(null, await TextWindow.ReadAsync(reader, range, maxChars, token));
        await _output!.ReadExactlyAsync(_one, token);
        if (_one[0] != '\n') throw new GitException("Invalid Git object delimiter.");
        return result;
    }

    internal static GitException TooLarge(int limit) => new($"Git output exceeds {limit} characters.");

    // StreamReader may buffer ahead. Constrain it to exactly the advertised
    // number of bytes, not characters (and never include the trailing LF).
    private sealed class Frame(Stream stream, long remaining) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (remaining == 0 || buffer.IsEmpty) return 0;
            var count = await stream.ReadAsync(buffer[..(int)Math.Min(remaining, buffer.Length)], ct);
            if (count == 0) throw new EndOfStreamException();
            remaining -= count;
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
