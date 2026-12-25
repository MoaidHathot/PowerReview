using System.Diagnostics;
using System.Text;
using PowerReview.Core.Git;

namespace PowerReview.Harness.PullRequests;

/// <summary>Materialize exact Git objects including staged tree IDs. No user index,
/// checkout filters, hooks, .git directory, symlinks or live branch are involved.</summary>
public static class Playground
{
    public static Task<string> CreateAsync(string root, string revision, TrialEdit[]? edits, CancellationToken ct, string? tempDirectory = null,
        IReviewArtifact? artifact = null)
    {
        if (revision.Length is not (40 or 64) || !revision.All(char.IsAsciiHexDigit))
            throw new ArgumentException("An immutable Git object ID is required.");
        return PrepareAsync(edits, tempDirectory, dir => ExportAsync(root, revision, dir, ct), ct, artifact);
    }

    public static Task<string> CreateScratchAsync(TrialEdit[]? edits, CancellationToken ct, string? tempDirectory = null,
        IReviewArtifact? artifact = null)
    {
        if (edits is not { Length: > 0 } || edits.Any(e => e == null || e.Replace != null))
            throw new ArgumentException("A scratch experiment requires new files only, with no replace field.");
        return PrepareAsync(edits, tempDirectory, null, ct, artifact);
    }

    private static async Task<string> PrepareAsync(TrialEdit[]? edits, string? tempDirectory, Func<string, Task>? export,
        CancellationToken ct, IReviewArtifact? artifact)
    {
        ct.ThrowIfCancellationRequested();
        // An artifact lease already owns a unique directory. Avoid another GUID
        // component on Windows, and keep its marker outside the editable tree.
        string folder;
        if (artifact == null) folder = ReviewScratch.Create(tempDirectory).FullName;
        else
        {
            folder = Path.Combine(artifact.Directory, "files");
            if (Directory.Exists(folder)) throw new IOException("This artifact already contains a playground.");
            Directory.CreateDirectory(folder);
        }
        try
        {
            if (export != null) await export(folder);
            foreach (var edit in edits ?? [])
            {
                var path = LocalPath(folder, edit.Path);
                if (edit.Replace != null)
                {
                    var original = await File.ReadAllTextAsync(path, ct);
                    if (edit.Replace.Length == 0 || original.IndexOf(edit.Replace, StringComparison.Ordinal) < 0 ||
                        original.IndexOf(edit.Replace, StringComparison.Ordinal) != original.LastIndexOf(edit.Replace, StringComparison.Ordinal))
                        throw new ArgumentException("Trial replacement must match exactly once.");
                    await File.WriteAllTextAsync(path, original.Replace(edit.Replace, edit.Content, StringComparison.Ordinal), ct);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                    // Windows PowerShell takes a script for ANSI text unless it is marked.
                    if (export == null && path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) await file.WriteAsync(Encoding.UTF8.GetPreamble(), ct);
                    await file.WriteAsync(Encoding.UTF8.GetBytes(edit.Content), ct);
                }
            }
            return folder;
        }
        catch { Directory.Delete(folder, recursive: true); throw; }
    }

    public static string LocalPath(string folder, string relative)
    {
        if (relative.Contains(':') || relative.Contains('\\') || relative.Split('/').Any(p =>
            p is "" or "." or ".." || p.Equals(".git", StringComparison.OrdinalIgnoreCase) || p.EndsWith(' ') || p.EndsWith('.') ||
            p.Equals("nul", StringComparison.OrdinalIgnoreCase) || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Expected a relative workspace file.");
        return Path.Combine(folder, relative);
    }

    private static async Task ExportAsync(string root, string revision, string folder, CancellationToken ct)
    {
        var listing = await GitOperations.RunAsync(["ls-tree", "-rz", revision], root, raw: true, maxChars: 16_000_000, ct: ct);
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            ArgumentList = { "cat-file", "--batch" }, WorkingDirectory = root, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardError = true, CreateNoWindow = true
        }) ?? throw new IOException("Git could not start.");
        using var stop = ct.Register(() => Kill(git));
        var errors = git.StandardError.ReadToEndAsync(ct);
        try
        {
            using var output = new BufferedStream(git.StandardOutput.BaseStream);
            git.StandardInput.NewLine = "\n";
            long bytes = 0;
            var buffer = new byte[81920];
            foreach (string entry in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                ct.ThrowIfCancellationRequested();
                int tab = entry.IndexOf('\t');
                var meta = entry[..tab].Split(' ');
                if (meta[0] is not ("100644" or "100755")) throw new NotSupportedException("Sandbox requires regular files (no links or submodules).");
                string path = LocalPath(folder, entry[(tab + 1)..]);
                await git.StandardInput.WriteLineAsync(meta[2]);
                await git.StandardInput.FlushAsync(ct);
                var header = new StringBuilder();
                while (output.ReadByte() is int b && b != '\n')
                {
                    if (b < 0 || header.Length >= 128) throw new IOException("Invalid Git object header.");
                    header.Append((char)b);
                }
                var fields = header.ToString().Split(' ');
                if (fields.Length != 3 || fields[0] != meta[2] || fields[1] != "blob" || !long.TryParse(fields[2], out long remaining) ||
                    remaining < 0 || (bytes += remaining) > 512 * 1024 * 1024) throw new IOException("Missing or oversized Git object.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                while (remaining > 0)
                {
                    int count = await output.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
                    if (count <= 0) throw new EndOfStreamException();
                    await file.WriteAsync(buffer.AsMemory(0, count), ct);
                    remaining -= count;
                }
                if (output.ReadByte() != '\n') throw new IOException("Truncated Git object.");
                if (!OperatingSystem.IsWindows() && meta[0] == "100755")
                    File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
            }
            git.StandardInput.Close();
            await git.WaitForExitAsync(ct);
            if (git.ExitCode != 0) throw new IOException(await errors);
        }
        finally { Kill(git); }
    }

    internal static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
