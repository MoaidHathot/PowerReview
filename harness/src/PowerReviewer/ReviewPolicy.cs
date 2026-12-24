using PowerReview.Core.Configuration;
using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;

namespace PowerReviewer;

/// <summary>New reviews and private questions use the same capability policy in Studio and the CLI.</summary>
public static class ReviewPolicy
{
    public static readonly IReadOnlyDictionary<string,string> Specialists = new Dictionary<string,string>
    {
        ["correctness"] = "Trace concrete data and control flow. Test boundary inputs and failure handling.",
        ["performance"] = "Check actual types, sizes, query providers and hot paths. Separate measurements from estimates.",
        ["compatibility"] = "Check contracts against callers, wire representations and earlier behavior.",
        ["tests"] = "Examine coverage and run focused tests when the experiment capability is available.",
        ["editor"] = "Adapt feedback to the user's requested voice. Preserve all facts and return suggested wording in proposed_body."
    };

    private static readonly Lazy<bool> Sdk = new(FindSdk);
    private static string[] ScratchCommand() => ["dotnet", "run", "--file", "Program.cs"];
    public static bool HasCsharpSdk => Sdk.Value;
    private static bool FindSdk()
    {
        var executable = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path)) continue;
            var host = new FileInfo(Path.Combine(path, executable));
            if (!host.Exists) continue;
            try
            {
                var folder = Path.Combine(Path.GetDirectoryName((host.ResolveLinkTarget(true) ?? host).FullName)!,"sdk");
                return Directory.Exists(folder) && Directory.EnumerateDirectories(folder).Any(dir =>
                    int.TryParse(Path.GetFileName(dir).Split('.')[0],out var major) && major >= 10 && File.Exists(Path.Combine(dir,"dotnet.dll")));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        return false;
    }

    public static ReviewerProfile Compose(ReviewerProfile source, PowerReviewConfig platform, ServiceTimeouts timeouts,
        string? depth = null, bool allowCsharp = true, bool article = false, bool allowLocal = true)
    {
        var agents = new Dictionary<string,AgentSettings>(source.Agents ?? []);
        var inherited = agents.GetValueOrDefault("default") ?? new();
        foreach (var (key, focus) in Specialists)
            agents.TryAdd(key, inherited with { Instructions = inherited.Instructions + "\n" + focus });
        var strategy = source.Strategy ?? new(MinimumSeverity:Severity.Medium);
        var level = depth == null ? strategy.Depth ?? ReviewDepth.Automatic : depth switch
        {
            "focused" => ReviewDepth.Focused, "automatic" => ReviewDepth.Automatic, "deep" => ReviewDepth.Deep,
            _ => throw new ArgumentException("Choose focused, automatic or deep investigation.")
        };
        strategy = strategy with { Depth = level, PlannerSpecialists = strategy.PlannerSpecialists ??
            Specialists.Where(p => p.Key != "editor").Select(p => new Specialist(p.Key,p.Value)).ToArray() };

        var limits = source.Budget ?? new();
        var experiments = source.Experiments;
        // Custom runners retain their own recipes and permissions. Never fall
        // back to host execution from a container or broaden a role's tool list.
        var enabled = allowCsharp && source.CsharpExperiments != false;
        if (limits.MaxExperiments == 0 || limits.MaxTools == 0 || limits.MaxToolsPerAgent == 0 ||
            !allowLocal && (experiments?.Runner is "local" or "trusted-local" || experiments?.Runner == null && experiments?.Image == null)) experiments = null;
        else if (experiments == null)
        {
            var scratch = enabled && HasCsharpSdk;
            var tests = !article && platform.TestCommand.Count > 0;
            if (scratch || tests)
                experiments = new ExperimentSettings(Runner:"local", Seconds:timeouts.ExperimentSeconds,
                    Roles:new[] {"investigator", "whole", "verifier", "ask", "followup", "tests", "performance", "correctness", "compatibility", "coverage", "integrator", "article"}
                        .Concat((strategy.PlannerSpecialists ?? []).Concat(strategy.Specialists ?? []).Select(s=>s.Role)).Distinct().ToArray(),
                    Recipes:tests ? new() { ["test"] = platform.TestCommand.ToArray() } : null,
                    ScratchRecipes:scratch ? new() { ["csharp"] = ScratchCommand() } : null);
        }
        else if (enabled && HasCsharpSdk && experiments.Runner is "local" or "trusted-local" &&
            experiments.Recipes?.ContainsKey("csharp") != true && experiments.ScratchRecipes?.ContainsKey("csharp") != true)
        {
            var scratch = new Dictionary<string,string[]>(experiments.ScratchRecipes ?? []) { ["csharp"] = ScratchCommand() };
            experiments = experiments with { ScratchRecipes = scratch };
        }
        else if (!enabled && experiments.ScratchRecipes?.ContainsKey("csharp") == true)
        {
            var scratch = new Dictionary<string,string[]>(experiments.ScratchRecipes);
            scratch.Remove("csharp");
            experiments = experiments.Recipes?.Count > 0 || scratch.Count > 0 ? experiments with { ScratchRecipes = scratch } : null;
        }
        return source with { Strategy=strategy, Agents=agents, Experiments=experiments };
    }
}
