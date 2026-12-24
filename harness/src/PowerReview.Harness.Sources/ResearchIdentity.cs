using System.Collections.Concurrent;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using Mofta7;
using Mofta7.Http;
using TokenSource = Mofta7.TokenSource;

namespace PowerReview.Harness.Sources;

/// <summary>Mofta7 coordinates silent renewals across Studio jobs for one target.
/// Keep the existing OS-protected PowerReviewer MSAL store for CLI/desktop continuity.</summary>
internal sealed class ResearchIdentity : IInteractiveProvider
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<TokenSource>>> Sources = new();
    private readonly IPublicClientApplication _app;
    private readonly MsalCacheHelper _cache;
    private readonly string _selection;
    public TokenTarget Target { get; }
    public string Partition { get; }

    private ResearchIdentity(TokenTarget target, string partition, IPublicClientApplication app, MsalCacheHelper cache, string selection)
    {
        Target = target;
        Partition = partition;
        _app = app;
        _cache = cache;
        _selection = selection;
        _cache.RegisterCache(_app.UserTokenCache);
    }

    private sealed class BoundSource(TokenSource source, string accountId) : IBearerSource
    {
        public TokenTarget Target => source.Target;
        public ValueTask<BearerToken> GetTokenAsync(CancellationToken ct = default) => source.GetTokenForAsync(accountId, ct);
    }

    public static async Task<HttpClient> ConnectAsync(string name, Uri endpoint, string tenant, string client,
        Uri redirect, string[] scopes, string directory, bool interactive, CancellationToken ct)
    {
        if (redirect.Scheme != Uri.UriSchemeHttp || !redirect.IsLoopback || !string.IsNullOrEmpty(redirect.UserInfo) ||
            !string.IsNullOrEmpty(redirect.Query) || !string.IsNullOrEmpty(redirect.Fragment))
            throw new ArgumentException("Use a registered loopback sign-in redirect.");
        var target = new TokenTarget(name, endpoint, scopes);
        var partition = Metadata.Fingerprint("PowerReviewer", directory, tenant, client, redirect.AbsoluteUri);
        var key = Metadata.Fingerprint(partition, name, endpoint.AbsoluteUri, target.Scopes);
        async Task<TokenSource> Create()
        {
            var app = PublicClientApplicationBuilder.Create(client).WithAuthority(AzureCloudInstance.AzurePublic, tenant)
                .WithRedirectUri(redirect.AbsoluteUri).Build();
            Directory.CreateDirectory(directory);
            var storage = new StorageCreationPropertiesBuilder("mcp-" + ReviewJson.Hash(new { tenant, Name = name }) + ".bin", directory).Build();
            return new(new ResearchIdentity(target, partition, app, await MsalCacheHelper.CreateAsync(storage),
                Path.Combine(directory, "account-" + ReviewJson.Hash(key) + ".txt")), new MemoryTokenCache());
        }
        var lazy = Sources.GetOrAdd(key, _ => new(Create));
        TokenSource source;
        try { source = await lazy.Value.WaitAsync(ct); }
        catch { if (lazy.Value.IsFaulted) Sources.TryRemove(new(key, lazy)); throw; }
        var account = interactive ? await source.SignInAsync(ct) : await source.GetAccountAsync(ct);
        if (account == null) throw new Mofta7Exception(AuthError.InteractionRequired);
        var bound = new BoundSource(source, account.Id);
        await bound.GetTokenAsync(ct);
        return new HttpClient(new BearerHandler(bound)) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async ValueTask<Mofta7.Account?> GetAccountAsync(CancellationToken ct)
    {
        var accounts = (await _app.GetAccountsAsync().WaitAsync(ct)).ToArray();
        if (File.Exists(_selection))
        {
            var selected = await File.ReadAllTextAsync(_selection, ct);
            var match = accounts.FirstOrDefault(a => ReviewJson.Hash(a.HomeAccountId.Identifier) == selected);
            return match == null ? null : new(match.HomeAccountId.Identifier);
        }
        return accounts.Length == 1 ? new(accounts[0].HomeAccountId.Identifier) : null;
    }

    public async ValueTask<Mofta7.Account> SignInAsync(CancellationToken ct)
    {
        var selected = await _app.AcquireTokenInteractive(Target.Scopes).WithUseEmbeddedWebView(false).ExecuteAsync(ct);
        // MSAL may retain several accounts. Remember only a fingerprint of the
        // explicit selection; never silently switch to another account.
        var temp = _selection + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, ReviewJson.Hash(selected.Account.HomeAccountId.Identifier), ct);
            File.Move(temp, _selection, true);
        }
        finally { File.Delete(temp); }
        return new(selected.Account.HomeAccountId.Identifier);
    }

    public async ValueTask<BearerToken> AcquireSilentAsync(Mofta7.Account account, CancellationToken ct)
    {
        var current = await _app.GetAccountAsync(account.Id).WaitAsync(ct) ?? throw new Mofta7Exception(AuthError.InteractionRequired);
        var result = await _app.AcquireTokenSilent(Target.Scopes, current).ExecuteAsync(ct);
        return new(result.AccessToken, result.ExpiresOn, result.Account.HomeAccountId.Identifier);
    }
}
