using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PowerReview.Harness.Sources;

public sealed record McpSourceSettings(string Name, string[] Tools, string? Command = null, string[]? Arguments = null,
    string? Url = null, Dictionary<string, string>? HeaderEnvironment = null, string[]? Roles = null, bool Private = true);

internal static class LocalMcpCommand
{
    // The Windows MCP transport may use cmd.exe even for a bare executable
    // name. Resolve it before cmd drops an inherited PATH longer than 8191 chars.
    public static string Resolve(string name, string? path = null)
    {
        if (!OperatingSystem.IsWindows() || Path.GetFileName(name) != name) return name;
        string[] names = Path.HasExtension(name) ? [name] : [name + ".exe", name + ".cmd", name + ".bat"];
        path ??= Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var entry in path.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = entry.Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            foreach (var file in names)
            {
                var candidate = Path.Combine(dir, file);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return name;
    }
}

/// <summary>Resolve only explicitly bound, read-only MCP capabilities. A profile owns
/// the server endpoint and the mapping from environment variables to headers.</summary>
public sealed class McpSource(McpSourceSettings settings, ServiceTimeouts? timeouts = null) : IContextProvider, IAsyncDisposable
{
    private McpClient? _client;

    public async Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct)
    {
        if (settings.Tools.Length == 0 || (settings.Command == null) == (settings.Url == null))
            throw new ArgumentException("Choose one MCP transport and at least one tool.");
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        setup.CancelAfter(TimeSpan.FromSeconds((timeouts ?? ServiceTimeouts.Default).McpSetupSeconds));
        _client ??= await McpClient.CreateAsync(Transport(), cancellationToken: setup.Token);
        var catalog = await _client.ListToolsAsync(cancellationToken: setup.Token);
        return settings.Tools.Select(name =>
        {
            var tool = catalog.SingleOrDefault(t => t.Name == name)?.ProtocolTool ??
                throw new InvalidOperationException($"Missing tool {settings.Name}/{name}.");
            if (tool.Annotations?.ReadOnlyHint == false || tool.Annotations?.DestructiveHint == true)
                throw new InvalidOperationException($"Choose read-only context tools: {name}.");
            return new ReviewTool($"{settings.Name}_{name}", $"{tool.Description} Input: {tool.InputSchema}", async (args, token) =>
            {
                var values = args.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
                var result = await _client.CallToolAsync(name, values, cancellationToken: token);
                if (result.IsError == true) throw new InvalidOperationException($"MCP tool {name} failed.");
                return ConnectorResult.From($"mcp:{settings.Name}/{name}", result, settings.Private);
            }, Roles: settings.Roles);
        }).ToArray();
    }

    private IClientTransport Transport()
    {
        if (settings.Command != null)
            return new StdioClientTransport(new() { Name = settings.Name, Command = LocalMcpCommand.Resolve(settings.Command), Arguments = settings.Arguments });
        var uri = new Uri(settings.Url!);
        if (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) throw new ArgumentException("Use HTTPS or localhost for MCP.");
        var headers = settings.HeaderEnvironment?.ToDictionary(e => e.Key,
            e => Environment.GetEnvironmentVariable(e.Value) ?? throw new ArgumentException($"Missing MCP header variable '{e.Value}'."));
        return new HttpClientTransport(new() { Name = settings.Name, Endpoint = uri, AdditionalHeaders = headers });
    }

    public async ValueTask DisposeAsync()
    {
        if (_client != null) await _client.DisposeAsync();
    }
}

public sealed class DocumentationSource(string[] hosts, string[]? roles = null, ServiceTimeouts? timeouts = null) : IContextProvider, IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds((timeouts ?? ServiceTimeouts.Default).HttpSeconds) };
    public void Dispose() => _http.Dispose();

    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ReviewTool>>([new("documentation_read", "Read public documentation {url, offset?} from " +
            string.Join(", ", hosts), async (input, token) =>
        {
            var uri = new Uri(input.Required("url"));
            if (uri.Scheme != "https" || uri.UserInfo.Length != 0 || !uri.IsDefaultPort || !hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Documentation origin is not configured.");
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(2_000_000, token);
            var text = await response.Content.ReadAsStringAsync(token);
            var offset = input.TryGetProperty("offset", out var o) ? Math.Clamp(o.GetInt32(), 0, text.Length) : 0;
            return new(uri.AbsoluteUri, text[offset..], ReviewJson.Hash(text));
        }, Roles: roles)]);
}
