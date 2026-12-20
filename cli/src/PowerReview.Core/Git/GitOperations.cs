using System.Diagnostics;
using System.Text;

namespace PowerReview.Core.Git;

/// <summary>
/// Runs git commands as subprocesses.
/// </summary>
public static class GitOperations
{
    /// <summary>
    /// Run a git command and return stdout.
    /// </summary>
    /// <param name="args">Git arguments (e.g. "status", "--porcelain").</param>
    /// <param name="workingDirectory">Working directory for the command.</param>
    /// <param name="timeoutMs">Timeout in milliseconds.</param>
    /// <returns>Trimmed stdout output.</returns>
    /// <exception cref="GitException">If the command fails.</exception>
    public static async Task<string> RunAsync(
        IEnumerable<string> args,
        string workingDirectory,
        int timeoutMs = 30_000,
        CancellationToken ct = default,
        bool raw = false,
        string? indexFile = null,
        string? input = null,
        int? maxChars = null,
        bool diffExitCode = false,
        bool nonInteractive = false,
        Action<string>? nullTerminatedRecord = null)
    {
        var argsList = args.ToList();
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Child processes must never inherit a live stdio JSON-RPC pipe.
            RedirectStandardInput = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (indexFile != null) psi.Environment["GIT_INDEX_FILE"] = indexFile;
        if (input != null) psi.StandardInputEncoding = new UTF8Encoding(false);
        if (nonInteractive)
        {
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            psi.Environment["GCM_INTERACTIVE"] = "never";
        }

        foreach (var arg in argsList)
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new GitException("Git is not installed or not in PATH.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        var token = timeoutCts.Token;
        var stdoutTask = nullTerminatedRecord == null ? ReadAsync(process.StandardOutput, maxChars, token)
            : ReadRecordsAsync(process.StandardOutput, nullTerminatedRecord, token);
        var stderrTask = process.StandardError.ReadToEndAsync(token);

        try
        {
            if (input != null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), token);
            }
            process.StandardInput.Close();
            await stdoutTask;
            await process.WaitForExitAsync(token);
            await stderrTask;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            ct.ThrowIfCancellationRequested();
            throw new GitException($"Git command timed out after {timeoutMs}ms: git {string.Join(' ', argsList)}");
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            throw;
        }

        if (process.ExitCode != 0 && !(diffExitCode && process.ExitCode == 1))
        {
            throw new GitException(
                $"Git command failed (exit {process.ExitCode}): git {string.Join(' ', argsList)}\n{await stderrTask}");
        }

        var stdout = await stdoutTask;
        return raw ? stdout : stdout.Trim();
    }

    private static async Task<string> ReadRecordsAsync(StreamReader reader, Action<string> accept, CancellationToken ct)
    {
        var buffer = new char[8192];
        var record = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            int start = 0;
            while (Array.IndexOf(buffer, '\0', start, n - start) is var end && end >= 0)
            {
                accept(record.Length == 0 ? new string(buffer, start, end - start) : record.Append(buffer, start, end - start).ToString());
                record.Clear();
                start = end + 1;
            }
            record.Append(buffer, start, n - start);
        }
        if (record.Length != 0) throw new GitException("Truncated Git record.");
        return "";
    }

    internal static async Task<string> ReadAsync(StreamReader reader, int? maxChars, CancellationToken ct)
    {
        if (maxChars == null) return await reader.ReadToEndAsync(ct);
        var result = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            if (result.Length <= maxChars) result.Append(buffer, 0, count);
        if (result.Length > maxChars) throw new GitException($"Git output exceeds {maxChars} characters.");
        return result.ToString();
    }

    /// <summary>
    /// Run a git command, returning success/failure without throwing.
    /// </summary>
    public static async Task<(bool Success, string Stdout, string Stderr)> TryRunAsync(
        IEnumerable<string> args,
        string workingDirectory,
        int timeoutMs = 30_000,
        CancellationToken ct = default)
    {
        try
        {
            var output = await RunAsync(args, workingDirectory, timeoutMs, ct);
            return (true, output, "");
        }
        catch (GitException ex)
        {
            return (false, "", ex.Message);
        }
    }

    /// <summary>
    /// Get the root of the git repository containing the given path.
    /// </summary>
    public static async Task<string> GetRepoRootAsync(string path, CancellationToken ct = default)
    {
        return await RunAsync(["rev-parse", "--show-toplevel"], path, 10_000, ct);
    }

    /// <summary>
    /// Get the current branch name.
    /// </summary>
    public static async Task<string> GetCurrentBranchAsync(string repoPath, CancellationToken ct = default)
    {
        return await RunAsync(["rev-parse", "--abbrev-ref", "HEAD"], repoPath, 10_000, ct);
    }

    /// <summary>
    /// Check if a path is inside a git repository.
    /// </summary>
    public static async Task<bool> IsGitRepoAsync(string path, CancellationToken ct = default)
    {
        var (success, _, _) = await TryRunAsync(["rev-parse", "--is-inside-work-tree"], path, 10_000, ct);
        return success;
    }

    /// <summary>
    /// Clone a repository to the given target directory.
    /// Creates the parent directory if it doesn't exist.
    /// </summary>
    /// <param name="cloneUrl">The remote URL to clone from.</param>
    /// <param name="targetPath">The local path to clone into.</param>
    /// <param name="timeoutMs">Timeout in milliseconds (default 5 minutes for large repos).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The absolute path to the cloned repository root.</returns>
    public static async Task<string> CloneAsync(
        string cloneUrl,
        string targetPath,
        int timeoutMs = 300_000,
        CancellationToken ct = default)
    {
        // Ensure the parent directory exists
        var parentDir = Path.GetDirectoryName(targetPath)
            ?? throw new GitException($"Could not determine parent directory for: {targetPath}");

        Directory.CreateDirectory(parentDir);

        // Run git clone from the parent directory into the target
        await RunAsync(
            ["clone", cloneUrl, targetPath],
            parentDir,
            timeoutMs,
            ct);

        return Path.GetFullPath(targetPath);
    }
}

/// <summary>
/// Exception thrown when a git operation fails.
/// </summary>
public class GitException : Exception
{
    public GitException(string message) : base(message) { }
    public GitException(string message, Exception inner) : base(message, inner) { }
}
