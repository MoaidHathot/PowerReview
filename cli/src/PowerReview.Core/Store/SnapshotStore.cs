using System.Security.Cryptography;
using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Store;

public sealed partial class SessionStore
{
    private string SnapshotFolder(string resource)
    {
        ValidateId(resource);
        return Path.Combine(_sessionsDir, ".snapshots", resource);
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Several questions about the same code save the same snapshot at once. Read it while another writer
    // is still putting its identical copy in place, instead of insisting on having the file alone.
    private static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    internal string SaveSnapshot(ReviewSnapshot snapshot)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
        var id = Digest(bytes);
        var folder = SnapshotFolder(snapshot.Resource);
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(folder, id + ".json");
        if (File.Exists(dest) && Digest(ReadShared(dest)) == id) return id;
        var tmp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(tmp, bytes);
            try { File.Move(tmp, dest, false); }
            catch (IOException) when (File.Exists(dest) && Digest(ReadShared(dest)) == id) { }
        }
        finally { File.Delete(tmp); }
        return id;
    }

    internal ReviewSnapshot ReadSnapshot(string resource, string id)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid snapshot ID.");
        var bytes = ReadShared(Path.Combine(SnapshotFolder(resource), id + ".json"));
        if (Digest(bytes) != id) throw new InvalidDataException("Snapshot contents changed.");
        var snapshot = JsonSerializer.Deserialize<ReviewSnapshot>(bytes, JsonOptions);
        if (snapshot == null || snapshot.Resource != resource || snapshot.Workspace != Workspace)
            throw new InvalidDataException("Snapshot does not match this review.");
        return snapshot;
    }
}
