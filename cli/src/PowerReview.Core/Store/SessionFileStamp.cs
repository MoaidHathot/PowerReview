using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Buffers;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PowerReview.Core.Store;

// Length and last-write alone are not enough: tools can restore mtime and
// ReplaceFile on Windows even preserves the destination's creation timestamp.
internal static class SessionFileStamp
{
    // Windows can read the change times for an entire directory in a single
    // enumeration. Avoid opening hundreds of unchanged JSON files per request.
    // Fall back to per-handle checks on unsupported filesystems.
    public static IEnumerable<(string Path, string? Stamp)> Enumerate(string directory)
    {
        if (OperatingSystem.IsWindows() && WindowsDirectory(directory) is { } files) return files;
        return Directory.EnumerateFiles(directory, "*.json").Select(path => (path, (string?)null));
    }

    private static List<(string, string?)>? WindowsDirectory(string directory)
    {
        const int listDirectory = 1, openExisting = 3, backupSemantics = 0x02000000, fileIdBothDirectoryInfo = 10;
        using var handle = CreateFileW(directory, listDirectory, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var files = new List<(string, string?)>();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (ReadDirectory(handle, fileIdBothDirectoryInfo, buffer, buffer.Length))
            {
                int offset = 0;
                while (true)
                {
                    // FILE_ID_BOTH_DIR_INFO: byte offsets are independent of
                    // pointer width. FileName is UTF-16, not NUL terminated.
                    var entry = MemoryMarshal.Read<DirectoryEntry>(buffer.AsSpan(offset));
                    if (entry.Length <= 0 || entry.Length > buffer.Length - offset - 104) return null;
                    var name = Encoding.Unicode.GetString(buffer, offset + 104, entry.Length);
                    if (!entry.Attributes.HasFlag(FileAttributes.Directory) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        var stamp = entry.Change == 0 || entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ? null
                            : $"w:{entry.Created}:{entry.Written}:{entry.Change}:{entry.Size}";
                        files.Add((Path.Combine(directory, name), stamp));
                    }
                    if (entry.Next == 0) break;
                    if (entry.Next < 104 || entry.Next > buffer.Length - offset - 104) return null;
                    offset += entry.Next;
                }
            }
            return Marshal.GetLastPInvokeError() == 18 ? files : null; // ERROR_NO_MORE_FILES
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    [StructLayout(LayoutKind.Explicit, Size = 104)]
    private struct DirectoryEntry
    {
        [FieldOffset(0)] public int Next;
        [FieldOffset(8)] public long Created;
        [FieldOffset(24)] public long Written;
        [FieldOffset(32)] public long Change;
        [FieldOffset(40)] public long Size;
        [FieldOffset(56)] public FileAttributes Attributes;
        [FieldOffset(60)] public int Length;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, int access, FileShare share, IntPtr security, int creation, int flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadDirectory(SafeFileHandle file, int type, [Out] byte[] info, int size);

    public static string Read(FileStream stream)
    {
        if (OperatingSystem.IsWindows() && GetFileInformationByHandleEx(stream.SafeFileHandle, 0, out var info, 40)
            && info.Change != 0)
            return $"w:{info.Created}:{info.Written}:{info.Change}:{stream.Length}";
        if (OperatingSystem.IsLinux())
        {
            try
            {
                // AT_EMPTY_PATH, STATX_BASIC_STATS: stable Linux UAPI layouts.
                if (statx(stream.SafeFileHandle, "", 0x1000, 0x7ff, out var stat) == 0 && (stat.Mask & 0x380) == 0x380)
                    return $"l:{stat.Inode}:{stat.ChangeSeconds}:{stat.ChangeNanoseconds}:{stat.Size}";
            }
            catch (EntryPointNotFoundException) { } // older libc
        }
        var digest = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        return digest;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct FileBasicInfo
    {
        [FieldOffset(0)] public long Created;
        [FieldOffset(16)] public long Written;
        [FieldOffset(24)] public long Change;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out FileBasicInfo info, uint size);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(96)] public long ChangeSeconds;
        [FieldOffset(104)] public uint ChangeNanoseconds;
    }

    [DllImport("libc")]
    private static extern int statx(SafeFileHandle fd, string path, int flags, uint mask, out Statx stat);
}
