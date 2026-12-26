using System.Diagnostics;

namespace PowerReviewer.Tests;

/// <summary>An agent that is a program of its own.</summary>
public sealed class ProcessRuntimeTests
{
    private static Task<AgentResponse> Run(string[] agent) =>
        new ProcessRuntime(agent[0], agent[1..]).ExecuteAsync(new("a1", "whole", new(), "", "{}", "{}", []), default);

    [Fact]
    public async Task AnAgentThatGivesUpSaysWhy()
    {
        string[] Agent(string windows, string other) => OperatingSystem.IsWindows()
            ? ["powershell", "-NoProfile", "-NonInteractive", "-Command", "[void][Console]::In.ReadLine(); " + windows] : ["sh", "-c", "read job; " + other];
        var silent = await Assert.ThrowsAsync<IOException>(() => Run(Agent("exit 0", "exit 0")));
        Assert.Equal("Agent closed without a result.", silent.Message);
        var spoken = await Assert.ThrowsAsync<IOException>(() => Run(Agent("[Console]::Error.WriteLine('No key for the model.'); exit 3", "echo 'No key for the model.' >&2; exit 3")));
        Assert.Equal("Agent closed without a result. Its last words: No key for the model.", spoken.Message);
        // The usual mistake: it doesn't even start, so nobody reads what it is asked.
        string[] absent = OperatingSystem.IsWindows() ? ["cmd", "/d", "/c", "no-such-agent"] : ["sh", "no-such-agent"];
        for (int attempt = 0; attempt < 3; attempt++)
            Assert.Matches("^Agent closed without a result. Its last words: .*no-such-agent", (await Assert.ThrowsAsync<IOException>(() => Run(absent))).Message);
        var endless = await Assert.ThrowsAsync<IOException>(() => Run(Agent("[Console]::Error.Write(('word ' * 9000) + 'the end'); exit 3", "printf 'word %.0s' $(seq 9000) >&2; printf 'the end' >&2; exit 3")));
        Assert.EndsWith("word the end", endless.Message);
        Assert.InRange(endless.Message.Length, 300, 400);
    }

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
            var response = await Run(agent);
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
