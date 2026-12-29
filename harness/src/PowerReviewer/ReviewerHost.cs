using PowerReview.Core.Configuration;
using PowerReview.Harness.Articles;
using PowerReview.Harness.Copilot;
using PowerReview.Harness.PullRequests;
using PowerReview.Harness.Sources;
using PowerReviewer.Strategies;

namespace PowerReviewer;

/// <summary>Composition root. No profile, credential or client transport knowledge in the review strategy.</summary>
public sealed class ReviewerHost : IAsyncDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly CopilotRuntime _copilot;
    private readonly List<McpSource> _mcp = [];
    private readonly DocumentationSource? _web;
    private readonly OpenCodeSources? _personal;
    public PullRequestModule? Pr { get; }
    public ExperimentRunner? Experiments { get; }
    public ReviewHarness Harness { get; }

    public static string ConfigurationId(ReviewerProfile profile, bool interactiveAgent = false) =>
        ReviewJson.Hash(new { profile, interactiveAgent, protocol = 1 });

    // Recover the exact profile used to key existing checkpoints, even if an
    // implicit budget has since been written explicitly to the configuration.
    public static ReviewerProfile? MatchForResume(ReviewerProfile candidate, RunHeader header, bool interactiveAgent = false) =>
        Offers(candidate).Select(offered => Match(offered, header, interactiveAgent)).FirstOrDefault(found => found != null);

    // Which languages a check can use depends on what is installed, and until 0.12 it was only C#. What a review
    // was offered is part of its identity, so it continues with exactly that, also after an update of PowerShell.
    private static IEnumerable<ReviewerProfile> Offers(ReviewerProfile profile)
    {
        yield return profile;
        var languages = ReviewPolicy.LanguageNames.Keys;
        // Never offer languages to a review whose current settings have none.
        if (profile.Experiments is not { ScratchRecipes: { } scratch } experiments || !scratch.Keys.Any(languages.Contains)) yield break;
        // Recipes the user configured come first and stay. Ours follow, always in the same order.
        var own = scratch.Reverse().SkipWhile(p => languages.Contains(p.Key)).Reverse().ToDictionary();
        IEnumerable<Dictionary<string, string[]>> offers = [own];
        foreach (var name in languages.Where(name => !own.ContainsKey(name)))
        {
            var commands = ReviewPolicy.CommandsFor(name).Append(scratch.GetValueOrDefault(name)).OfType<string[]>().DistinctBy(command => string.Join('\n', command)).ToArray();
            offers = offers.SelectMany(offer => commands.Select(command => new Dictionary<string, string[]>(offer) { [name] = command }).Prepend(offer));
        }
        foreach (var offer in offers)
            yield return profile with { Experiments = offer.Count > 0 ? experiments with { ScratchRecipes = offer } :
                experiments.Recipes is { Count: > 0 } ? experiments with { ScratchRecipes = null } : null };
    }

    private static ReviewerProfile? Match(ReviewerProfile candidate, RunHeader header, bool interactiveAgent)
    {
        if ((candidate.Reviewer ?? $"PowerReviewer/{header.Request.Profile}") != header.Reviewer) return null;
        bool Matches(ReviewerProfile p) => ConfigurationId(p, interactiveAgent) == header.ConfigurationId;
        if (Matches(candidate)) return candidate;
        var defaults = new Budget();
        var budget = candidate.Budget ?? defaults;
        var saved = header.Execution;
        var original = budget with { Seconds = saved?.Seconds ?? budget.Seconds, AgentSeconds = saved?.AgentSeconds ?? budget.AgentSeconds };
        // Like the clocks, parallelism decides when steps run and never what they
        // ask or see. Runs don't record it, so try each value against their hash.
        foreach (var parallelism in new[] { budget.Parallelism, defaults.Parallelism }.Concat(Enumerable.Range(1, 64)).Distinct())
        {
            var clocks = original with { Parallelism = parallelism };
            var pinned = candidate with { Budget = clocks };
            if (Matches(pinned)) return pinned;
            // A higher limit must neither invalidate an old run nor increase its
            // allowance. Only accept a reconstruction matching the original hash.
            var prior = candidate with { Budget = clocks with {
                MaxAgents = Math.Min(clocks.MaxAgents, saved?.MaxAgents ?? 64),
                MaxTools = Math.Min(clocks.MaxTools, saved?.MaxTools ?? 128)
            } };
            if (Matches(prior)) return prior;
        }
        // An omitted budget is equivalent only when every other limit is still
        // the default. In particular, never relax tool or agent caps.
        if ((budget with { Seconds = defaults.Seconds, AgentSeconds = defaults.AgentSeconds, Parallelism = defaults.Parallelism }) != defaults) return null;
        var implicitBudget = candidate with { Budget = null };
        return Matches(implicitBudget) ? implicitBudget : null;
    }

    public ReviewerHost(PowerReviewConfig platform, RunStore store, ReviewerProfile profile, ReviewRequest request,
        bool interactiveAgent = false, IEnumerable<Action<ReviewEvent>>? hooks = null, string? openCodeConfig = null,
        bool legacyPlanning = false, ServiceTimeouts? timeouts = null, IEnumerable<Reference>? attached = null, AgentImage[]? images = null)
    {
        var services = timeouts ?? ServiceTimeouts.Default;
        services.Validate();
        _http.Timeout = TimeSpan.FromSeconds(services.HttpSeconds);
        var providers = new List<IContextProvider>();
        IReviewModule module;
        switch (request.Target.Module)
        {
            case "pr":
                Pr = new(platform, profile.Guidance, profile.PeerWorkspaces, store);
                module = Pr;
                providers.Add(Pr);
                break;
            case "article": module = new ArticleModule(_http); break;
            case "chat": module = new ChatModule(); break;
            default: throw new ArgumentException("Unknown module.");
        }
        if (!interactiveAgent && profile.Experiments is { } experiments)
        {
            Experiments = new(Pr, platform, experiments, profile.TempDirectory, services);
            providers.Add(Experiments);
        }
        foreach (var server in profile.Mcp ?? []) _mcp.Add(new(server, services));
        providers.AddRange(_mcp);
        if (profile.OpenCodeServers is not { Length: 0 })
        {
            _personal = new(openCodeConfig ?? ReviewerConfig.DefaultOpenCode, profile.OpenCodeServers ?? OpenCodeSources.Known,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerReviewer", "connections"), services);
            providers.Add(_personal);
        }
        if (profile.NuGet != null) providers.Add(new NuGetSource(profile.NuGet, _http));
        if (profile.DocumentationHosts is { Length: > 0 } hosts)
        {
            _web = new(hosts, timeouts: services);
            providers.Add(_web);
        }
        (_copilot, var runtimes) = Runtimes(profile, services);
        var fingerprint = ConfigurationId(profile, interactiveAgent);
        var options = new HarnessOptions(profile.Reviewer ?? $"PowerReviewer/{request.Profile}", profile.Budget ?? new(),
            profile.Agents ?? [], fingerprint, profile.Retries, ImplicitBudget: profile.Budget == null) { Images = images ?? [] };
        Harness = new(store, options, [new WithReferences(module, profile.References ?? [], attached)], new VerifiedReview(profile.Strategy, legacyPlanning: legacyPlanning),
            runtimes, providers, Pr, hooks);
    }

    /// <summary>Copilot, and the programs a profile names as agents.</summary>
    internal static (CopilotRuntime Copilot, Dictionary<string, IAgentRuntime> All) Runtimes(ReviewerProfile profile, ServiceTimeouts services)
    {
        var copilot = new CopilotRuntime(profile.CopilotPath, profile.MaxToolTurns, profile.TempDirectory, services);
        var all = new Dictionary<string, IAgentRuntime> { ["copilot"] = copilot };
        foreach (var (name, argv) in profile.Processes ?? [])
        {
            if (argv.Length == 0) throw new ArgumentException("Agent processes require an executable.");
            all.Add(name, new ProcessRuntime(argv[0], argv[1..]));
        }
        return (copilot, all);
    }

    public async ValueTask DisposeAsync()
    {
        Pr?.Dispose();
        _http.Dispose();
        _web?.Dispose();
        if (_personal != null) await _personal.DisposeAsync();
        foreach (var source in _mcp) await source.DisposeAsync();
        await _copilot.DisposeAsync();
    }
}
