using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PowerReview.Harness.Sources;

public sealed record ConnectorInfo(string Name, string Transport, bool DisabledInOpenCode, bool RequiresSignIn, string? Missing);
public sealed record ConnectorStatus(string Name, bool Connected, string[] Tools, string? Reason = null);

/// <summary>Reads the user's global OpenCode V2 configuration, never a checkout's configuration or token store.</summary>
public sealed class OpenCodeSources : IContextProvider, IAsyncDisposable
{
    public static readonly string[] Known = ["calendar", "enghub", "m365-copilot", "mail", "me", "teams", "workiq-remote", "zakira-recall", "zakira-replay"];
    private readonly Dictionary<string, Connection> _sources = [];
    public ConnectorInfo[] Connections => _sources.Values.Select(c => c.Info).ToArray();

    public OpenCodeSources(string file, IEnumerable<string> selected, string dataRoot)
    {
        if (!File.Exists(file)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(file), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (!doc.RootElement.TryGetProperty("mcp", out var mcp) || !mcp.TryGetProperty("servers", out var servers)) return;
        foreach (var server in servers.EnumerateObject())
        {
            if (!selected.Contains(server.Name, StringComparer.OrdinalIgnoreCase)) continue;
            _sources[server.Name] = new(server.Name, server.Value.Clone(), dataRoot);
        }
    }

    public async Task<ConnectorStatus> ProbeAsync(string name, bool interactive, CancellationToken ct)
    {
        if (!_sources.TryGetValue(name, out var client)) return new(name, false, [], "Not configured");
        try { return new(name, true, (await client.Catalog(interactive, ct)).Keys.ToArray()); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return new(name, false, [], e is MsalUiRequiredException ? "Sign in required" :
                e is ArgumentException or FileNotFoundException ? e.Message : $"Connection failed ({e.GetType().Name})");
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
                var catalog = await server.Catalog(false, token);
                var query = args.Optional("query");
                var matches = catalog.Values.Where(t => query == null || (t.Name + " " + t.Description).Contains(query, StringComparison.OrdinalIgnoreCase));
                return new("catalog:" + server.Info.Name, ReviewJson.Write(new { tools = catalog.Keys, matches = matches.Take(8).Select(t => new { t.Name, t.Description, t.InputSchema }) }));
            }),
            new("mcp_research", "Use an operation from mcp_catalog. Input {server, tool, arguments:{...}}. Cite returned evidence ID, exact URL, document heading or recording time. Never forward internal source or correspondence to public search.",
            async (args, token) =>
            {
                var server = Select(args);
                string tool = args.Required("tool");
                if (!(await server.Catalog(false, token)).ContainsKey(tool)) throw new ArgumentException("Select an advertised research tool.");
                var input = args.GetProperty("arguments").EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
                var result = await server.Client!.CallToolAsync(tool, input, cancellationToken: token);
                if (result.IsError == true) throw new InvalidOperationException("Research operation failed.");
                return ConnectorResult.From($"mcp:{server.Info.Name}/{tool}", result, true);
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
        private readonly SemaphoreSlim _gate = new(1);
        public ConnectorInfo Info { get; }
        public McpClient? Client { get; private set; }
        private Dictionary<string, Tool>? _catalog;
        private static readonly Regex Env = new(@"\{env:([A-Za-z0-9_]+)\}");

        public Connection(string name, JsonElement definition, string dataRoot)
        {
            _definition = definition;
            _dataRoot = dataRoot;
            var missing = Env.Matches(definition.GetRawText()).Select(m => m.Groups[1].Value)
                .FirstOrDefault(k => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k)));
            Info = new(name, definition.Required("type"), definition.TryGetProperty("disabled", out var d) && d.GetBoolean(),
                definition.TryGetProperty("oauth", out var auth) && auth.ValueKind != JsonValueKind.False, missing);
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
                    .ToDictionary(p => p.Name, p => (string?)Expand(p.Value.GetString()!)) : null;
                return new StdioClientTransport(new() { Name = Info.Name, Command = argv[0], Arguments = argv[1..],
                    EnvironmentVariables = vars, WorkingDirectory = _definition.Optional("cwd") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
            }
            var endpoint = new Uri(Expand(_definition.Required("url")));
            if (endpoint.Scheme != "https") throw new ArgumentException("Use HTTPS for connected sources.");
            var headers = new Dictionary<string, string>();
            if (_definition.TryGetProperty("headers", out var supplied))
                foreach (var header in supplied.EnumerateObject()) headers[header.Name] = Expand(header.Value.GetString()!);
            if (Info.RequiresSignIn)
            {
                var oauth = _definition.GetProperty("oauth");
                var metadata = new Uri(Expand(oauth.Required("auth_server_metadata_url")));
                if (metadata.Scheme != "https" || metadata.Host != "login.microsoftonline.com") throw new ArgumentException("Expected an Entra authority.");
                string tenant = metadata.AbsolutePath.Trim('/').Split('/')[0];
                string[] scopes = Expand(oauth.Required("scope")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var redirect = new Uri(Expand(oauth.Required("redirect_uri")));
                if (!redirect.IsLoopback) throw new ArgumentException("Expected a loopback callback.");
                var app = PublicClientApplicationBuilder.Create(Expand(oauth.Required("client_id"))).WithAuthority(AzureCloudInstance.AzurePublic, tenant)
                    .WithRedirectUri(redirect.AbsoluteUri).Build();
                Directory.CreateDirectory(_dataRoot);
                var storage = new StorageCreationPropertiesBuilder("mcp-" + ReviewJson.Hash(new { tenant, Info.Name }) + ".bin", _dataRoot).Build();
                var cache = await MsalCacheHelper.CreateAsync(storage);
                cache.RegisterCache(app.UserTokenCache);
                try
                {
                    var accounts = (await app.GetAccountsAsync()).ToArray();
                    AuthenticationResult auth;
                    if (interactive || accounts.Length != 1)
                    {
                        if (!interactive) throw new MsalUiRequiredException("select_account", "Sign in required");
                        auth = await app.AcquireTokenInteractive(scopes).WithUseEmbeddedWebView(false).ExecuteAsync(ct);
                    }
                    else auth = await app.AcquireTokenSilent(scopes, accounts[0]).ExecuteAsync(ct);
                    headers["Authorization"] = auth.CreateAuthorizationHeader();
                }
                finally { cache.UnregisterCache(app.UserTokenCache); }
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
                timeout.CancelAfter(TimeSpan.FromSeconds(interactive ? 180 : 40));
                var transport = await Transport(interactive, timeout.Token);
                Client ??= await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
                var tools = await Client.ListToolsAsync(cancellationToken: timeout.Token);
                return _catalog = tools.Select(t => t.ProtocolTool).Where(t => ResearchTool(Info.Name, t)).ToDictionary(t => t.Name);
            }
            finally { _gate.Release(); }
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
        if (t.Annotations?.ReadOnlyHint == false || Regex.IsMatch(t.Name, "delete|send|postmessage|create|edit|update|write|remove|invite|forward|publish|move|schedule|reply", RegexOptions.IgnoreCase)) return false;
        return t.Annotations?.ReadOnlyHint == true || Regex.IsMatch(t.Name, "get|list|read|search|find|retriev|ask|query|summar|discover|fetch|lookup|research|copilot", RegexOptions.IgnoreCase);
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
        return new(source, string.Join('\n', text), Private: restricted, Assets: assets.ToArray());
    }
}
