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

public sealed class AttachmentTests : IDisposable
{
    private const string Url = "https://dev.azure.com/org/project/_git/repo/pullrequest/42", Id = "0123456789abcdef";
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly string _pat = "POWERREVIEW_FILES_" + Guid.NewGuid().ToString("N");
    private readonly SessionStore _store;
    private readonly List<string> _calls = [];
    private readonly Dictionary<string, byte[]> _files = [];
    private bool _refuseComment, _refuseFile;
    private string? _posted;

    public AttachmentTests()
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
            new AzDoProvider("org", "project", "repo", header, handler: new Azure(Respond)));
    }

    private static string Address(string name) => $"https://dev.azure.com/org/p1/_apis/git/repositories/r1/pullRequests/42/attachments/{name}";
    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    // Behaves like Azure: one file per name, and a comment only if it likes it.
    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        _calls.Add($"{request.Method} {path}");
        if (path.EndsWith("/connectionData", StringComparison.Ordinal)) return Json(new { authenticatedUser = new { id = "me", providerDisplayName = "Me" } });
        if (path.Contains("/attachments", StringComparison.Ordinal))
        {
            var name = path[(path.LastIndexOf('/') + 1)..];
            if (request.Method == HttpMethod.Get)
                return name == "attachments" ? Json(new { value = _files.Keys.Select(n => new { id = 1, displayName = n, url = Address(n), createdDate = "2026-12-30T10:00:00Z", author = new { displayName = "Me", id = "me" } }) })
                    : _files.TryGetValue(name, out var found) ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(found) } : new(HttpStatusCode.NotFound);
            Assert.Equal("application/octet-stream", request.Content!.Headers.ContentType!.MediaType);
            if (_refuseFile) return Json(new { message = "This file type is not supported." }, HttpStatusCode.BadRequest);
            if (!_files.TryAdd(name, request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult())) return Json(new { message = "It exists." }, HttpStatusCode.Conflict);
            return Json(new { id = 1, displayName = name, url = Address(name) }, HttpStatusCode.Created);
        }
        if (request.Method == HttpMethod.Post && path.EndsWith("/threads", StringComparison.Ordinal))
        {
            if (_refuseComment) return Json(new { message = "Not now." }, HttpStatusCode.BadRequest);
            _posted = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()).RootElement.GetProperty("comments")[0].GetProperty("content").GetString();
            return Json(new { id = 7, status = "active", comments = new[] { new { id = 1, content = _posted, author = new { id = "me", displayName = "Me" } } } });
        }
        return Json(new { pullRequestId = 42, status = "active", createdBy = new { id = "me", displayName = "Me" } });
    }

    private ReviewSession Save(string body)
    {
        var session = new ReviewSession
        {
            Id = ReviewSession.ComputeId(ProviderType.AzDo, "org", "project", "repo", 42),
            Provider = new() { Type = ProviderType.AzDo, Organization = "org", Project = "project", Repository = "repo" },
            PullRequest = new() { Id = 42, Url = Url, Author = new() { Id = "me" } },
        };
        session.DraftOperations["d"] = new() { OperationType = DraftOperationType.Comment, Status = DraftStatus.Pending, Author = DraftAuthor.User, Body = body };
        _store.Save(session);
        return session;
    }

    [Fact]
    public async Task FilesGoOutWithTheirCommentAndASecondTryDoesNotSendThemTwice()
    {
        var saved = Save($"Look: ![shot](attachment:{Id}/shot.png) and [the log](attachment:{Id}/log.txt).");
        byte[] data = [1, 2, 3];
        _refuseComment = true;
        Assert.Equal(1, (await Service().SubmitAsync(Url, draftFile: _ => data)).Failed);
        var waiting = _store.Load(saved.Id)!.DraftOperations["d"];
        Assert.Equal(DraftStatus.Pending, waiting.Status);
        Assert.False(waiting.SubmissionInProgress);
        Assert.Contains("attachment:", waiting.Body);
        _refuseComment = false;
        Assert.Equal(1, (await Service().SubmitAsync(Url, draftFile: _ => data)).Submitted);
        Assert.Equal(["shot-01234567.png", "log-01234567.txt"], _files.Keys);
        Assert.Equal($"Look: ![shot]({Address("shot-01234567.png")}) and [the log]({Address("log-01234567.txt")}).", _posted);
        Assert.Equal(_posted, _store.Load(saved.Id)!.DraftOperations["d"].Body);
    }

    [Fact]
    public async Task ARefusedFileKeepsTheCommentBackAndSaysWhy()
    {
        var saved = Save($"![shot](attachment:{Id}/shot.png)");
        _refuseFile = true;
        var result = await Service().SubmitAsync(Url, draftFile: _ => [1]);
        Assert.Contains("This file type is not supported.", Assert.Single(result.Errors).Error);
        Assert.Null(_posted);
        var waiting = _store.Load(saved.Id)!.DraftOperations["d"];
        Assert.Equal((DraftStatus.Pending, false), (waiting.Status, waiting.SubmissionInProgress));
    }

    [Fact]
    public async Task WithoutTheFilesNothingIsSent()
    {
        Save($"![shot](attachment:{Id}/shot.png)");
        Assert.Contains("Studio", Assert.Single((await Service().SubmitAsync(Url)).Errors).Error);
        Assert.Null(_posted);
        Assert.DoesNotContain(_calls, c => c.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReadsOnlyAttachmentsOfItsOwnOrganizationAndNeverTheAddressItself()
    {
        Save("Text");
        _files["a b.png"] = [9];
        var (name, data) = await Service().DownloadAttachmentAsync(Url, Address("a%20b.png"), 10);
        Assert.Equal(("a b.png", (byte)9), (name, Assert.Single(data)));
        Assert.Contains("GET /org/project/_apis/git/repositories/repo/pullrequests/42/attachments/a b.png", _calls);
        Assert.Equal("a b.png", Assert.Single(await Service().AttachmentsAsync(Url)).Name);
        var before = _calls.Count;
        foreach (var other in new[]
        {
            Address("x.png").Replace("dev.azure.com/org/", "dev.azure.com/other/"), Address("x.png").Replace("dev.azure.com", "example.org"), Address("x.png").Replace("https:", "http:"),
            "https://dev.azure.com/org/p1/_apis/git/repositories/r1/items/x.png", Address("x.png").Replace("/42/", "/0/"), "file:///c:/x.png", "x.png",
        }) await Assert.ThrowsAsync<ArgumentException>(() => Service().DownloadAttachmentAsync(Url, other, 10));
        Assert.Equal(before, _calls.Count(c => !c.EndsWith("/connectionData", StringComparison.Ordinal)));
    }

    private sealed class Azure(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
