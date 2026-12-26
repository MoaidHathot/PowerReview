using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PowerReviewer.Tests;

public sealed class SearchPathTests : IDisposable
{
    private const string Trial = @"C:\Temp\powerreviewer-qhqirkup.cda\.trial-home\.dotnet\tools";
    private const string Nested = @"D:\work\scratch folder\powerreviewer-2719415b609e490b90acfe4a9f3608b8\.trial-home\.dotnet\tools\";
    private readonly string _temp = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_temp, true);
    private static string Join(params string[] entries) => string.Join(Path.PathSeparator, entries);

    [Fact, SupportedOSPlatform("windows")]
    public void RegisteredEntriesFollowTheProcessOwnAndLeftoversGo()
    {
        if (!OperatingSystem.IsWindows()) return;
        var merged = SearchPath.Merge(Join(@"C:\Windows", Trial, @"C:\Git\cmd\"), Join(@"c:\windows\", "\"C:\\Git\\cmd\"", @"C:\Node"), null,
            Join(@"C:\Users\me\.dotnet\tools", Nested, @"W:\other\dnx-check\.dotnet\tools", @"C:\Node"));
        Assert.Equal(Join(@"C:\Windows", @"C:\Git\cmd\", @"C:\Node", @"C:\Users\me\.dotnet\tools", @"W:\other\dnx-check\.dotnet\tools"), merged);
    }

    [Fact]
    public void FindsTheFirstFileInPathOrderAndIgnoresUnusableEntries()
    {
        string Folder(string name, params string[] files)
        {
            var dir = Directory.CreateDirectory(Path.Combine(_temp, name)).FullName;
            foreach (var file in files) File.WriteAllText(Path.Combine(dir, file), "");
            return dir;
        }
        var path = Join("relative", "", Path.Combine(_temp, "missing"), "\"" + Folder("first tools", "tool.cmd") + "\"", Folder("second", "tool.exe", "tool.cmd"));
        Assert.Equal(Path.Combine(_temp, "first tools", "tool.cmd"), SearchPath.Find(["tool.exe", "tool.cmd"], path));
        Assert.Equal(Path.Combine(_temp, "second", "tool.exe"), SearchPath.Find(["tool.exe"], path));
        Assert.Null(SearchPath.Find(["other.exe"], path));
        Assert.Null(SearchPath.Find(["tool.exe"], ""));
    }

    [Fact, SupportedOSPlatform("windows")]
    public void CleaningKeepsEverythingElseAsItWasWrittenAndSavesACopyFirst()
    {
        if (!OperatingSystem.IsWindows()) return;
        var name = $@"Software\PowerReviewer.Tests-{Guid.NewGuid():N}";
        var backups = Path.Combine(_temp, "saved");
        const string kept = @"%USERPROFILE%\bin;C:\Tools\;;C:\Users\me\.dotnet\tools";
        const string before = $@"%USERPROFILE%\bin;{Trial};C:\Tools\;;{Nested};C:\Users\me\.dotnet\tools";
        using var key = Registry.CurrentUser.CreateSubKey(name);
        string? Raw() => key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        try
        {
            Assert.Equal(0, SearchPath.Clean(key, backups));
            foreach (var kind in new[] { RegistryValueKind.ExpandString, RegistryValueKind.String })
            {
                key.SetValue("Path", before, kind);
                Assert.Equal(2, SearchPath.Clean(key, backups));
                Assert.Equal((kept, kind), (Raw(), key.GetValueKind("Path")));
                Assert.Equal(before, File.ReadAllText(Assert.Single(Directory.GetFiles(backups))));
                Assert.Equal(0, SearchPath.Clean(key, backups));
                Assert.Single(Directory.GetFiles(backups));
                Directory.Delete(backups, true);
            }
            // Without a copy of the old value nothing is changed.
            key.SetValue("Path", before, RegistryValueKind.ExpandString);
            File.WriteAllText(backups, "a file where the folder should be");
            Assert.ThrowsAny<IOException>(() => SearchPath.Clean(key, backups));
            Assert.Equal(before, Raw());
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name); }
    }
}
