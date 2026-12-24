using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Identity.Client;
using Mofta7;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PowerReview.Harness.Sources;

public sealed record ConnectorInfo(string Name, string Transport, bool DisabledInOpenCode, bool RequiresSignIn, string? Missing,
    int CatalogMilliseconds = 40000);
public sealed record ConnectorStatus(string Name, bool Connected, string[] Tools, string? Reason = null, bool NeedsSignIn = false);

/// <summary>Reads a trusted MCP catalog. Only connection definitions are imported.</summary>
public sealed class OpenCodeSources : IContextProvider, IAsyncDisposable
{
    public static readonly string[] Known = ["calendar", "enghub", "m365-copilot", "mail", "me", "teams", "workiq-remote", "zakira-recall", "zakira-replay"];
    private readonly Dictionary<string, Connection> _sources = [];
    public ConnectorInfo[] Connections => _sources.Values.Select(c => c.Info).ToArray();
    public string? Warning { get; }

    public OpenCodeSources(string file, IEnumerable<string> selected, string dataRoot, ServiceTimeouts? timeouts = null)
    {
        if (!File.Exists(file)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!doc.RootElement.TryGetProperty("mcp", out var mcp) || !mcp.TryGetProperty("servers", out var servers)) return;
            foreach (var server in servers.EnumerateObject())
            {
                if (!selected.Contains(server.Name, StringComparer.OrdinalIgnoreCase)) continue;
                try
                {
                    var definition = server.Name == "enghub" ? EngHubRegistration.Import(server.Value) : server.Value.Clone();
                    _sources.Add(server.Name, new(server.Name, definition, dataRoot, timeouts ?? ServiceTimeouts.Default, mcp));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                { Warning = $"Check the definition of {server.Name} in mcp.servers."; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { Warning = "Cannot read mcp.servers in the connection catalog."; }
    }

    public async Task<ConnectorStatus> ProbeAsync(string name, bool interactive, CancellationToken ct)
    {
        if (!_sources.TryGetValue(name, out var client)) return new(name, false, [], Warning ?? "Not configured");
        try
        {
            var tools = (await client.Catalog(interactive, ct)).Keys.ToArray();
            if (tools.Length == 0 && client.Advertised == 0 && client.Info.Transport == "local")
                await client.FinishDiagnosticsAsync(ct);
            return new(name, tools.Length != 0, tools, tools.Length != 0 ? null : client.Advertised == 0
                ? client.SignInChallenge ? "The proxy reported a sign-in challenge and returned no tools. Retest and complete the browser sign-in with your work account."
                : "Server started but returned no tools. Check the upstream connection and sign-in, then retest."
                : "The server is reachable but none of its tools qualify for read-only research.");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return new(name, false, [], e switch
            {
                MsalUiRequiredException or Mofta7Exception { Error: AuthError.InteractionRequired or AuthError.AccountChanged } => "Sign in required",
                Mofta7Exception m => "Authentication: " + m.Error,
                MsalException msal => "Sign-in failed: " + msal.ErrorCode,
                OperationCanceledException or TimeoutException when client.SignInChallenge => "The server reported a sign-in challenge. Retest and complete the browser sign-in with your work account.",
                OperationCanceledException or TimeoutException => client.Client == null
                    ? "Server startup timed out. Check the command or endpoint and retry."
                    : $"The server started, but listing tools timed out after {client.Info.CatalogMilliseconds/1000.0:g}s. Check the upstream connection.",
                ArgumentException or FileNotFoundException => e.Message,
                UnauthorizedAccessException => "Access denied. Check permissions for the configured command and working folder.",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } => "Access denied. Check your account and service permissions.",
                HttpRequestException => "Service unreachable. Check your network and the server URL, then retry.",
                IOException or System.ComponentModel.Win32Exception when client.Info.Transport == "local" =>
                    "The local server could not start or closed its connection. Check its command, working folder and dependencies.",
                _ => "The server did not finish setup. Check its definition and retry."
            }, NeedsSignIn: client.Info.RequiresSignIn && e is (MsalUiRequiredException or
                Mofta7Exception { Error: AuthError.InteractionRequired or AuthError.AccountChanged } or
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized }));
        }
    }

    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct)
    {
        if (_sources.Count == 0) return Task.FromResult<IReadOnlyList<ReviewTool>>([]);
        var names = string.Join(", ", _sources.Keys);
        return Task.FromResult<IReadOnlyList<ReviewTool>>([
            new("mcp_catalog", "Discover read/research operations on one configured source. Input {server, query?}. " +
                "Zakira Replay supports recording/video analysis, frames, transcripts and chapters. Servers: " + names, async (args, token) =>
            {
                var server = Select(args);
                var catalog = await server.ResearchCatalog(token);
                var query = args.Optional("query");
                var matches = catalog.Values.Where(t => query == null || (t.Name + " " + t.Description).Contains(query, StringComparison.OrdinalIgnoreCase));
                return new("catalog:" + server.Info.Name, ReviewJson.Write(new { tools = catalog.Keys, matches = matches.Take(8).Select(t => new { t.Name, t.Description, t.InputSchema }) }));
            }),
            new("mcp_research", "Use an operation from mcp_catalog. Input {server, tool, arguments:{...}}. Cite returned evidence ID, exact URL, document heading or recording time. Never forward internal source or correspondence to public search.",
            async (args, token) =>
            {
                var server = Select(args);
                string tool = args.Required("tool");
                if (!(await server.ResearchCatalog(token)).ContainsKey(tool)) throw new ArgumentException("Select an advertised research tool.");
                var input = args.GetProperty("arguments").EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
                var result = await server.CallAsync(tool, input, token);
                if (result.IsError == true) throw new InvalidOperationException("Research operation failed.");
                var evidence = ConnectorResult.From($"mcp:{server.Info.Name}/{tool}", result, true);
                if (server.Info is { Name: "zakira-replay", Transport: "local" } && tool is "frames" or "frames-result" or "analyze" or "analyze-result" or "sheet")
                    evidence = await ReplayAssets.AttachAsync(server.Client!, evidence, token);
                return evidence;
            }, Cache: false)
        ]);
    }

    private Connection Select(JsonElement args) => _sources.GetValueOrDefault(args.Required("server"))
        ?? throw new ArgumentException("Choose a configured server.");

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _sources.Values) await server.DisposeAsync();
    }

    private sealed class Connection : IAsyncDisposable
    {
        private readonly JsonElement _definition;
        private readonly string _dataRoot;
        private readonly ServiceTimeouts _timeouts;
        private readonly SemaphoreSlim _gate = new(1);
        public ConnectorInfo Info { get; }
        public McpClient? Client { get; private set; }
        public int Advertised { get; private set; }
        private readonly TaskCompletionSource _signInChallenge = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SignInChallenge => _signInChallenge.Task.IsCompleted;
        public async Task FinishDiagnosticsAsync(CancellationToken ct)
        {
            // stdout (the empty catalog) and stderr (the reason) arrive over
            // independent pipes. Give the diagnostic reader a bounded chance to catch up.
            try { await _signInChallenge.Task.WaitAsync(TimeSpan.FromMilliseconds(250), ct); }
            catch (TimeoutException) { }
        }
        private readonly int _startupMs;
        private Dictionary<string, Tool>? _catalog;
        private static readonly Regex Env = new(@"\{env:([A-Za-z0-9_]+)\}");

        public Connection(string name, JsonElement definition, string dataRoot, ServiceTimeouts timeouts, JsonElement mcp)
        {
            _definition = definition;
            _dataRoot = dataRoot;
            _timeouts = timeouts;
            var missing = Env.Matches(definition.GetRawText()).Select(m => m.Groups[1].Value)
                .FirstOrDefault(k => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k)));
            var type = definition.Required("type");
            if (type is not ("local" or "remote")) throw new ArgumentException("Unknown transport");
            int? Delay(JsonElement node, string field) => node.TryGetProperty("timeout",out var t) && t.ValueKind == JsonValueKind.Object &&
                t.TryGetProperty(field,out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var ms) && ms is > 0 and <= 86400000 ? ms : null;
            int Milliseconds(string field) => Delay(definition,field) ?? Delay(mcp,field) ?? timeouts.McpCatalogSeconds * 1000;
            _startupMs = Milliseconds("startup");
            Info = new(name, type, definition.TryGetProperty("disabled", out var d) && d.GetBoolean(),
                type == "remote" && (!definition.TryGetProperty("oauth", out var auth) || auth.ValueKind != JsonValueKind.False), missing, Milliseconds("catalog"));
        }

        private static string Expand(string value) => Env.Replace(value, m => Environment.GetEnvironmentVariable(m.Groups[1].Value)
            ?? throw new ArgumentException("Missing environment variable: " + m.Groups[1].Value));

        private async Task<IClientTransport> Transport(bool interactive, CancellationToken ct)
        {
            if (Info.Missing != null) throw new ArgumentException("Set " + Info.Missing + " first.");
            if (Info.Transport == "local")
            {
                var argv = _definition.GetProperty("command").EnumerateArray().Select(a => Expand(a.GetString()!)).ToArray();
                if (argv.Length == 0) throw new ArgumentException("Missing MCP command.");
                var vars = _definition.TryGetProperty("environment", out var env) ? env.EnumerateObject()
                    .ToDictionary(p => p.Name, p => (string?)Expand(p.Value.GetString()!)) : new Dictionary<string, string?>();
                // The .NET Playwright driver used by Zakira can be packaged without
                // its own Node executable. Prefer the caller's setting, then PATH.
                if (Info.Name.StartsWith("zakira-", StringComparison.Ordinal) && !vars.ContainsKey("PLAYWRIGHT_NODEJS_PATH") &&
                    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PLAYWRIGHT_NODEJS_PATH")))
                {
                    var node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                        .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, OperatingSystem.IsWindows() ? "node.exe" : "node"))
                        .FirstOrDefault(File.Exists);
                    if (node != null) vars["PLAYWRIGHT_NODEJS_PATH"] = node;
                }
                var path = vars.FirstOrDefault(p => p.Key.Equals("PATH", StringComparison.OrdinalIgnoreCase)).Value;
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var cwd = Expand(_definition.Optional("cwd") ?? home);
                if (cwd == "~") cwd = home;
                if (cwd.StartsWith("~/", StringComparison.Ordinal) || cwd.StartsWith("~\\", StringComparison.Ordinal))
                    cwd = Path.Combine(home, cwd[2..]);
                if (!Directory.Exists(cwd))
                    throw new ArgumentException($"Working folder unavailable. Check mcp.servers.{Info.Name}.cwd and its environment variables.");
                return new StdioClientTransport(new() { Name = Info.Name, Command = LocalMcpCommand.Resolve(argv[0], path), Arguments = argv[1..],
                    EnvironmentVariables = vars, WorkingDirectory = cwd,
                    // Never forward server stderr to the UI or the review record.
                    StandardErrorLines = line => {
                        if (line.Contains("401", StringComparison.Ordinal) && line.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("interaction_required", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("InteractiveBrowserCredential", StringComparison.OrdinalIgnoreCase)) _signInChallenge.TrySetResult();
                    } });
            }
            var endpoint = new Uri(Expand(_definition.Required("url")));
            if (endpoint.Scheme != "https") throw new ArgumentException("Use HTTPS for connected sources.");
            var headers = new Dictionary<string, string>();
            if (_definition.TryGetProperty("headers", out var supplied))
                foreach (var header in supplied.EnumerateObject()) headers[header.Name] = Expand(header.Value.GetString()!);
            if (Info.RequiresSignIn)
            {
                if (!_definition.TryGetProperty("oauth", out var oauth) || oauth.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("Configure an Entra public client and loopback redirect in mcp.servers.");
                var metadata = new Uri(Expand(oauth.Required("auth_server_metadata_url")));
                if (metadata.Scheme != "https" || metadata.Host != "login.microsoftonline.com") throw new ArgumentException("Expected an Entra authority.");
                string tenant = metadata.AbsolutePath.Trim('/').Split('/')[0];
                string[] scopes = Expand(oauth.Required("scope")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var redirect = new Uri(Expand(oauth.Required("redirect_uri")));
                var http = await ResearchIdentity.ConnectAsync(Info.Name, endpoint, tenant, Expand(oauth.Required("client_id")),
                    redirect, scopes, _dataRoot, interactive, ct);
                return new HttpClientTransport(new() { Name = Info.Name, Endpoint = endpoint, AdditionalHeaders = headers }, http, null, true);
            }
            return new HttpClientTransport(new() { Name = Info.Name, Endpoint = endpoint, AdditionalHeaders = headers });
        }

        public async Task<Dictionary<string, Tool>> Catalog(bool interactive, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (_catalog != null) return _catalog;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var startup = interactive ? TimeSpan.FromSeconds(_timeouts.SignInSeconds) : TimeSpan.FromMilliseconds(_startupMs);
                timeout.CancelAfter(startup);
                // Let the SDK negotiate older initialize-capable servers. Pinning
                // an initialize version also sets a minimum and rejects valid peers.
                Client ??= await McpClient.CreateAsync(await Transport(interactive, timeout.Token),
                    new McpClientOptions { InitializationTimeout = startup }, cancellationToken: timeout.Token);
                timeout.CancelAfter(Info.CatalogMilliseconds);
                var tools = await Client.ListToolsAsync(cancellationToken: timeout.Token);
                Advertised = tools.Count;
                return _catalog = tools.Select(t => t.ProtocolTool).Where(t => ResearchTool(Info.Name, t)).ToDictionary(t => t.Name);
            }
            finally { _gate.Release(); }
        }

        public async Task<Dictionary<string, Tool>> ResearchCatalog(CancellationToken ct)
        {
            try { return await Catalog(false, ct); }
            catch (Exception e) when (e is MsalUiRequiredException or Mofta7Exception { Error: AuthError.InteractionRequired or AuthError.AccountChanged })
            { throw new ArgumentException($"{Info.Name} needs sign-in under Connections."); }
        }

        public async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> input, CancellationToken ct)
        {
            if (Info.Name == "zakira-replay")
            {
                if (input.Keys.Any(k => k.Contains("cookie", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Use the server's configured access to recordings.");
                // On Windows ffmpeg can block on the active MCP stdio pipe. The same
                // installed Replay package has a one-shot JSON entry point; give it
                // closed stdin. Other installations and tool calls stay on MCP.
                if (OperatingSystem.IsWindows() && tool == "frames" && Info.Transport == "local" &&
                    !_definition.TryGetProperty("environment", out _) && !_definition.TryGetProperty("cwd", out _) &&
                    _definition.GetProperty("command").EnumerateArray().Select(e => e.GetString()).SequenceEqual(
                        ["dnx", "Zakira.Replay", "--yes", "--", "mcp", "serve"]))
                    return await ReplayAssets.CaptureAsync(input, ct);
            }
            return await Client!.CallToolAsync(tool, input, cancellationToken: ct);
        }

        public async ValueTask DisposeAsync()
        {
            if (Client != null) await Client.DisposeAsync();
            _gate.Dispose();
        }
    }

    public static bool ResearchTool(string server, Tool t)
    {
        if (t.Annotations?.DestructiveHint == true) return false;
        if (server == "zakira-replay") return t.Name is "info" or "discover" or "analyze" or "analyze-start" or "analyze-status" or "analyze-result"
            or "frames" or "frames-start" or "frames-status" or "frames-result" or "chapters-build" or "index-query" or "sheet" or "align";
        if (server == "zakira-recall") return t.Name is "web_fetch" or "web_search" or "web_research" or "web_batch_fetch" or "web_search_then_fetch";
        if (t.Annotations?.ReadOnlyHint == false) return false;
        var words = Regex.Replace(t.Name, "([a-z])([A-Z])", "$1_$2").ToLowerInvariant().Split('_', '-', '.');
        if (words.Any(w => w is "delete" or "send" or "post" or "create" or "edit" or "update" or "write" or "remove"
            or "invite" or "forward" or "publish" or "move" or "reply" or "add" or "modify" or "cancel" or "accept" or "decline"
            or "set" or "share" or "upload" or "mark" or "patch" or "replace" or "draft")) return false;
        return t.Annotations?.ReadOnlyHint == true || words.Any(w => w is "get" or "list" or "read" or "search" or "find" or "retrieve"
            or "ask" or "query" or "summarize" or "discover" or "fetch" or "lookup" or "research" or "copilot");
    }
}

internal static class ConnectorResult
{
    public static ToolResult From(string source, CallToolResult result, bool restricted)
    {
        var assets = new List<EvidenceAsset>();
        var text = new List<string>();
        if (result.StructuredContent is { } structured) text.Add(structured.GetRawText());
        foreach (var block in result.Content)
        {
            if (block is TextContentBlock t && !text.Contains(t.Text)) text.Add(t.Text);
            if (block is ImageContentBlock image && image.MimeType is "image/png" or "image/jpeg" or "image/webp" &&
                image.DecodedData.Length <= 4_000_000 && assets.Count < 10)
                assets.Add(new("Frame " + (assets.Count + 1), "image", MimeType: image.MimeType, Data: Convert.ToBase64String(image.DecodedData.Span)));
            if (block is ResourceLinkBlock link) assets.Add(new(link.Title ?? link.Name, "link", link.Uri, link.MimeType, Locator: link.Description));
            if (block is EmbeddedResourceBlock { Resource: TextResourceContents resource })
            {
                text.Add(resource.Text);
                assets.Add(new(resource.Uri, "link", resource.Uri, resource.MimeType));
            }
        }
        foreach (var payload in text.ToArray())
        {
            if (!payload.TrimStart().StartsWith('{')) continue;
            try
            {
                using var json = JsonDocument.Parse(payload);
                var root = json.RootElement;
                if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
                    throw new InvalidOperationException("The connector did not retrieve this source.");
                if (root.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                {
                    var title = root.TryGetProperty("title", out var heading) && heading.ValueKind == JsonValueKind.String ? heading.GetString() : null;
                    assets.Add(new(title ?? "Open source", "link", url.GetString()));
                }
            }
            catch (JsonException) { /* Unstructured text is also valid evidence. */ }
        }
        return new(source, string.Join('\n', text), Private: restricted, Assets: assets.ToArray());
    }
}
