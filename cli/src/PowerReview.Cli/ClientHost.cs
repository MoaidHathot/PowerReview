using System.CommandLine;
using System.Text.Json;
using PowerReview.Cli.Commands;

namespace PowerReview.Cli;

// Both entry points invoke the exact same command tree. This host is for trusted
// interactive clients only; MCP has its own restricted set of tools.
internal sealed class ClientHost(RootCommand root, ServiceFactory services)
{
    private string[] Normalize(string[] raw)
    {
        var args = raw.ToList();
        if (args.Count == 0 || args.Any(a => a is "-h" or "--help" or "--version")) return raw;
        if (args[0] == "approve-all") args.Insert(0, "comment");
        var command = (Command)root;
        var start = 0;
        while (start < args.Count && command.Subcommands.FirstOrDefault(c => c.Name == args[start]) is { } child)
        { command = child; start++; }
        if (command == root) return raw;
        if (start < args.Count && !args[start].StartsWith('-') && command.Name is "open" or "diff")
            args.Insert(start, command.Name == "open" ? "--pr-url" : "--file");
        var format = args.IndexOf("--format");
        if (format >= 0 && format + 1 < args.Count && args[format + 1] is "table" or "markdown" or "json")
        {
            CliOutput.Format = args[format + 1];
            args.RemoveRange(format, 2);
        }
        var selector = args.IndexOf("--session");
        if (selector >= 0 && selector + 1 < args.Count)
        {
            args[selector] = "--pr-url";
            args[selector + 1] = services.ReviewService.SelectSession(args[selector + 1], Environment.CurrentDirectory);
        }
        else if (command.Options.Any(o => o.Name == "--pr-url" && o.Required)
            && !args.Any(a => a == "--pr-url" || a.StartsWith("--pr-url=")))
        {
            args.Add("--pr-url");
            args.Add(services.ReviewService.SelectSession(null, Environment.CurrentDirectory));
        }
        return args.ToArray();
    }

    internal async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        try
        {
            var parsed = root.Parse(Normalize(args));
            if (parsed.Errors.Count > 0) return CliOutput.WriteUsageError(string.Join("; ", parsed.Errors.Select(e => e.Message)));
            return await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, ct);
        }
        catch (ArgumentException ex) { return CliOutput.WriteUsageError(ex.Message); }
        catch (Exception ex) { return CliOutput.WriteError(ex.Message); }
        finally { CliOutput.Format = "json"; }
    }

    internal async Task ServeAsync(TextReader input, TextWriter output)
    {
        // One request at a time, one compact JSON-RPC response per line. Never
        // spawn another CLI or allow a body-stdin option to consume the transport.
        var options = new JsonSerializerOptions(CliOutput.JsonOptions)
        {
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never
        };
        while (await input.ReadLineAsync() is { } line)
        {
            JsonElement? id = null;
            object response;
            try
            {
                var request = JsonSerializer.Deserialize<JsonElement>(line);
                if (request.TryGetProperty("id", out var requestId)) id = requestId;
                if (request.GetProperty("jsonrpc").GetString() != "2.0") throw new ArgumentException("Expected JSON-RPC 2.0");
                var method = request.GetProperty("method").GetString();
                if (method == "contract") response = new { jsonrpc = "2.0", id, result = CommandBuilder.Describe(root) };
                else if (method == "execute")
                {
                    var parameters = request.GetProperty("params");
                    var args = parameters.GetProperty("args").Deserialize<string[]>() ?? [];
                    if (args.Length == 0 || args[0] is "mcp" or "serve" or "watch") throw new ArgumentException("Expected a one-shot command.");
                    var stdin = parameters.TryGetProperty("stdin", out var body) ? body.GetString() : null;
                    var timeout = parameters.TryGetProperty("timeout_ms", out var ms) ? ms.GetInt32() : 600_000;
                    using var cancel = new CancellationTokenSource(timeout);
                    using var data = new StringReader(stdin ?? "");
                    using var stdout = new StringWriter();
                    using var stderr = new StringWriter();
                    var original = (Console.In, Console.Out, Console.Error);
                    int code;
                    try
                    {
                        Console.SetIn(data); Console.SetOut(stdout); Console.SetError(stderr);
                        code = await RunAsync(args, cancel.Token);
                    }
                    finally { Console.SetIn(original.In); Console.SetOut(original.Out); Console.SetError(original.Error); }
                    response = new { jsonrpc = "2.0", id, result = new { code, stdout = stdout.ToString(), stderr = stderr.ToString() } };
                }
                else response = new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unknown method" } };
                if (id == null) continue;
            }
            catch (Exception ex)
            {
                response = new { jsonrpc = "2.0", id, error = new { code = ex is JsonException ? -32700 : -32602, message = ex.Message } };
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(response, options));
            await output.FlushAsync();
        }
    }
}
