using System.Diagnostics;

namespace PowerReviewer.Tests;

/// <summary>An agent that is a program of its own.</summary>
public sealed class ProcessRuntimeTests
{
    [Fact]
    public async Task AnAnswerDoesNotWaitForWhatTheAgentLeavesRunning()
    {
        var note = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        const string answer = """{"result":{"text":"done"}}""";
        string[] agent = OperatingSystem.IsWindows()
            ? ["powershell", "-NoProfile", "-NonInteractive", "-Command", $"[void][Console]::In.ReadLine(); '{answer}'; (Start-Process ping -ArgumentList '-n 45 127.0.0.1' -NoNewWindow -PassThru).Id | Set-Content '{note}'"]
            : ["sh", "-c", $"read job; echo '{answer}'; sleep 45 & echo $! > '{note}'"];
        var clock = Stopwatch.StartNew();
        try
        {
            var response = await new ProcessRuntime(agent[0], agent[1..]).ExecuteAsync(new("a1", "whole", new(), "", "{}", "{}", []), default);
            Assert.Equal("""{"text":"done"}""", response.Content);
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 30);
        }
        finally
        {
            using var left = Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(note)));
            left.Kill();
            File.Delete(note);
        }
    }
}
