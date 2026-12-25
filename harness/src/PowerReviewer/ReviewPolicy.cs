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

    /// <summary>What an agent can write a small check in. Offered when this computer has it.</summary>
    public static readonly IReadOnlyDictionary<string,string> LanguageNames = new Dictionary<string,string>
    {
        ["csharp"] = "C#", ["powershell"] = "PowerShell", ["python"] = "Python", ["javascript"] = "JavaScript"
    };
    // The first of these programs found on this computer runs it. The command also names the file to supply.
    private static readonly Dictionary<string,string[][]> Commands = new()
    {
        ["csharp"] = [["dotnet", "run", "--file", "Program.cs"]],
        ["powershell"] = OperatingSystem.IsWindows() ? [Script("pwsh", "-ExecutionPolicy", "RemoteSigned"), Script("powershell", "-ExecutionPolicy", "RemoteSigned")] : [Script("pwsh")],
        ["python"] = [[OperatingSystem.IsWindows() ? "python" : "python3", "check.py"]],
        ["javascript"] = [["node", "check.mjs"]]
    };
    // A script goes on after an error and ends as if all was well. A check has to stop there, unless it says otherwise itself.
    private static string[] Script(string shell, params string[] options) => [shell, "-NoProfile", "-NonInteractive", .. options,
        "-Command", "$ErrorActionPreference = 'Stop'; . ./check.ps1; if (!$?) { exit $LASTEXITCODE }"];
    private static readonly Lazy<Dictionary<string,string[]>> Installed = new(() => Commands
        .Select(p => (p.Key, Command: p.Value.FirstOrDefault(command => Has(command[0])))).Where(p => p.Command != null).ToDictionary(p => p.Key, p => p.Command!));
    /// <summary>The languages found here, each with the command that runs it.</summary>
    public static IReadOnlyDictionary<string,string[]> Languages => Installed.Value;
    internal static IEnumerable<string[]> CommandsFor(string language) => Commands[language];

    // An empty python.exe is a shortcut to the Microsoft Store.
    private static bool Has(string program) => program == "dotnet" ? FindSdk() :
        SearchPath.Find([OperatingSystem.IsWindows() ? program + ".exe" : program]) is { } path && new FileInfo(path).Length > 0;
    private static bool FindSdk()
    {
        if (SearchPath.Find([OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"]) is not { } path) return false;
        try
        {
            var host = new FileInfo(path);
            var folder = Path.Combine(Path.GetDirectoryName((host.ResolveLinkTarget(true) ?? host).FullName)!,"sdk");
            return Directory.Exists(folder) && Directory.EnumerateDirectories(folder).Any(dir =>
                int.TryParse(Path.GetFileName(dir).Split('.')[0],out var major) && major >= 10 && File.Exists(Path.Combine(dir,"dotnet.dll")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static ReviewerProfile Compose(ReviewerProfile source, PowerReviewConfig platform, ServiceTimeouts timeouts,
        string? depth = null, bool allowChecks = true, bool article = false, bool allowLocal = true)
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
        // Whoever turned C# checks off didn't want an agent's programs on this computer, whatever the language.
        var enabled = allowChecks && source.CsharpExperiments != false;
        var offered = Languages.Where(p => enabled && source.CheckLanguages?.Contains(p.Key) != false).ToDictionary();
        if (limits.MaxExperiments == 0 || limits.MaxTools == 0 || limits.MaxToolsPerAgent == 0 ||
            !allowLocal && (experiments?.Runner is "local" or "trusted-local" || experiments?.Runner == null && experiments?.Image == null)) experiments = null;
        else if (experiments == null)
        {
            var tests = !article && platform.TestCommand.Count > 0;
            if (offered.Count > 0 || tests)
                experiments = new ExperimentSettings(Runner:"local", Seconds:timeouts.ExperimentSeconds,
                    Roles:new[] {"investigator", "whole", "verifier", "ask", "followup", "tests", "performance", "correctness", "compatibility", "coverage", "integrator", "article"}
                        .Concat((strategy.PlannerSpecialists ?? []).Concat(strategy.Specialists ?? []).Select(s=>s.Role)).Distinct().ToArray(),
                    Recipes:tests ? new() { ["test"] = platform.TestCommand.ToArray() } : null,
                    ScratchRecipes:offered.Count > 0 ? offered : null);
        }
        else if (!enabled)
        {
            // A review without checks runs nothing an agent wrote. "No C#" in the configuration leaves other programs configured there.
            bool Off(string name) => !allowChecks || name == "csharp";
            if (experiments.ScratchRecipes?.Keys.Any(Off) == true)
            {
                var scratch = experiments.ScratchRecipes.Where(p => !Off(p.Key)).ToDictionary();
                experiments = experiments.Recipes?.Count > 0 || scratch.Count > 0 ? experiments with { ScratchRecipes = scratch } : null;
            }
        }
        else if (experiments.Runner is "local" or "trusted-local")
        {
            // A recipe the user configured under the same name wins.
            var scratch = new Dictionary<string,string[]>(experiments.ScratchRecipes ?? []);
            foreach (var (name, command) in offered)
                if (experiments.Recipes?.ContainsKey(name) != true) scratch.TryAdd(name, command);
            if (scratch.Count > (experiments.ScratchRecipes?.Count ?? 0)) experiments = experiments with { ScratchRecipes = scratch };
        }
        return source with { Strategy=strategy, Agents=agents, Experiments=experiments };
    }
}
