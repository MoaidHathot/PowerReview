using PowerReview.Cli;
using PowerReview.Cli.Commands;
using PowerReview.Cli.Mcp;

// Intercept "mcp" subcommand early — it uses a different hosting model
// (Microsoft.Extensions.Hosting + MCP stdio transport) instead of System.CommandLine.
if (args.Length > 0 && args[0].Equals("mcp", StringComparison.OrdinalIgnoreCase))
{
    await McpServer.RunAsync(args);
    return 0;
}

var selection = ClientSelection.FromEnvironment(args.FirstOrDefault() == "serve" ? "rpc" : "cli");
try { selection = selection.Extract(ref args); }
catch (ArgumentException ex) { return CliOutput.WriteUsageError(ex.Message); }
using var services = new ServiceFactory(selection);
var rootCommand = CommandBuilder.Build(services);
var client = new ClientHost(rootCommand, services);
if (args is ["serve"])
{
    await client.ServeAsync(Console.In, Console.OpenStandardOutput());
    return 0;
}
return await client.RunAsync(args);
