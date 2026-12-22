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

    public ReviewerHost(PowerReviewConfig platform, RunStore store, ReviewerProfile profile, ReviewRequest request,
        bool interactiveAgent = false, IEnumerable<Action<ReviewEvent>>? hooks = null, string? openCodeConfig = null,
        bool legacyPlanning = false)
    {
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
            default: throw new ArgumentException("Unknown module.");
        }
        if (!interactiveAgent && profile.Experiments is { } experiments)
        {
            Experiments = new(Pr, platform, experiments, profile.TempDirectory);
            providers.Add(Experiments);
        }
        foreach (var server in profile.Mcp ?? []) _mcp.Add(new(server));
        providers.AddRange(_mcp);
        if (profile.OpenCodeServers is not { Length: 0 })
        {
            _personal = new(openCodeConfig ?? ReviewerConfig.DefaultOpenCode, profile.OpenCodeServers ?? OpenCodeSources.Known,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerReviewer", "connections"));
            providers.Add(_personal);
        }
        if (profile.NuGet != null) providers.Add(new NuGetSource(profile.NuGet, _http));
        if (profile.DocumentationHosts is { Length: > 0 } hosts)
        {
            _web = new(hosts);
            providers.Add(_web);
        }
        _copilot = new(profile.CopilotPath, profile.MaxToolTurns, profile.TempDirectory);
        var runtimes = new Dictionary<string, IAgentRuntime> { ["copilot"] = _copilot };
        foreach (var (name, argv) in profile.Processes ?? [])
        {
            if (argv.Length == 0) throw new ArgumentException("Agent processes require an executable.");
            runtimes.Add(name, new ProcessRuntime(argv[0], argv[1..]));
        }
        var fingerprint = ConfigurationId(profile, interactiveAgent);
        var options = new HarnessOptions(profile.Reviewer ?? $"PowerReviewer/{request.Profile}", profile.Budget ?? new(),
            profile.Agents ?? [], fingerprint, profile.Retries);
        Harness = new(store, options, [new WithReferences(module, profile.References ?? [])], new VerifiedReview(profile.Strategy, legacyPlanning: legacyPlanning),
            runtimes, providers, Pr, hooks);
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
