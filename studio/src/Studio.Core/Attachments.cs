using System.Security.Cryptography;
using System.Text;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private const int LargestPicture = 6_000_000, LargestText = 2_000_000, MostAttachments = 8, MostPictures = 6;
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);
    private string AttachmentPath(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigitLower) ? Path.Combine(_files.DirectoryPath, "attachments", id) :
        throw new ArgumentException("Unknown attachment.");

    /// <summary>Keeps a picture or a text for a conversation. What it is depends on its content, not on what it calls itself.</summary>
    private Attachment Attach(string name, byte[] data)
    {
        name = Path.GetFileName(name.Trim()) is { Length: > 0 } given ? given.Length > 120 ? given[..120] : given : "Pasted";
        var mime = PictureType(data);
        if (mime != null && data.Length > LargestPicture) throw new ArgumentException($"{name} is larger than 6 MB. Attach a smaller picture.");
        if (mime == null)
        {
            if (data.Length > LargestText) throw new ArgumentException($"{name} is larger than 2 MB. Attach the part that matters.");
            var text = TextOf(data) ?? throw new ArgumentException($"{name} is neither a picture nor text. Agents can read PNG, JPEG, GIF, WebP and text files.");
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException($"{name} is empty.");
            data = Encoding.UTF8.GetBytes(text);
            mime = Path.GetExtension(name).ToLowerInvariant() is ".md" or ".markdown" ? "text/markdown" : "text/plain";
        }
        var id = Convert.ToHexStringLower(SHA256.HashData(data));
        var path = AttachmentPath(id);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
            finally { File.Delete(temp); }
        }
        return new(id, name, mime, data.Length);
    }

    private static async Task<byte[]> ReadForAttachingAsync(string path, CancellationToken ct) =>
        new FileInfo(path) is { Exists: true } file ? file.Length <= LargestPicture ? await File.ReadAllBytesAsync(path, ct) : throw new ArgumentException($"{file.Name} is too large to attach.") : throw new FileNotFoundException("This file isn't there.");

    private static string? PictureType(byte[] data) =>
        data.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png" :
        data.AsSpan().StartsWith((byte[])[0xFF, 0xD8, 0xFF]) ? "image/jpeg" :
        data.AsSpan().StartsWith("GIF8"u8) ? "image/gif" :
        data.Length > 12 && data.AsSpan().StartsWith("RIFF"u8) && data.AsSpan(8).StartsWith("WEBP"u8) ? "image/webp" : null;

    private static string? TextOf(byte[] data)
    {
        try
        {
            if (data.AsSpan().StartsWith((byte[])[0xFF, 0xFE])) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
            var text = Strict.GetString(data).TrimStart('\uFEFF');
            return text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException) { return null; }
    }

    private object ReadAttachment(string id)
    {
        var path = AttachmentPath(id);
        if (!File.Exists(path)) throw new FileNotFoundException("This attachment isn't here any more.");
        var data = File.ReadAllBytes(path);
        var mime = PictureType(data);
        return new { mime = mime ?? "text/plain", data = mime == null ? null : Convert.ToBase64String(data), text = mime == null ? Encoding.UTF8.GetString(data) : null };
    }

    private Attachment[] AttachedTo(JsonElement args)
    {
        if (!args.TryGetProperty("attachments", out var given) || given.ValueKind != JsonValueKind.Array) return [];
        var attached = ReviewJson.Read<Attachment[]>(given.GetRawText());
        if (attached.Length > MostAttachments) throw new ArgumentException($"Attach up to {MostAttachments} files to one question.");
        foreach (var item in attached) if (!File.Exists(AttachmentPath(item.Id))) throw new ArgumentException($"{item.Name} isn't here any more. Attach it again.");
        return attached;
    }

    // Nobody can tell which conversation an attachment came from: several can share it. It goes when none of them mentions it.
    private void SweepAttachments()
    {
        var folder = Path.Combine(_files.DirectoryPath, "attachments");
        if (!Directory.Exists(folder)) return;
        var left = Directory.EnumerateFiles(folder).Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal)).Select(f => Path.GetFileName(f)!).ToHashSet();
        // Something that was just attached belongs to a question nobody has sent yet.
        left.RemoveWhere(id => File.GetLastWriteTimeUtc(Path.Combine(folder, id)) > DateTime.UtcNow.AddDays(-2));
        foreach (var file in _files.ConversationFiles())
        {
            if (left.Count == 0) return;
            var text = File.ReadAllText(file);
            left.RemoveWhere(text.Contains);
        }
        foreach (var id in left) File.Delete(Path.Combine(folder, id));
    }
}
