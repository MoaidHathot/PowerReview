using System.Runtime.Versioning;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PowerReview.Harness;

/// <summary>Where command-line tools are found. Explorer can start a program without the user's own PATH entries,
/// and a tool can be installed while we run, so the entries registered in Windows count as well.</summary>
public static class SearchPath
{
    // .NET adds the tools folder of every home folder it sees for the first time to the user's registered PATH.
    // Earlier versions gave each C# experiment a new home and deleted it, but the entry stayed.
    private static readonly Regex Leftover = new(@"\\powerreviewer-[^\\]+\\\.trial-home\\\.dotnet\\tools\\?$", RegexOptions.IgnoreCase);
    private const StringSplitOptions Clip = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;

    /// <summary>Full path of the first of these files on PATH, or only on the given one.</summary>
    public static string? Find(string[] files, string? path = null)
    {
        string? In(string? list) => (list ?? "").Split(Path.PathSeparator, Clip).Select(entry => entry.Trim('"'))
            .Where(Path.IsPathFullyQualified).SelectMany(dir => files.Select(file => Path.Combine(dir, file))).FirstOrDefault(File.Exists);
        string? Here() => In(Environment.GetEnvironmentVariable("PATH"));
        return path != null ? In(path) : Here() ?? (Refresh() ? Here() : null);
    }

    /// <summary>For the start of a program: complete PATH, and leave the registered one alone. The first thing a new
    /// .NET SDK does is register its tools folder there. Only the user decides that, not something we happen to run.</summary>
    public static void Prepare()
    {
        Environment.SetEnvironmentVariable("DOTNET_ADD_GLOBAL_TOOLS_TO_PATH", "false");
        Refresh();
    }

    /// <summary>Adds registered entries this process was started without, after its own, and drops the leftovers.</summary>
    public static bool Refresh()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var current = Environment.GetEnvironmentVariable("PATH") ?? "";
            var whole = Merge(current, Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User));
            if (whole == current) return false;
            Environment.SetEnvironmentVariable("PATH", whole);
            return true;
        }
        // An unreadable or oversized PATH is no reason not to start.
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return false; }
    }

    internal static string Merge(params string?[] paths) => string.Join(Path.PathSeparator,
        paths.SelectMany(path => (path ?? "").Split(Path.PathSeparator, Clip)).Where(entry => !Leftover.IsMatch(entry))
            .DistinctBy(entry => entry.Trim('"').TrimEnd('\\', '/'), StringComparer.OrdinalIgnoreCase));

    /// <summary>How many folders of past experiments the user's registered PATH still lists.</summary>
    public static int Leftovers()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        return key == null ? 0 : Registered(key).Count(Leftover.IsMatch);
    }

    /// <summary>Takes them out of the registered PATH, after saving it as it was in this folder.</summary>
    public static int Clean(string backups)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        using var key = Registry.CurrentUser.OpenSubKey("Environment", writable: true);
        var removed = key == null ? 0 : Clean(key, backups);
        if (removed == 0) return 0;
        // Removing a variable nobody has makes .NET tell Explorer and others to read theirs again.
        Environment.SetEnvironmentVariable("POWERREVIEWER_PATH_CLEANED", null, EnvironmentVariableTarget.User);
        Refresh();
        return removed;
    }

    [SupportedOSPlatform("windows")]
    internal static int Clean(RegistryKey key, string backups)
    {
        var entries = Registered(key);
        var kept = entries.Where(entry => !Leftover.IsMatch(entry)).ToArray();
        if (kept.Length == entries.Length) return 0;
        Directory.CreateDirectory(backups);
        File.WriteAllText(Path.Combine(backups, $"PATH before clean-up {DateTime.Now:yyyy-MM-dd HHmmss}.txt"), string.Join(';', entries));
        key.SetValue("Path", string.Join(';', kept), key.GetValueKind("Path"));
        return entries.Length - kept.Length;
    }

    // Entries such as %USERPROFILE%\bin have to go back exactly as they were written.
    [SupportedOSPlatform("windows")]
    private static string[] Registered(RegistryKey key) =>
        key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string path ? path.Split(';') : [];
}
