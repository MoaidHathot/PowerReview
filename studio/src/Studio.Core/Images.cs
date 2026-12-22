using System.Diagnostics;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private static async Task<byte[]> ReadImageAsync(Stream stream, CancellationToken ct)
    {
        using var data = new MemoryStream();
        var bytes = new byte[64 * 1024];
        int n;
        while ((n = await stream.ReadAsync(bytes, ct)) > 0)
        {
            if (data.Length + n > 8_000_000) throw new InvalidDataException("Image exceeds 8 MB.");
            data.Write(bytes, 0, n);
        }
        return data.ToArray();
    }

    private async Task<string> ImageAsync(string url, string file, string version, string source, CancellationToken ct)
    {
        source = Uri.UnescapeDataString(source.Split('#', '?')[0]);
        if (source.StartsWith('/') || source.Contains(':') || source.Contains('\\') || source.Contains('\0'))
            throw new ArgumentException("Expected a relative image path.");
        var mime = Path.GetExtension(source).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif",
            _ => throw new ArgumentException("Unsupported image type.")
        };
        byte[] bytes;
        if (IsDocument(url))
        {
            var doc = DocumentFor(url);
            if (version != doc.Version) throw new ArgumentException("The document has changed.");
            var path = Path.GetDirectoryName(doc.Path)!;
            foreach (var part in source.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".") continue;
                if (part == ".." || part.TrimEnd() != part) throw new ArgumentException("Choose an image under the document folder.");
                path = Path.Combine(path, part);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new ArgumentException("Cannot follow an image link.");
            }
            await using var stream = File.OpenRead(path);
            bytes = await ReadImageAsync(stream, ct);
        }
        else
        {
            var session = Session(url);
            var git = session.Git.RepoPath ?? session.Git.WorktreePath;
            if (!session.Review.Iterations.Append(session.Iteration).Any(i => i.SourceCommit == version) ||
                version.Length is not (40 or 64) || !version.All(char.IsAsciiHexDigit)) throw new ArgumentException("Unknown comparison.");
            var root = git ?? AppContext.BaseDirectory;
            var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file.TrimStart('/')) ?? "", source), root);
            var name = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (name.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(name)) throw new ArgumentException("Outside repository.");
            if (!Directory.Exists(git)) bytes = await Reviews.DownloadReviewImageAsync(url, name, version, ct);
            else bytes = await ReadGitImageAsync(git, name, version, ct);
        }
        return "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
    }

    private static async Task<byte[]> ReadGitImageAsync(string git, string name, string version, CancellationToken ct)
    {
        using var proc = Process.Start(new ProcessStartInfo("git")
        {
            ArgumentList = { "cat-file", "blob", version + ":" + name }, WorkingDirectory = git,
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        }) ?? throw new IOException("Cannot load image.");
        try
        {
            var error = proc.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            var bytes = await ReadImageAsync(proc.StandardOutput.BaseStream, ct);
            await proc.WaitForExitAsync(ct);
            await error;
            if (proc.ExitCode != 0) throw new IOException("Image is unavailable at this revision.");
            return bytes;
        }
        finally { if (!proc.HasExited) proc.Kill(true); }
    }
}
