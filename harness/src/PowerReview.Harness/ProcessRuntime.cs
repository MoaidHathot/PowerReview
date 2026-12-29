using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PowerReview.Harness;

/// <summary>Bridge for an independent agent loop. One process per assignment;
/// UTF-8 JSON Lines with synchronous tool requests followed by a typed result.</summary>
public sealed class ProcessRuntime(string executable, string[] arguments) : IAgentRuntime
{
    public async Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
    {
        var options = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in arguments) options.ArgumentList.Add(argument);
        using var process = Process.Start(options) ?? throw new IOException("Could not launch agent.");
        // Read so that a full pipe can't stop the agent. Something it leaves running can hold it open, so nobody waits for its end.
        var last = new StringBuilder();
        var errors = ReadErrorsAsync();
        try
        {
            var message = new Dictionary<string, object?>
            {
                ["id"] = assignment.Id, ["role"] = assignment.Role, ["settings"] = assignment.Settings, ["instructions"] = assignment.Instructions,
                ["input"] = ReviewJson.Read<JsonElement>(assignment.Input), ["output_schema"] = ReviewJson.Read<JsonElement>(assignment.OutputSchema),
                ["tools"] = assignment.Tools.Select(t => new { t.Name, t.Description })
            };
            if (assignment.Persona != null) message["persona"] = assignment.Persona;
            if (assignment.Images.Length > 0) message["images"] = assignment.Images;
            await SendAsync(message);
            for (int turn = 0; turn < 256; turn++)
            {
                var line = await process.StandardOutput.ReadLineAsync(ct) ?? throw new IOException("Agent closed without a result." + await LastWordsAsync());
                if (line.Length > 2000000) throw new InvalidDataException("Agent response is too large.");
                using var json = JsonDocument.Parse(line);
                var reply = json.RootElement;
                if (reply.TryGetProperty("result", out var answer))
                {
                    process.StandardInput.Close();
                    await process.WaitForExitAsync(ct);
                    if (process.ExitCode != 0) throw new IOException($"Agent exited with code {process.ExitCode}." + await LastWordsAsync());
                    return new(answer.GetRawText(), reply.TryGetProperty("input_tokens", out var i) ? i.GetInt64() : 0,
                        reply.TryGetProperty("output_tokens", out var o) ? o.GetInt64() : 0);
                }
                var tool = assignment.Tools.SingleOrDefault(t => t.Name == reply.Required("tool"));
                if (tool == null) throw new InvalidOperationException("Agent requested an unavailable capability.");
                try { await SendAsync(new { evidence = ReviewJson.Read<JsonElement>(await tool.Call(reply.GetProperty("arguments"), ct)) }); }
                catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
                {
                    await SendAsync(new { error = e.GetType().Name });
                }
            }
            throw new ReviewLimitException("Process agent exceeded the turn limit.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
        }

        async Task ReadErrorsAsync()
        {
            var buffer = new char[1024];
            for (int n; (n = await process.StandardError.ReadAsync(buffer, ct)) > 0;)
                lock (last)
                {
                    last.Append(buffer, 0, n);
                    if (last.Length > 4000) last.Remove(0, last.Length - 2000);
                }
        }

        // Without them, nobody can tell why an agent gave up.
        async Task<string> LastWordsAsync()
        {
            await Task.WhenAny(errors, Task.Delay(TimeSpan.FromSeconds(2), ct));
            string said;
            lock (last) said = string.Join(' ', last.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).TakeLast(4));
            return said.Length == 0 ? "" : " Its last words: " + (said.Length > 300 ? "…" + said[^300..] : said);
        }

        async Task SendAsync(object message)
        {
            try
            {
                await process.StandardInput.WriteLineAsync(ReviewJson.Write(message).AsMemory(), ct);
                await process.StandardInput.FlushAsync(ct);
            }
            // It has ended already. Reading its output finds that out, and why.
            catch (IOException) { }
        }
    }
}
