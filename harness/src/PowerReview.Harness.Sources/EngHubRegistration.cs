using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerReview.Harness.Sources;

// Import the public registration of the single-purpose EngHub launcher. No
// tokens, proxy account caches or sign-in commands are imported. Custom proxies
// (routing, filtering, multiple backends, headers, etc.) retain their transport.
internal static class EngHubRegistration
{
    private static readonly Regex Variable = new(@"\$\{([A-Za-z0-9_]+)\}");
    private static readonly Regex EnvironmentSetting = new(@"\{env:([A-Za-z0-9_]+)\}");
    private static bool Only(JsonElement value, params string[] keys) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().All(p => keys.Contains(p.Name, StringComparer.Ordinal));

    public static JsonElement Import(JsonElement server)
    {
        var fallback = server.Clone();
        if (server.Optional("type") != "local" || server.Optional("cwd") is not { } cwd ||
            !server.TryGetProperty("command",out var args) || args.ValueKind != JsonValueKind.Array || args.GetArrayLength() != 6 ||
            args[0].GetString() != "dnx" || !Regex.IsMatch(args[1].GetString() ?? "", @"\AMcpProxy@\d+\.\d+\.\d+\z") ||
            args[2].GetString() != "--yes" || args[3].GetString() != "--" || args[4].GetString() != "--config" ||
            args[5].GetString() != "enghub.mcp-proxy.json" || server.TryGetProperty("environment",out var environment) &&
            !Only(environment, "Logging__Console__LogToStandardErrorThreshold")) return fallback;
        var directory = EnvironmentSetting.Replace(cwd, m => Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? m.Value);
        if (!Path.IsPathFullyQualified(directory) || EnvironmentSetting.IsMatch(directory)) return fallback;
        try
        {
            var file = new FileInfo(Path.Combine(directory, "enghub.mcp-proxy.json"));
            if (!file.Exists || file.Length > 65536) return fallback;
            using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = doc.RootElement;
            if (!Only(root,"mcp") || !root.TryGetProperty("mcp",out var backends) || !Only(backends,"enghub") ||
                !backends.TryGetProperty("enghub",out var backend) || !Only(backend,"type","url","auth") || backend.Optional("type") != "http" ||
                !Uri.TryCreate(backend.Optional("url"),UriKind.Absolute,out var endpoint) || endpoint.AbsoluteUri != "https://mcp.eng.ms/" ||
                !backend.TryGetProperty("auth",out var auth) || !Only(auth,"type","deferConnection","azureAd") ||
                auth.Optional("type") != "InteractiveBrowser" || !auth.TryGetProperty("azureAd",out var app) ||
                !Only(app,"tenantId","clientId","redirectUri","scopes") || !app.TryGetProperty("scopes",out var scopes) ||
                scopes.ValueKind != JsonValueKind.Array || scopes.GetArrayLength()==0) return fallback;
            string Setting(string key) => Variable.Replace(app.Required(key), m => "{env:" + m.Groups[1].Value + "}");
            return JsonSerializer.SerializeToElement(new {
                type = "remote", url = endpoint.AbsoluteUri,
                disabled = server.TryGetProperty("disabled",out var disabled) && disabled.GetBoolean(),
                timeout = server.TryGetProperty("timeout",out var timeout) ? timeout : (JsonElement?)null,
                oauth = new { client_id = Setting("clientId"), redirect_uri = Setting("redirectUri"),
                    scope = string.Join(' ', scopes.EnumerateArray().Select(s=>s.GetString())),
                    auth_server_metadata_url = $"https://login.microsoftonline.com/{Setting("tenantId")}/v2.0/.well-known/openid-configuration" }
            });
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { return fallback; }
    }
}
