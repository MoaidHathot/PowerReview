using System.Security.Cryptography;
using System.Text;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReviewer.Studio;

/// <summary>Pictures and files in comments. They wait here with their draft and go to Azure when it is submitted.</summary>
public sealed partial class StudioDesk
{
    private const int LargestUpload = 25_000_000;
    // What Azure DevOps lists for pull request comments. It has the last word, and says so when it refuses one.
    private static readonly Dictionary<string, string> Uploadable = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".ico"] = "image/x-icon",
        [".mp4"] = "video/mp4", [".mov"] = "video/quicktime", [".pdf"] = "application/pdf", [".md"] = "text/markdown", [".txt"] = "text/plain", [".csv"] = "text/csv",
        [".docx"] = "application/octet-stream", [".xlsx"] = "application/octet-stream", [".pptx"] = "application/octet-stream",
        [".vsdx"] = "application/octet-stream", [".vsd"] = "application/octet-stream", [".zip"] = "application/zip", [".gz"] = "application/gzip",
    };
    private string UploadPath(string id) => id.Length == 16 && id.All(char.IsAsciiHexDigitLower) ? Path.Combine(_files.DirectoryPath, "uploads", id) :
        throw new ArgumentException("Unknown file.");
    private static string TypeOf(string name) => Uploadable.GetValueOrDefault(Path.GetExtension(name)) ?? "application/octet-stream";

    /// <summary>Keeps a file for a comment. Nothing is sent.</summary>
    private object StageUpload(string name, byte[] data)
    {
        name = Path.GetFileName(name.Trim());
        var kind = Path.GetExtension(name).ToLowerInvariant();
        if (!Uploadable.TryGetValue(kind, out var mime))
            throw new ArgumentException($"Azure DevOps doesn't accept {(kind.Length > 0 ? kind : "this kind of")} files in comments. Pictures, MP4, MOV, PDF, Office files, ZIP, TXT, CSV and MD work. Put code in a code block.");
        if (data.Length == 0) throw new ArgumentException($"{name} is empty.");
        if (data.Length > LargestUpload) throw new ArgumentException($"{name} is larger than 25 MB.");
        if (kind is ".png" or ".jpg" or ".jpeg" or ".gif" && PictureType(data) != mime) throw new ArgumentException($"{name} isn't a {kind[1..].ToUpperInvariant()} picture.");
        // The name becomes part of an address, and of what everybody reads.
        var stem = new StringBuilder();
        foreach (var c in Path.GetFileNameWithoutExtension(name))
            if (char.IsAsciiLetterOrDigit(c) || c == '_') stem.Append(c);
            else if (stem.Length > 0 && stem[^1] != '-') stem.Append('-');
        var safe = stem.ToString().Trim('-') is { Length: > 0 } some ? some[..Math.Min(60, some.Length)] : "file";
        var id = Convert.ToHexStringLower(SHA256.HashData(data))[..16];
        var path = UploadPath(id);
        SweepUploads();
        if (File.Exists(path)) File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
            finally { File.Delete(temp); }
        }
        var label = name.Replace('[', '(').Replace(']', ')');
        return new { id, name, mime, size = data.Length, text = $"{(mime.StartsWith("image/", StringComparison.Ordinal) ? "!" : "")}[{label}](attachment:{id}/{safe}{kind})" };
    }

    private byte[] Upload(string id) => File.Exists(UploadPath(id)) ? File.ReadAllBytes(UploadPath(id)) :
        throw new ReviewServiceException("A file in this comment isn't on this computer any more. Attach it again.");

    private object ReadUpload(string id, string name) => new { mime = TypeOf(name), data = Convert.ToBase64String(Upload(id)) };

    private async Task<object> RemoteFileAsync(string url, string source, CancellationToken ct)
    {
        var (name, data) = await Reviews.DownloadAttachmentAsync(url, source, LargestUpload, ct);
        // A picture is what its bytes say. Anything else keeps the type of its name.
        return new { name, mime = PictureType(data) ?? (TypeOf(name) is var type && type.StartsWith("image/", StringComparison.Ordinal) ? "application/octet-stream" : type), data = Convert.ToBase64String(data) };
    }

    /// <summary>A draft can wait for a long time, so only what no saved review mentions any more goes.</summary>
    private void SweepUploads()
    {
        var folder = Path.Combine(_files.DirectoryPath, "uploads");
        if (!Directory.Exists(folder)) return;
        var left = Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f).Length == 0 && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30))
            .Select(f => Path.GetFileName(f)!).ToHashSet();
        if (left.Count == 0) return;
        foreach (var item in _sessions.List())
            if (_sessions.Load(item.Id) is { } session)
                foreach (var body in session.DraftOperations.Values.Concat(session.DeletedDrafts.Values).SelectMany(d => (d.Edits ?? []).Select(e => e.Body).Append(d.Body).Append(d.OriginalBody)))
                    foreach (var (id, _) in DraftFiles.In(body)) left.Remove(id);
        foreach (var id in left) File.Delete(Path.Combine(folder, id));
    }
}
