using System.Net;
using System.Text;
using System.Text.Json;
using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public sealed class PullRequestStateTests : IDisposable
{
    private const string Url = "https://dev.azure.com/org/project/_git/repo/pullrequest/42";
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly string _pat = "POWERREVIEW_STATE_" + Guid.NewGuid().ToString("N");
    private readonly SessionStore _store;
    private readonly List<string> _writes = [];
    private string _status = "active", _author = "me";
    private bool _draft = true;
    private int _vote = 10;

    public PullRequestStateTests()
    {
        Environment.SetEnvironmentVariable(_pat, "example");
        _store = new(_root);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_pat, null);
        Directory.Delete(_root, true);
    }

    private ReviewService Service()
    {
        var config = new PowerReviewConfig { Auth = new() { AzDo = new() { Method = "pat", PatEnvVar = _pat } } };
        return new(_store, new(_store), config, new AuthResolver(config.Auth), providerFactory: (_, header) =>
            new AzDoProvider("org", "project", "repo", header, handler: new FakeHttp(Respond)));
    }

    // Behaves like Azure: a PR that returns to draft loses its votes.
    private string Respond(HttpRequestMessage request)
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("/connectionData")) return """{"authenticatedUser":{"id":"me","providerDisplayName":"Me"}}""";
        if (request.Method == HttpMethod.Patch)
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            _writes.Add(body);
            var change = JsonDocument.Parse(body).RootElement;
            if (change.TryGetProperty("isDraft", out var draft))
            {
                _draft = draft.GetBoolean();
                if (_draft) _vote = 0;
            }
            if (change.TryGetProperty("status", out var status)) _status = status.GetString()!;
        }
        return JsonSerializer.Serialize(new { pullRequestId = 42, status = _status, isDraft = _draft, createdBy = new { id = _author, displayName = "Me" },
            reviewers = new object[] { new { id = "alex", displayName = "Alex", vote = _vote, isRequired = true }, new { id = "team", displayName = "Team", isContainer = true, hasDeclined = true } } });
    }

    private ReviewSession Save()
    {
        var session = new ReviewSession
        {
            Id = ReviewSession.ComputeId(ProviderType.AzDo, "org", "project", "repo", 42),
            Provider = new() { Type = ProviderType.AzDo, Organization = "org", Project = "project", Repository = "repo" },
            PullRequest = new() { Id = 42, Url = Url, IsDraft = false, Author = new() { Id = "me" } },
        };
        _store.Save(session);
        return session;
    }

    [Fact]
    public async Task MyPullRequestMovesBetweenDraftActiveAndAbandonedWithoutASavedReview()
    {
        var service = Service();
        var published = await service.ChangeStateAsync(Url, "publish");
        Assert.False(published.IsDraft);
        Assert.Equal(PullRequestStatus.Active, published.Status);
        Assert.Equal(PullRequestStatus.Abandoned, (await service.ChangeStateAsync(Url, "abandon")).Status);
        await Assert.ThrowsAsync<ReviewServiceException>(() => service.ChangeStateAsync(Url, "draft"));
        Assert.Equal(PullRequestStatus.Active, (await service.ChangeStateAsync(Url, "reactivate")).Status);
        Assert.Equal(["""{"isDraft":false}""", """{"status":"abandoned"}""", """{"status":"active"}"""], _writes);
        Assert.Empty(_store.List());
    }

    [Fact]
    public async Task LivePullRequestWinsOverASavedReviewAndRepeatingAChangeDoesNotWriteAgain()
    {
        var saved = Save();
        var service = Service();
        // The saved review still says "active", but Azure already has a draft.
        Assert.True((await service.ChangeStateAsync(Url, "draft")).IsDraft);
        Assert.Empty(_writes);
        Assert.True(_store.Load(saved.Id)!.PullRequest.IsDraft);
        Assert.True(Assert.Single(_store.List()).IsDraft);

        await service.ChangeStateAsync(Url, "publish");
        await service.ChangeStateAsync(Url, "draft");
        var session = _store.Load(saved.Id)!;
        Assert.Equal(2, _writes.Count);
        Assert.Equal(["publish", "draft"], session.History.Select(e => e.Kind));
        var alex = session.PullRequest.Reviewers.Single(r => r.Id == "alex");
        Assert.Null(alex.Vote);
        Assert.True(alex.IsRequired);
        var team = session.PullRequest.Reviewers.Single(r => r.Id == "team");
        Assert.True(team is { IsContainer: true, HasDeclined: true });
    }

    [Theory]
    [InlineData("other", "active", "abandon")]
    [InlineData("me", "completed", "abandon")]
    [InlineData("me", "completed", "reactivate")]
    [InlineData("me", "active", "complete")]
    public async Task OtherPeoplesFinishedAndUnsupportedChangesNeverReachAzure(string author, string status, string action)
    {
        (_author, _status) = (author, status);
        await Assert.ThrowsAnyAsync<Exception>(() => Service().ChangeStateAsync(Url, action));
        Assert.Empty(_writes);
    }

    [Theory]
    [InlineData(44, 5658, true)]
    [InlineData(44, 1282, false)]
    [InlineData(78, 1066, false)]
    public async Task GeneratedInitialsAreNotMistakenForAPhoto(int size, int length, bool photo)
    {
        var image = new byte[length];
        byte[] header = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, (byte)size, 0, 0, 0, (byte)size];
        header.CopyTo(image, 0);
        var provider = new AzDoProvider("org", "p", "r", "Bearer x", handler: new Bytes(image));
        Assert.Equal(photo, await provider.PhotoAsync(Guid.NewGuid().ToString(), default) != null);
        Assert.Null(await provider.PhotoAsync("not-a-person", default));
        // A sign-in page is a failed read, not evidence that the person has no photo.
        var expired = new AzDoProvider("org", "p", "r", "Bearer x", handler: new Bytes(Encoding.UTF8.GetBytes("<html>Sign in</html>")));
        await Assert.ThrowsAsync<InvalidDataException>(() => expired.PhotoAsync(Guid.NewGuid().ToString(), default));
    }

    private sealed class Bytes(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
    }
}
