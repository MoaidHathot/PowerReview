using System.CommandLine;
using System.Text.Json;
using System.Threading.Channels;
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
            var selection = services.Selection.Extract(ref args);
            if (selection != services.Selection) return await services.ForSelection(selection).RunAsync(args, ct);
            var parsed = root.Parse(Normalize(args));
            if (parsed.Errors.Count > 0) return CliOutput.WriteUsageError(string.Join("; ", parsed.Errors.Select(e => e.Message)));
            return await parsed.InvokeAsync(new InvocationConfiguration
            {
                EnableDefaultExceptionHandler = false,
                Output = CliOutput.Output,
                Error = CliOutput.Error,
            }, ct);
        }
        catch (ArgumentException ex) { return CliOutput.WriteUsageError(ex.Message); }
        catch (Exception ex) { return CliOutput.WriteError(ex.Message); }
        finally { CliOutput.Format = "json"; }
    }

    private sealed record Work(JsonElement? Id, string[] Args, string? Stdin, bool Structured, CancellationTokenSource Deadline);

    // Legacy execute stays FIFO. Structured requests opt into independent local
    // and slow lanes. Session locks and revision checks span both lanes/clients.
    private static bool Slow(string[] args) => args[0] switch
    {
        "inbox" or "mentions" or "discover" => !args.Contains("--cached") && !args.Contains("cached"),
        "comment" => args.ElementAtOrDefault(1) is "update-remote" or "delete-remote",
        "open" or "sync" or "refresh" or "check-iteration" or "vote" or "submit" or "close" or "checks"
            or "repos" or "pr" or "proposal" or "fix-worktree" or "doctor" or "thread-status" or "snapshot"
            or "update-description" or "read-file" or "file-content" or "diff" or "context" or "hunks" or "comments" => true,
        _ => false,
    };

    internal async Task ServeAsync(TextReader input, Stream output)
    {
        var options = new JsonSerializerOptions(CliOutput.JsonOptions) { WriteIndented = false };
        var legacy = new JsonSerializerOptions(options)
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never
        };
        using var gate = new SemaphoreSlim(1);
        async Task Send(object message, bool structured = false)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(message, structured ? options : legacy);
            await gate.WaitAsync();
            try
            {
                await output.WriteAsync(payload);
                output.WriteByte((byte)'\n');
                await output.FlushAsync();
            }
            finally { gate.Release(); }
        }

        async Task Drain(ChannelReader<Work> reader, ClientHost host)
        {
            await foreach (var work in reader.ReadAllAsync())
            {
                using var deadline = work.Deadline;
                using var io = new CliOutput.Request(work.Structured, work.Stdin);
                CliOutput.Current.Value = io;
                var code = deadline.IsCancellationRequested ? CliOutput.WriteError("Request expired in queue.")
                    : await host.RunAsync(work.Args, deadline.Token);
                if (work.Id == null) continue;
                var result = new { code, io.Data, stdout = io.Output.ToString(), stderr = io.Error.ToString() };
                try
                {
                    if (work.Structured)
                        await Send(new { jsonrpc = "2.0", work.Id, result }, true);
                    else
                        await Send(new { jsonrpc = "2.0", work.Id, result = new { code, result.stdout, result.stderr } });
                }
                catch (Exception ex) when (ex is not IOException)
                {
                    // Lazy results can fail while serializing. Do not strand the
                    // rest of the lane, or automatically repeat the operation.
                    await Send(new { jsonrpc = "2.0", work.Id, error = new { code = -32603, message = ex.Message } });
                }
            }
        }

        var local = Channel.CreateBounded<Work>(64);
        var remote = Channel.CreateBounded<Work>(16);
        using var other = new ServiceFactory(services.Selection);
        var fastTasks = Drain(local.Reader, this);
        var slowTasks = Drain(remote.Reader, new ClientHost(CommandBuilder.Build(other), other));
        try
        {
            while (await input.ReadLineAsync() is { } line)
            {
                JsonElement? id = null;
                try
                {
                    var request = JsonSerializer.Deserialize<JsonElement>(line);
                    if (request.TryGetProperty("id", out var requestId)) id = requestId;
                    if (request.GetProperty("jsonrpc").GetString() != "2.0") throw new ArgumentException("Expected JSON-RPC 2.0");
                    var method = request.GetProperty("method").GetString();
                    if (method == "contract")
                    {
                        if (id != null) await Send(new { jsonrpc = "2.0", id, result = CommandBuilder.Describe(root) });
                        continue;
                    }
                    if (method is not ("execute" or "execute_json"))
                    {
                        if (id != null) await Send(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unknown method" } });
                        continue;
                    }
                    var parameters = request.GetProperty("params");
                    var args = parameters.GetProperty("args").Deserialize<string[]>() ?? [];
                    if (args.Any(a => a == null)) throw new ArgumentException("Expected command arguments.");
                    var command = args;
                    services.Selection.Extract(ref command);
                    if (command.Length == 0 || command[0] is "mcp" or "serve" or "watch") throw new ArgumentException("Expected a one-shot command.");
                    var stdin = parameters.TryGetProperty("stdin", out var body) ? body.GetString() : null;
                    var timeout = parameters.TryGetProperty("timeout_ms", out var ms) ? ms.GetInt32() : 600_000;
                    var structured = method == "execute_json";
                    var lane = structured && Slow(command) ? remote : local;
                    var work = new Work(id, args, stdin, structured, new CancellationTokenSource(timeout));
                    if (!lane.Writer.TryWrite(work))
                    {
                        work.Deadline.Dispose();
                        if (id != null) await Send(new { jsonrpc = "2.0", id, error = new { code = -32000, message = "Queue full; command not started." } });
                    }
                }
                catch (Exception ex) when (ex is not IOException)
                {
                    await Send(new { jsonrpc = "2.0", id, error = new { code = ex is JsonException ? -32700 : -32602, message = ex.Message } });
                }
            }
        }
        finally
        {
            local.Writer.Complete();
            remote.Writer.Complete();
            await Task.WhenAll(fastTasks, slowTasks);
        }
    }
}
