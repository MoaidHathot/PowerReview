using System.Text.Json;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace PowerReview.Harness.Copilot;

public sealed record CopilotModel(string Id, string Name, string? Vendor, long? Context, long? MaxOutput, string[] Efforts,
    string? DefaultEffort, bool? Vision, bool? Tools, double? Multiplier, string? Policy);

/// <summary>One client per host, a fresh empty Copilot session per assignment.
/// The application tool definitions are the only tools exposed to the agent.</summary>
public sealed class CopilotRuntime(string? executable = null, uint maxToolTurns = 12, string? tempDirectory = null,
    ServiceTimeouts? timeouts = null) : IAgentRuntime, IAsyncDisposable
{
    private readonly SemaphoreSlim _start = new(1);
    private CopilotClient? _client;
    private DirectoryInfo? _scratch;

    public async Task<CopilotModel[]> ListModelsAsync(CancellationToken ct)
    {
        var client = await ClientAsync(ct);
        return (await client.ListModelsAsync(ct)).Select(m => new CopilotModel(m.Id, m.Name ?? m.Id, m.Vendor,
            m.Capabilities?.Limits?.MaxContextWindowTokens, m.Capabilities?.Limits?.MaxOutputTokens,
            m.Id == "auto" ? [] : m.SupportedReasoningEfforts?.ToArray() ?? [], m.DefaultReasoningEffort,
            m.Capabilities?.Supports?.Vision, m.Capabilities?.Supports?.ToolCalls, m.Billing?.Multiplier, m.Policy?.State.ToString())).ToArray();
    }

    private async Task<CopilotClient> ClientAsync(CancellationToken ct)
    {
        await _start.WaitAsync(ct);
        try
        {
            if (_client != null) return _client;
            string path = executable ?? Environment.GetEnvironmentVariable("COPILOT_CLI_PATH") ??
                SearchPath.Find([OperatingSystem.IsWindows() ? "copilot.exe" : "copilot"]) ?? throw new FileNotFoundException(
                    "Copilot CLI isn't in any folder on your PATH. Install it " + (OperatingSystem.IsWindows()
                        ? "with \"winget install GitHub.Copilot\"" : "from https://github.com/github/copilot-cli") +
                    " and try again. If you already have it, set copilot_path in your review profile to its location.");
            _scratch ??= ReviewScratch.Create(tempDirectory);
            var runtime = RuntimeConnection.ForSpawnedStdio(path);
            runtime.BaseDirectory = _scratch.FullName;
            runtime.WorkingDirectory = _scratch.FullName;
            var client = new CopilotClient(new CopilotClientOptions { Mode = CopilotClientMode.Empty, Runtime = runtime });
            try { await client.StartAsync(ct); }
            catch { await client.DisposeAsync(); throw; }
            return _client = client;
        }
        finally { _start.Release(); }
    }

    public async Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
    {
        if (assignment.Settings.Model.Equals("auto", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(assignment.Settings.Effort))
            throw new ArgumentException("Copilot Auto picks its own reasoning level. Choose a specific model or use model default.");
        var client = await ClientAsync(ct);
        var tools = assignment.Tools.Select(tool => CopilotTool.DefineTool(async (string input, CancellationToken token) =>
        {
            try
            {
                var args = ReviewJson.Read<JsonElement>(input);
                return await tool.Call(args, token);
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                return ReviewJson.Write(new { error = e is ArgumentException or ReviewLimitException ? e.Message : $"{tool.Name} unavailable ({e.GetType().Name})" });
            }
        }, toolOptions: new CopilotToolOptions { SkipPermission = true },
            factoryOptions: new AIFunctionFactoryOptions
            {
                Name = tool.Name, Description = "Pass input as a JSON object encoded as a string. " + tool.Description
            })).ToArray();
        var settings = assignment.Settings;
        await using var session = await client.CreateSessionAsync(new CreateSessionOptions
        {
            EnableConfigDiscovery = false, Model = settings.Model,
            Inference = new() { ReasoningEffort = settings.Effort },
            Execution = new() { MaxToolTurns = maxToolTurns },
            Tools = new() { Definitions = tools, AvailableTools = tools.Select(t => t.Name).ToArray() },
            SystemMessage = new()
            {
                Mode = SystemMessageMode.Replace,
                Content = $"You are {assignment.Persona ?? "a PowerReviewer " + assignment.Role}.\n{assignment.Instructions}\n{settings.Instructions}\n" +
                    "Use only the supplied review capabilities. If the provided evidence suffices answer directly. " +
                    $"Use at most {Math.Max(1L, (long)maxToolTurns - 2)} tool turns. Do not repeat unsuccessful calls. " +
                    "Return a single JSON object conforming to this schema, without fences or extra text:\n" + assignment.OutputSchema
            }
        }, ct);
        long inputTokens = 0, outputTokens = 0;
        using var watch = session.On<AssistantUsageEvent>(usage =>
        {
            Interlocked.Add(ref inputTokens, Convert.ToInt64(usage.Data.InputTokens));
            Interlocked.Add(ref outputTokens, Convert.ToInt64(usage.Data.OutputTokens));
        });
        try
        {
            var message = new MessageOptions { Prompt = assignment.Input };
            if (assignment.Images.Length > 0)
                message.Attachments = [.. assignment.Images.Select(image => new AttachmentBlob { Data = image.Data, MimeType = image.MimeType, DisplayName = image.Name })];
            var response = await session.SendAndWaitAsync(message, assignment.Timeout, ct);
            return new(response?.Data.Content ?? "", inputTokens, outputTokens);
        }
        catch (InvalidOperationException e) when (e.Message.Contains("Reached maxToolTurns", StringComparison.Ordinal))
        {
            throw new ReviewLimitException($"Tool turn limit reached for {assignment.Id}.");
        }
        catch (OperationCanceledException)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds((timeouts ?? ServiceTimeouts.Default).CleanupSeconds));
            try { await session.AbortAsync(timeout.Token); } catch (Exception) { /* client disposal also closes the transport */ }
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _start.Dispose();
        if (_client != null) await _client.DisposeAsync();
        if (_scratch != null && _scratch.Exists) _scratch.Delete(true);
    }
}
