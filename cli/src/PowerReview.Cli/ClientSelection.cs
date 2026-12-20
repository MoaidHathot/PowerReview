using PowerReview.Core.Configuration;

namespace PowerReview.Cli;

// The process selects the default store. A trusted RPC command can override it
// without mutating the host's configuration or any other request's environment.
internal record ClientSelection(string? Workspace, string? Client, string? Reviewer, string? Execution)
{
    internal static ClientSelection FromEnvironment(string client) => new(
        Environment.GetEnvironmentVariable("POWERREVIEW_WORKSPACE"),
        Environment.GetEnvironmentVariable("POWERREVIEW_CLIENT_ID") ?? client,
        Environment.GetEnvironmentVariable("POWERREVIEW_REVIEWER_ID"),
        Environment.GetEnvironmentVariable("POWERREVIEW_EXECUTION_ID"));

    internal ClientSelection Extract(ref string[] args)
    {
        if (!args.Any(a => a.StartsWith("--workspace", StringComparison.Ordinal) || a.StartsWith("--reviewer-id", StringComparison.Ordinal)
            || a.StartsWith("--client-id", StringComparison.Ordinal) || a.StartsWith("--execution-id", StringComparison.Ordinal))) return this;
        var result = this;
        var rest = new List<string>();
        var seen = new HashSet<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var equals = arg.IndexOf('=');
            var key = equals < 0 ? arg : arg[..equals];
            if (key is not ("--workspace" or "--client-id" or "--reviewer-id" or "--execution-id"))
            { rest.Add(arg); continue; }
            var value = equals >= 0 ? arg[(equals + 1)..] : ++i < args.Length ? args[i] : "";
            if (!seen.Add(key) || string.IsNullOrWhiteSpace(value) || value.StartsWith("--") || value.Length > 256 || value.Any(char.IsControl))
                throw new ArgumentException($"Expected one value for {key}.");
            result = key switch
            {
                "--workspace" => result with { Workspace = PowerReviewConfig.NormalizeWorkspace(value) },
                "--client-id" => result with { Client = value },
                "--reviewer-id" => result with { Reviewer = value },
                _ => result with { Execution = value },
            };
        }
        if (seen.Count > 0) args = rest.ToArray();
        return result;
    }

    internal PowerReviewConfig Apply(PowerReviewConfig source)
    {
        var config = source.ForWorkspace(Workspace ?? source.Workspace);
        config.Origin = new(Client, Reviewer, Execution);
        return config;
    }
}
