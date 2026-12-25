using System.Diagnostics;
using System.Runtime.Versioning;
using PowerReview.Harness.PullRequests;

namespace PowerReviewer.Tests;

/// <summary>What a program written by an agent can and cannot do. Real processes, no model.</summary>
public sealed class ExperimentTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory().FullName;
    private static readonly Subject Subject = new("v1", "s1", "article", "", [], [], new());
    private static readonly string[] Shell = [SearchPath.Find(["pwsh.exe", "pwsh"]) == null ? "powershell" : "pwsh", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-File", "check.ps1"];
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
        foreach (var command in new[] { Shell, ["powershell", .. Shell[1..]] })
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
        var started = await RunAsync(Shell, "check.ps1", "(Start-Process ping -ArgumentList '-n','90','127.0.0.1' -PassThru -WindowStyle Hidden).Id");
        Assert.True(started.ExitCode == 0 && int.TryParse(started.Output.Trim(), out _), started.Output);
        Assert.DoesNotContain(Process.GetProcesses(), p => p.Id == int.Parse(started.Output.Trim()) && p.ProcessName.Equals("ping", StringComparison.OrdinalIgnoreCase));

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

    [Theory]
    [InlineData(0, "error NU1301: found nothing", null)]
    [InlineData(1, "Program.cs.csproj : error NU1301: Unable to load the service index\nThe build failed. Fix the build errors and run again.", "packages")]
    [InlineData(1, "Program.cs(1,9): error CS0029: Cannot convert\nThe build failed. Fix the build errors and run again.", "build")]
    [InlineData(1, "ParserError: check.ps1:1", "syntax")]
    [InlineData(1, "  File \"check.py\", line 1\nSyntaxError: invalid syntax", "syntax")]
    [InlineData(1, "ModuleNotFoundError: No module named 'requests'", "packages")]
    [InlineData(134, "Unhandled exception. System.InvalidOperationException: boom", null)]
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
    public void ArgumentsArriveAsTheyWere(string argument, string quoted) => Assert.Equal(quoted, ProtectedProcess.Quote(argument));
}
