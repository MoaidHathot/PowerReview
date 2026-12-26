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
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in arguments) options.ArgumentList.Add(argument);
        using var process = Process.Start(options) ?? throw new IOException("Could not launch agent.");
        // Read so that a full pipe can't stop the agent. Something it leaves running can hold it open, so nobody waits for its end.
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
        try
        {
            await SendAsync(new
            {
                assignment.Id, assignment.Role, assignment.Settings, assignment.Instructions,
                input = ReviewJson.Read<JsonElement>(assignment.Input), output_schema = ReviewJson.Read<JsonElement>(assignment.OutputSchema),
                tools = assignment.Tools.Select(t => new { t.Name, t.Description })
            });
            for (int turn = 0; turn < 256; turn++)
            {
                var line = await process.StandardOutput.ReadLineAsync(ct) ?? throw new IOException("Agent closed without a result.");
                if (line.Length > 2000000) throw new InvalidDataException("Agent response is too large.");
                using var json = JsonDocument.Parse(line);
                var message = json.RootElement;
                if (message.TryGetProperty("result", out var answer))
                {
                    process.StandardInput.Close();
                    await process.WaitForExitAsync(ct);
                    if (process.ExitCode != 0) throw new IOException($"Agent exited with code {process.ExitCode}.");
                    return new(answer.GetRawText(), message.TryGetProperty("input_tokens", out var i) ? i.GetInt64() : 0,
                        message.TryGetProperty("output_tokens", out var o) ? o.GetInt64() : 0);
                }
                var tool = assignment.Tools.SingleOrDefault(t => t.Name == message.Required("tool"));
                if (tool == null) throw new InvalidOperationException("Agent requested an unavailable capability.");
                try { await SendAsync(new { evidence = ReviewJson.Read<JsonElement>(await tool.Call(message.GetProperty("arguments"), ct)) }); }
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

        async Task SendAsync(object message)
        {
            await process.StandardInput.WriteLineAsync(ReviewJson.Write(message).AsMemory(), ct);
            await process.StandardInput.FlushAsync(ct);
        }
    }
}
