using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Cli;

/// <summary>
/// Creates and caches service instances for CLI command handlers.
/// </summary>
internal sealed class ServiceFactory : IDisposable
{
    private readonly GitObjectReader _objects = new();
    private (ClientSelection Selection, ServiceFactory Factory, ClientHost Host)? _alternate;
    internal ClientSelection Selection { get; }
    public void Dispose()
    {
        _alternate?.Factory.Dispose();
        _objects.Dispose();
    }

    // A lane is FIFO. Retain at most one additional active context per lane.
    internal ClientHost ForSelection(ClientSelection selection)
    {
        if (_alternate is { } last && last.Selection == selection) return last.Host;
        _alternate?.Factory.Dispose();
        var factory = new ServiceFactory(selection);
        var host = new ClientHost(Commands.CommandBuilder.Build(factory), factory);
        _alternate = (selection, factory, host);
        return host;
    }
    private readonly Lazy<PowerReviewConfig> _config;
    private readonly Lazy<SessionStore> _store;
    private readonly Lazy<SessionService> _sessionService;
    private readonly Lazy<ReviewService> _reviewService;
    private readonly Lazy<FixWorktreeService> _fixWorktreeService;
    private readonly Lazy<ProposalService> _proposalService;

    internal ServiceFactory(ClientSelection? selection = null)
    {
        Selection = selection ?? ClientSelection.FromEnvironment("cli");
        _config = new Lazy<PowerReviewConfig>(() => Selection.Apply(ConfigLoader.Load()));
        _store = new Lazy<SessionStore>(() => new SessionStore(_config.Value));
        _sessionService = new Lazy<SessionService>(() => new SessionService(_store.Value));
        _fixWorktreeService = new Lazy<FixWorktreeService>(() => new FixWorktreeService(
            _store.Value,
            _config.Value));
        _reviewService = new Lazy<ReviewService>(() => new ReviewService(
            _store.Value,
            _sessionService.Value,
            _config.Value,
            new AuthResolver(_config.Value.Auth),
            _fixWorktreeService.Value, objects: _objects));
        _proposalService = new Lazy<ProposalService>(() => new ProposalService(
            _store.Value,
            _sessionService.Value,
            _fixWorktreeService.Value));
    }

    internal PowerReviewConfig Config => _config.Value;
    internal SessionStore Store => _store.Value;
    internal SessionService SessionService => _sessionService.Value;
    internal ReviewService ReviewService => _reviewService.Value;
    internal FixWorktreeService FixWorktreeService => _fixWorktreeService.Value;
    internal ProposalService ProposalService => _proposalService.Value;
    internal AzureConnections Connections => new(Config, new AuthResolver(Config.Auth));
    internal InboxService Inbox => new(Connections, Store, Config);
}
