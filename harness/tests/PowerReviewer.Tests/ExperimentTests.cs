using System.Diagnostics;
using System.Runtime.Versioning;
using PowerReview.Harness.PullRequests;

namespace PowerReviewer.Tests;

/// <summary>What a program written by an agent can and cannot do. Real processes, no model.</summary>
public sealed class ExperimentTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory().FullName;
    private static readonly Subject Subject = new("v1", "s1", "article", "", [], [], new());
    // Exactly what agents are offered here. Windows always has its own PowerShell as well.
    private static readonly string[] Shell = ReviewPolicy.Languages.GetValueOrDefault("powershell") ?? [];
    private static readonly string[][] Shells = [Shell, .. ReviewPolicy.CommandsFor("powershell").Where(command => command[0] == "powershell" && Shell is not ["powershell", ..])];
    public void Dispose() => Directory.Delete(_temp, true);

    private async Task<Measurement> RunAsync(string[] command, string file, string code, bool? guarded = null, int seconds = 60)
    {
        var parent = Path.Combine(_temp, "trials");
        var experiments = new ExperimentRunner(null, new(), new(Runner: "local", Protected: guarded, Seconds: seconds, ScratchRecipes: new() { ["check"] = command }), parent);
        var result = await experiments.RunAsync(Subject, new("check", "What happens?", [new(file, code)]), default);
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        return Assert.Single(result.Measurements);
    }

    [Fact, SupportedOSPlatform("windows")]
    public async Task WindowsRefusesEveryChangeOutsideTheTrialFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var outside = Directory.CreateDirectory(Path.Combine(_temp, "outside")).FullName;
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            'kept' | Set-Content note.txt
            "inside: $(Get-Content note.txt)"
            function Attempt($what, $act) { try { & $act | Out-Null; "${what}: allowed" } catch { "${what}: refused" } }
            Attempt 'file' { 'x' | Set-Content '{{outside}}\file.txt' }
            Attempt 'program' { cmd /c 'echo x> "{{outside}}\program.txt"'; if ($LASTEXITCODE) { throw } }
            Attempt 'environment' { if (!([Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true))) { throw } }
            """;
        foreach (var command in Shells)
        {
            var trial = await RunAsync(command, "check.ps1", script);
            Assert.True(trial.ExitCode == 0, trial.Output);
            Assert.Equal("inside: kept\nfile: refused\nprogram: refused\nenvironment: refused", string.Join('\n', trial.Output.Split('\n', StringSplitOptions.TrimEntries).Take(4)));
            Assert.Empty(Directory.GetFiles(outside));
        }
        // Only somebody who turns the protection off gets a program that can write anywhere.
        var trusted = await RunAsync(Shell, "check.ps1", $"'x' | Set-Content '{outside}\\file.txt'", guarded: false);
        Assert.True(trusted.ExitCode == 0 && File.Exists(Path.Combine(outside, "file.txt")), trusted.Output);
    }

    [Fact, SupportedOSPlatform("windows")]
    public async Task NothingKeepsRunningAndTimeRunningOutIsAResult()
    {
        if (!OperatingSystem.IsWindows()) return;
        // Not even a program that runs with the user's own rights may leave something behind that keeps its folder.
        foreach (bool? guarded in new bool?[] { null, false })
        {
            var started = await RunAsync(Shell, "check.ps1", "(Start-Process ping -ArgumentList '-n','90','127.0.0.1' -PassThru -WindowStyle Hidden).Id", guarded);
            Assert.True(started.ExitCode == 0 && int.TryParse(started.Output.Trim(), out _), started.Output);
            Assert.DoesNotContain(Process.GetProcesses(), p => p.Id == int.Parse(started.Output.Trim()) && p.ProcessName.Equals("ping", StringComparison.OrdinalIgnoreCase));
        }

        var clock = Stopwatch.StartNew();
        var endless = await RunAsync(Shell, "check.ps1", "'first words'; while ($true) { Start-Sleep -Milliseconds 50 }", seconds: 4);
        Assert.Equal(("time", -1), (endless.Problem, endless.ExitCode));
        Assert.Contains("first words", endless.Output);
        Assert.InRange(clock.Elapsed.TotalSeconds, 3, 20);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExperimentRunner(null, new(), new(ScratchRecipes: new() { ["check"] = Shell }), _temp)
            .RunAsync(Subject, new("check", "Stopped by the user", [new("check.ps1", "Start-Sleep 60")]), stop.Token));
    }

    [Fact]
    public async Task ItsFolderDisappearsWhateverIsInIt()
    {
        if (Shell.Length == 0) return;
        // Git makes its files read-only, and Windows doesn't delete those. RunAsync makes sure that nothing is left.
        var run = await RunAsync(Shell, "check.ps1", "git init -q .; 'x' | Set-Content a.txt; git add a.txt; git -c user.name=a -c user.email=a@example.org commit -q -m committed; git log --format=%s");
        Assert.Equal((0, "committed"), (run.ExitCode, run.Output.Trim()));
        if (!OperatingSystem.IsWindows()) return;
        // What a link in it points to isn't part of it.
        var kept = Path.Combine(Directory.CreateDirectory(Path.Combine(_temp, "kept")).FullName, "mine.txt");
        await File.WriteAllTextAsync(kept, "mine");
        File.SetAttributes(kept, FileAttributes.ReadOnly);
        var linked = await RunAsync(Shell, "check.ps1", $"cmd /c mklink /J link '{Path.GetDirectoryName(kept)}'; 'x' | Set-Content a.txt; (Get-Item a.txt).IsReadOnly = $true; Get-Content link/mine.txt", guarded: false);
        Assert.True(linked.ExitCode == 0 && linked.Output.TrimEnd().EndsWith("mine"), linked.Output);
        Assert.True(File.GetAttributes(kept).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(kept, FileAttributes.Normal);
    }

    [Fact, SupportedOSPlatform("windows")]
    public async Task NoWindowOfACheckLandsOnTheUsersScreen()
    {
        if (!OperatingSystem.IsWindows()) return;
        var run = await RunAsync(Shell, "check.ps1", """
            Add-Type -Namespace Check -Name Screen -MemberDefinition @'
            [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
            [DllImport("user32")] public static extern IntPtr GetThreadDesktop(uint thread);
            [DllImport("user32")] public static extern IntPtr GetProcessWindowStation();
            [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool GetUserObjectInformation(IntPtr handle, int index, System.Text.StringBuilder name, int size, out int needed);
            '@
            foreach ($place in [Check.Screen]::GetProcessWindowStation(), [Check.Screen]::GetThreadDesktop([Check.Screen]::GetCurrentThreadId())) {
                $name = [Text.StringBuilder]::new(200); $needed = 0
                [void][Check.Screen]::GetUserObjectInformation($place, 2, $name, 400, [ref]$needed)
                "$name"
            }
            """);
        var place = run.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal((0, 2, "PowerReviewerChecks-" + Environment.ProcessId), (run.ExitCode, place.Length, place[^1]));
        // The clipboard belongs to the station. On the user's own, a check could empty it.
        Assert.NotEqual("WinSta0", place[0]);
    }

    [Fact]
    public async Task PlainCSharpNeedsNoDownloadAndBehavesLikeAnyOtherProgram()
    {
        // Reflection-based JSON is what a program prepared for native compilation would refuse.
        var run = await RunAsync(["dotnet", "run", "--file", "Program.cs"], "Program.cs",
            "System.Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { answer = 6 * 7 }));", seconds: 120);
        Assert.True(run.ExitCode == 0 && run.Problem == null, run.Output);
        Assert.Equal("""{"answer":42}""", run.Output.Trim());
        var broken = await RunAsync(["dotnet", "run", "--file", "Program.cs"], "Program.cs", "int x = \"text\";", seconds: 120);
        Assert.Equal("build", broken.Problem);
        Assert.Contains("CS0029", broken.Output);
    }

    [Fact]
    public async Task AScriptThatRanIntoAnErrorNeverLooksLikeItWorked()
    {
        if (Shell.Length == 0) return;
        foreach (var command in Shells)
        {
            async Task<(int, string?, bool WentOn)> Try(string line)
            {
                var run = await RunAsync(command, "check.ps1", line + "\n'went' + ' on'\n");
                return (run.ExitCode, run.Problem, run.Output.Contains("went on"));
            }
            Assert.Equal((0, null, true), await Try("'fine'"));
            Assert.Equal((1, null, false), await Try("Get-Item ./missing.txt"));
            Assert.Equal((1, "packages", false), await Try("Import-Module PowerReviewer.Missing"));
            Assert.Equal((1, null, false), await Try("throw 'broken'"));
            Assert.Equal((3, null, false), await Try("exit 3"));
            Assert.Equal((1, "syntax", false), await Try("if (1 { 'x'"));
            // Like everywhere else in PowerShell, a program it calls may fail, and a script can decide to carry on.
            Assert.Equal((0, null, true), await Try("git nonsense"));
            Assert.Equal((0, null, true), await Try("$ErrorActionPreference = 'Continue'; Get-Item ./missing.txt"));
        }
    }

    [Theory]
    [InlineData("python", "check.py", "print(1", "import nothing_like_this", "eval('1 +')")]
    [InlineData("javascript", "check.mjs", "const x = ;", "import 'nothing-like-this'", "JSON.parse('{bad')")]
    public async Task OnlyAProgramThatNeverStartedHasASyntaxProblem(string language, string file, string broken, string missing, string rejects)
    {
        if (!ReviewPolicy.Languages.TryGetValue(language, out var command)) return;
        async Task<(bool, string?)> Try(string code) => await RunAsync(command, file, code) is var run ? (run.ExitCode != 0, run.Problem) : default;
        Assert.Equal((true, "syntax"), await Try(broken));
        Assert.Equal((true, "packages"), await Try(missing));
        // This one ran, and what it found out is that the input is refused.
        Assert.Equal((true, null), await Try(rejects));
    }

    [Fact, SupportedOSPlatform("windows")]
    public async Task OutputKeepsItsFirstAndLastWordsAndItsCharacters()
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = (await RunAsync(Shell, "check.ps1", "'the first line'; 1..3000 | % { \"line $_ of many\" }; 'grün, café'; 'the last line'; exit 3")).Output;
        Assert.StartsWith("the first line", output);
        Assert.Contains("bytes left out", output);
        Assert.Contains("grün, café", output);
        Assert.EndsWith("the last line", output.TrimEnd());
        Assert.InRange(output.Length, 4000, 6500);
    }

    [Fact]
    public async Task AgentsAreToldWhetherAnythingHoldsTheirProgramsBack()
    {
        async Task<string> Told(bool? guarded, string? image = null) => Assert.Single(await new ExperimentRunner(null, new(),
            new(Image: image, Protected: guarded, ScratchRecipes: new() { ["check"] = Shell })).ToolsAsync("r1", Subject, default)).Description;
        const string safe = "cannot change anything outside", free = "Nothing holds them back";
        Assert.Contains(OperatingSystem.IsWindows() ? safe : free, await Told(null));
        Assert.Contains(free, await Told(false));
        Assert.Contains(safe, await Told(false, "example/image"));
    }

    [Theory]
    [InlineData(0, "error NU1301: found nothing", null)]
    [InlineData(1, "Program.cs.csproj : error NU1301: Unable to load the service index\nThe build failed. Fix the build errors and run again.", "packages")]
    [InlineData(1, "Program.cs(1,9): error CS0029: Cannot convert\nThe build failed. Fix the build errors and run again.", "build")]
    [InlineData(1, "ParserError: check.ps1:1", "syntax")]
    [InlineData(1, "Import-Module : The specified module 'Pester' was not loaded because no valid module \r\nfile was found in any module directory.", "packages")]
    [InlineData(1, "     | The specified module 'Pester' was not loaded because no valid module file was found in any module\n     | directory.", "packages")]
    [InlineData(1, "  File \"check.py\", line 1\nSyntaxError: invalid syntax", "syntax")]
    [InlineData(1, "ModuleNotFoundError: No module named 'requests'", "packages")]
    [InlineData(134, "Unhandled exception. System.InvalidOperationException: boom", null)]
    [InlineData(-1073741502, "", "start")]
    public void SaysWhyAProgramNeverAnswered(int exitCode, string output, string? problem) =>
        Assert.Equal(problem, Measurement.ProblemOf(exitCode, output));

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "\"\"")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\a folder\", @"""C:\a folder\\""")]
    [InlineData(@"C:\plain\", @"C:\plain\")]
    [SupportedOSPlatform("windows")]
    public void ArgumentsArriveAsTheyWere(string argument, string quoted) => Assert.Equal(quoted, TrialProcess.Quote(argument));
}
