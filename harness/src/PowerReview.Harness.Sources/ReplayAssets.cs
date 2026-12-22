using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PowerReview.Harness.Sources;

/// <summary>Replay can return a JSON manifest rather than MCP image blocks. Copy
/// a bounded set of the local server's generated JPEGs into the private receipt.
/// No path supplied by an agent, video or remote connector is opened directly.</summary>
internal static class ReplayAssets
{
    public static async Task<CallToolResult> CaptureAsync(Dictionary<string, object?> input, CancellationToken ct)
    {
        // dnx is a .cmd shim on Windows; use its executable entry point so
        // individual argument values never pass through a command shell.
        var start = new ProcessStartInfo(LocalMcpCommand.Resolve("dotnet"))
        {
            ArgumentList = { "tool", "exec", "Zakira.Replay", "--yes", "--", "frames", "--output-format", "json" },
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var (key, value) in input.OrderBy(p => p.Key == "source" ? 0 : 1))
        {
            if (value is not JsonElement element || element.ValueKind is JsonValueKind.Null or JsonValueKind.False) continue;
            string option = key switch
            {
                "source" => "", "at" or "from" or "to" or "count" or "strategy" => "--" + key,
                "runId" => "--run", "maxLongEdgePixels" => "--max-edge", "jpegQuality" => "--quality",
                "computePerceptualHash" => "--phash", "sceneSafetyCap" => "--scene-safety-cap",
                "allowMediaDownload" => "--allow-media-download",
                _ => throw new ArgumentException("Unknown frame option.")
            };
            if (option.Length > 0) start.ArgumentList.Add(option);
            if (element.ValueKind == JsonValueKind.True) continue;
            var argument = element.ToString();
            if (argument.StartsWith('-') || argument.StartsWith('@') || argument.Length > 8000)
                throw new ArgumentException("Expected a frame argument value.");
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start) ?? throw new IOException("Cannot launch Replay.");
        process.StandardInput.Close();
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException("Could not capture recording frames.");
            var text = await output;
            using var json = JsonDocument.Parse(text);
            return new() { Content = [new TextContentBlock { Text = text }] };
        }
        finally { if (!process.HasExited) process.Kill(true); }
    }

    public static async Task<ToolResult> AttachAsync(McpClient client, ToolResult result, CancellationToken ct)
    {
        if (!result.Content.Contains(".jpg", StringComparison.OrdinalIgnoreCase)) return result;
        try
        {
            using var manifest = JsonDocument.Parse(result.Content);
            var info = await client.CallToolAsync("info", cancellationToken: ct);
            var json = info.StructuredContent?.GetRawText() ?? info.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
            if (info.IsError == true || json == null) return result;
            using var config = JsonDocument.Parse(json);
            var root = config.RootElement.Required("runsDirectory");
            if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return result;
            var assets = new List<EvidenceAsset>(result.Assets ?? []);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long available = 6_000_000;
            foreach (var candidate in Images(manifest.RootElement))
            {
                if (assets.Count >= 10) break;
                var path = candidate.Optional("path");
                if (path == null || !Path.IsPathFullyQualified(path) || !seen.Add(path)) continue;
                var parts = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Length != 3 || parts[0] is "." or ".." || parts[1] is not ("frames" or "sheets") ||
                    !parts[2].EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || parts.Any(p => p.Contains(':') || p.TrimEnd(' ', '.') != p)) continue;
                var file = new FileInfo(Path.Combine(root, parts[0], parts[1], parts[2]));
                if (!file.Exists || file.Length is < 4 or > 2_000_000 || file.Length > available ||
                    file.LinkTarget != null || file.Directory!.LinkTarget != null || file.Directory.Parent!.LinkTarget != null) continue;
                var data = await File.ReadAllBytesAsync(file.FullName, ct);
                if (data is not [0xff, 0xd8, 0xff, ..] || data.Length > available) continue;
                available -= data.Length;
                var label = candidate.Optional("timestampLabel");
                assets.Add(new(candidate.Optional("id") ?? file.Name, "image", MimeType: "image/jpeg",
                    Data: Convert.ToBase64String(data), Locator: label));
            }
            return result with { Assets = assets.ToArray() };
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException)
        {
            // A missing optional frame must not erase the transcript or recording locator.
            return result;
        }
    }

    private static IEnumerable<JsonElement> Images(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String) yield return element;
            foreach (var p in element.EnumerateObject())
                foreach (var item in Images(p.Value)) yield return item;
        }
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray())
                foreach (var item in Images(child)) yield return item;
    }
}
