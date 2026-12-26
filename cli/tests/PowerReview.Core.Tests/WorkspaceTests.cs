using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Providers;
using PowerReview.Core.Providers.AzureDevOps;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public class WorkspaceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("powerreview-test-").FullName;
    private string Repo => Path.Combine(_root, "repo");
    private readonly SessionStore _store;
    private readonly ReviewService _reviews;
    private readonly SessionService _drafts;
    private readonly PowerReviewConfig _config = new();

    public WorkspaceTests()
    {
        _store = new SessionStore(Path.Combine(_root, "sessions"));
        _config.DataDir = _root;
        _drafts = new SessionService(_store);
        _reviews = new ReviewService(_store, _drafts, _config, new AuthResolver(_config.Auth));
    }

    private Task<string> Git(params string[] args) => GitOperations.RunAsync(args, Repo);
    private async Task InitAsync()
    {
        Directory.CreateDirectory(Repo);
        await Git("init", "-b", "main");
        await Git("config", "user.email", "review@example.test");
        await Git("config", "user.name", "Reviewer");
        await File.WriteAllTextAsync(Path.Combine(Repo, "a b.txt"), "  base\n");
        await Git("add", ".");
        await Git("commit", "-m", "baseline");
    }

    [Fact]
    public void IndexedSelectionHonorsRootBoundariesLongestMatchAndAmbiguity()
    {
        void Add(string id, string root, string? fix = null) => _store.Save(new()
        {
            Id = id, PullRequest = new() { Url = id, Id = 3 },
            Git = new() { RepoPath = root }, FixWorktree = fix == null ? null : new() { Path = fix },
        });
        var nested = Path.Combine(Repo, "child");
        Add("one", Repo);
        Add("two", nested, Path.Combine(_root, "fix"));
        Assert.Equal("two", _reviews.SelectSession(null, Path.Combine(nested, "src")));
        Assert.Equal("one", _reviews.SelectSession(null, nested + "-other"));
        Assert.Equal("two", _reviews.SelectSession(null, Path.Combine(_root, "fix")));
        Assert.Throws<ReviewServiceException>(() => _reviews.SelectSession("3", Repo));
        Assert.Throws<ReviewServiceException>(() => _reviews.SelectSession("../one", Repo));
        Add("three", nested);
        Assert.Throws<ReviewServiceException>(() => _reviews.SelectSession(null, nested));
        Assert.Equal("three", _reviews.SelectSession("three", Repo));
    }

    [Fact]
    public void BriefCacheIsPrivateAndTracksOtherWritersAndRepositoryAvailability()
    {
        const string url = "https://dev.azure.com/demo/pr/_git/test/pullrequest/7";
        var s = new ReviewSession
        {
            Id = ReviewSession.ComputeId(ProviderType.AzDo, "demo", "pr", "test", 7),
            PullRequest = new() { Url = url, Id = 7, Title = "First" },
            Git = new() { RepoPath = Repo },
        };
        _store.Save(s);
        var brief = _reviews.GetBrief(url);
        Assert.False(brief.Capabilities.RepositoryAccess);
        brief.Readiness.Warnings.Add("local edit");
        Assert.DoesNotContain("local edit", _reviews.GetBrief(url).Readiness.Warnings);
        Directory.CreateDirectory(Repo);
        Assert.True(_reviews.GetBrief(url).Capabilities.RepositoryAccess);
        s.PullRequest.Title = "Other";
        new SessionStore(_config).Save(s);
        Assert.Equal("Other", _reviews.GetBrief(url).Title);
    }

    [Fact]
    public async Task SnapshotsStayPinnedAndRelocationPreservesApprovalAndOriginalAnchorUntilExplicitEdit()
    {
        await InitAsync();
        var file = Path.Combine(Repo, "a b.txt");
        await File.WriteAllTextAsync(file, "first\nmarker\nlast\n");
        var s = (await _reviews.OpenLocalAsync(Repo, new("working-tree", null, null))).Session;
        var url = s.PullRequest.Url;
        var snapshot = await _reviews.PrepareReviewSnapshotAsync(url);
        var draft = _drafts.CreateDraftComment(s.Id, new() { FilePath = "a b.txt", Body = "comment", LineStart = 2 });
        _drafts.ApproveDraft(s.Id, draft.Id);
        Assert.Equal(snapshot.Id, (await _reviews.PrepareReviewSnapshotAsync(url)).Id);
        Assert.Equal("unchanged", (await _reviews.TrackDraftAsync(url, draft.Id)).State);
        await File.WriteAllTextAsync(file, "new\nfirst\nmarker\nlast\n");
        await _reviews.RefreshAsync(url);
        var revision = _store.Load(s.Id)!.Revision;
        var moved = await _reviews.TrackDraftAsync(url, draft.Id);
        Assert.Equal("shifted", moved.State);
        Assert.Equal(3, moved.Current?.Start);
        Assert.Equal(revision, _store.Load(s.Id)!.Revision);
        Assert.Equal(DraftStatus.Pending, _store.Load(s.Id)!.DraftOperations[draft.Id].Status);
        Assert.Equal("marker", (await _reviews.GetSnapshotContextAsync(url, snapshot.Id, "a b.txt", 2, 1)).Content);
        var next = await _reviews.PrepareReviewSnapshotAsync(url);
        Assert.Equal(["a b.txt"], _reviews.GetSnapshotChanges(url, snapshot.Id, next.Id).ChangedFiles);
        var edited = _drafts.Reanchor(s.Id, draft.Id, "a b.txt", 3, 3, "right");
        Assert.Equal(DraftStatus.Draft, edited.Status);
        Assert.Equal(2, Assert.Single(edited.PreviousAnchors!).Start);
        await File.WriteAllTextAsync(file, "new\nfirst\nmodified\nlast\n");
        await _reviews.RefreshAsync(url);
        Assert.Equal("modified", (await _reviews.TrackLocationAsync(url, snapshot.Id, "a b.txt", 2)).State);
        await File.WriteAllTextAsync(file, "first\nlast\n");
        await _reviews.RefreshAsync(url);
        Assert.Equal("deleted", (await _reviews.TrackLocationAsync(url, snapshot.Id, "a b.txt", 2)).State);
    }

    [Fact]
    public async Task BatchReaderFramesBinaryUnicodeAndRenamesAndBoundsRangesAndCache()
    {
        await InitAsync();
        await Git("config", "core.autocrlf", "false");
        var before = await Git("rev-parse", "HEAD");
        await Git("mv", "a b.txt", "moved.txt");
        await File.WriteAllTextAsync(Path.Combine(Repo, "unicode.txt"), new string('x', 16383) + "\r\n🌎\nthree\r\nfour");
        await File.WriteAllBytesAsync(Path.Combine(Repo, "binary.dat"), [1, 0, 13, 10, 8]);
        await Git("add", ".");
        await Git("commit", "-m", "rename and add");
        var head = await Git("rev-parse", "HEAD");
        using var objects = new GitObjectReader();
        var reviews = new ReviewService(_store, _drafts, _config, new AuthResolver(_config.Auth), objects: objects);
        var session = (await reviews.OpenLocalAsync(Repo, new("commit", null, "HEAD"))).Session;
        var url = session.PullRequest.Url;
        var window = await reviews.ReadSnapshotAsync(url, "unicode.txt", 2, 2);
        Assert.Equal(4, window.TotalLines);
        Assert.Equal("🌎\nthree", window.Content);
        var context = await reviews.CodeContextAsync(url, "unicode.txt", 2, 0);
        Assert.Equal("🌎", JsonSerializer.SerializeToElement(context).GetProperty("lines")[0].GetString());
        var binary = await reviews.GetDiffViewAsync(url, "binary.dat");
        Assert.True(binary.Left.Missing && binary.Right.Binary);
        var diff = await reviews.GetDiffViewAsync(url, "moved.txt");
        Assert.Equal("a b.txt", diff.Left.Path);
        Assert.Equal(diff.Left.Text, diff.Right.Text);
        var reads = objects.ContentReads;
        await reviews.GetDiffViewAsync(url, "moved.txt");
        Assert.Equal(reads, objects.ContentReads);
        Assert.Equal(1, objects.Starts);
        Assert.Null(await objects.ReadAsync(Repo, head, "a b.txt", 1000, default));
        await Assert.ThrowsAsync<GitException>(() => objects.ReadAsync(Repo, "not-a-revision", "a b.txt", 1000, default));
        await Assert.ThrowsAsync<GitException>(() => objects.ReadAsync(Repo, head, "unicode.txt", 5, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => objects.ReadAsync(Repo, head, "unicode.txt", 99999, new(true)));
        Assert.StartsWith("  base", (await objects.ReadAsync(Repo, before, "a b.txt", 100, default))?.Text);
        // One file at one commit: as it was, absent, or not text.
        Assert.StartsWith("  base", await reviews.FileAtAsync(url, "a b.txt", before));
        Assert.Null(await reviews.FileAtAsync(url, "a b.txt", head));
        Assert.Null(await reviews.FileAtAsync(url, "binary.dat", head));
        await Assert.ThrowsAsync<ReviewServiceException>(() => reviews.FileAtAsync(url, "moved.txt", new string('0', 40)));
        await Assert.ThrowsAsync<ArgumentException>(() => reviews.FileAtAsync(url, "moved.txt", "main"));
        var page = await reviews.SnapshotFilesAsync(url, null, "*.txt", true, default, 1, 1);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal("unicode.txt", Assert.Single(page.Entries).Path);
    }

    [Fact]
    public async Task StagedAndWorkingTreesRemainDistinctAndSnapshotsSurviveMultipleRefreshes()
    {
        await InitAsync();
        var file = Path.Combine(Repo, "a b.txt");
        await File.WriteAllTextAsync(file, "  staged\n");
        await Git("add", ".");
        var index = await Git("write-tree");
        await File.WriteAllTextAsync(file, "  working\n");
        var staged = (await _reviews.OpenLocalAsync(Repo, new("staged", null, null))).Session;
        var working = (await _reviews.OpenLocalAsync(Repo, new("working-tree", null, null))).Session;
        Assert.NotEqual(staged.Id, working.Id);
        Assert.Equal(index, await Git("write-tree"));
        Assert.Contains("+  staged", (await _reviews.GetFileDiffWithPatchAsync(staged.PullRequest.Url, "a b.txt")).Diff);
        var url = working.PullRequest.Url;
        _reviews.MarkAgentReviewed(url, "A", ["a b.txt"], working.Iteration.SourceCommit!);
        Assert.Empty(_reviews.GetSession(url)!.Session.Review.ReviewedFiles);
        _reviews.MarkFileReviewed(url, "a b.txt");
        var draft = _drafts.CreateDraft(working.Id, new() { FilePath = "a b.txt", LineStart = 1, Body = "check" });
        await File.WriteAllTextAsync(file, "intermediate\n");
        Assert.Single((await _reviews.CheckIterationAsync(url)).ChangedFiles);
        await File.WriteAllTextAsync(file, "final\n");
        var after = await _reviews.RefreshAsync(url);
        Assert.Empty(after.Review.ReviewedFiles);
        Assert.Single(after.Review.ChangedSinceReview);
        Assert.True(after.DraftOperations[draft.Id].Outdated);
        Assert.False(ReviewService.IsReviewed(after, after.Files.Single(), "A"));
        var diff = await _reviews.GetIterationDiffAsync(url, "a b.txt");
        Assert.Contains("-  working", diff);
        Assert.Contains("+final", diff);
        Assert.Equal(index, await Git("write-tree"));
        await Assert.ThrowsAsync<ReviewServiceException>(() => _reviews.SubmitAsync(url));
    }

    [Fact]
    public async Task IndependentFileCheckpointsPersistAcrossReopenAndBatchWritesAreAtomic()
    {
        await InitAsync();
        var a = Path.Combine(Repo, "a b.txt");
        var b = Path.Combine(Repo, "b.txt");
        await File.WriteAllTextAsync(a, "a1\n");
        await File.WriteAllTextAsync(b, "b1\n");
        await Git("add", ".");
        var comparison = new LocalReview("working-tree", null, null);
        var initial = (await _reviews.OpenLocalAsync(Repo, comparison)).Session;
        var url = initial.PullRequest.Url;
        _reviews.MarkAllFilesReviewed(url);
        await File.WriteAllTextAsync(a, "a2\n");
        var next = (await _reviews.OpenLocalAsync(Repo, comparison)).Session;
        Assert.Equal(["a b.txt"], next.Review.ChangedSinceReview);
        Assert.Equal(["b.txt"], next.Review.ReviewedFiles);
        _reviews.MarkFileReviewed(url, "a b.txt");
        await File.WriteAllTextAsync(a, "a3\n");
        await File.WriteAllTextAsync(b, "b3\n");
        await _reviews.RefreshAsync(url);
        var changedInSecond = await _reviews.ComparisonFilesAsync(url, initial.Iteration.Id, next.Iteration.Id);
        Assert.Equal("a b.txt", Assert.Single(changedInSecond).Path);
        var historic = await _reviews.GetDiffViewAsync(url, "a b.txt", from: initial.Iteration.Id, to: next.Iteration.Id);
        Assert.Equal("a1\n", historic.Left.Text!.ReplaceLineEndings("\n"));
        Assert.Equal("a2\n", historic.Right.Text!.ReplaceLineEndings("\n"));
        var current = _reviews.Session(url).Iteration.SourceCommit;
        var pinned = await _reviews.PrepareComparisonSnapshotAsync(url, initial.Iteration.Id, next.Iteration.Id!.Value, next.Iteration.SourceCommit);
        var snapshot = _reviews.GetReviewSnapshot(url, pinned.Id);
        Assert.Equal(initial.Iteration.SourceCommit, snapshot.Iteration.CommonCommit);
        Assert.Equal(next.Iteration.SourceCommit, snapshot.Iteration.SourceCommit);
        Assert.Equal("a b.txt", Assert.Single(snapshot.Files).Path);
        Assert.Empty(snapshot.Discussions);
        Assert.Equal(current, _reviews.Session(url).Iteration.SourceCommit);
        Assert.Equal("a2\n", (await _reviews.GetDiffViewAsync(url, "a b.txt", true)).Left.Text!.ReplaceLineEndings("\n"));
        Assert.Equal("b1\n", (await _reviews.GetDiffViewAsync(url, "b.txt", true)).Left.Text!.ReplaceLineEndings("\n"));
        Assert.Throws<SessionServiceException>(() => _drafts.CreateDraftBatch(initial.Id,
            [new() { FilePath = "b.txt", Body = "valid" }, new() { FilePath = "missing", Body = "invalid" }], DraftAuthor.Ai));
        Assert.Empty(_reviews.Session(url).DraftOperations);
        Assert.Throws<SessionServiceException>(() => _drafts.CreateDraftComment(initial.Id, new()
        { FilePath = "b.txt", Body = "old diff", ExpectedCommit = initial.Iteration.SourceCommit }));
    }

    [Fact]
    public async Task DetachedLinkedTreesKeepMainCheckedOutAndPreserveDirtyChanges()
    {
        await InitAsync();
        var manager = new WorktreeManager(Repo, Path.Combine(_root, "reviews"), true);
        var result = await manager.CreateAsync("main", 7);
        Assert.Equal("main", await Git("branch", "--show-current"));
        var newFile = Path.Combine(result.WorktreePath, "pending.txt");
        await File.WriteAllTextAsync(newFile, "do not delete");
        await Assert.ThrowsAsync<GitException>(() => manager.RemoveAsync(result.WorktreePath));
        Assert.True(File.Exists(newFile));
        File.Delete(newFile);
        await manager.RemoveAsync(result.WorktreePath);
        Assert.False(Directory.Exists(result.WorktreePath));
    }

    [Fact]
    public async Task FixBranchesAreScopedAndClosingOneDoesNotRemoveAnother()
    {
        await InitAsync();
        var fixes = new FixWorktreeService(_store, _config);
        foreach (var id in new[] { 7, 8 })
        {
            _store.Save(new() { Id = id.ToString(), Git = new() { RepoPath = Repo }, PullRequest = new() { Id = id, SourceBranch = "main" } });
            await fixes.PrepareAsync(id.ToString());
            await fixes.CreateFixBranchAsync(id.ToString(), 3);
        }
        await fixes.CleanupAsync("7");
        Assert.Contains("powerreview/fix/8/thread-3", await Git("branch", "--list"));
    }

    [Fact]
    public async Task ProposalBindsApprovalToExactTipAndAppliesOnIsolatedBranch()
    {
        await InitAsync();
        var source = await Git("rev-parse", "HEAD");
        _store.Save(new()
        {
            Id = "fix",
            Git = new() { RepoPath = Repo },
            Iteration = new() { SourceCommit = source },
            PullRequest = new() { Id = 7, SourceBranch = "main" }
        });
        var fixes = new FixWorktreeService(_store, _config);
        var proposals = new ProposalService(_store, _drafts, fixes);
        var path = (await fixes.PrepareAsync("fix")).WorktreePath;
        var branch = await fixes.CreateFixBranchAsync("fix", 5);
        async Task Modify(string text)
        {
            await File.WriteAllTextAsync(Path.Combine(path, "a b.txt"), text + "\n");
            await GitOperations.RunAsync(["commit", "-am", text], path);
        }
        await Modify("proposed");
        var (id, fix) = proposals.CreateProposal("fix", new() { Description = "modify", ThreadId = 5, BranchName = branch });
        proposals.ApproveProposal("fix", id, fix.TipCommit);
        await Modify("new changes");
        await Assert.ThrowsAsync<ProposalServiceException>(() => proposals.ApplyProposalAsync("fix", id));
        await proposals.ReviseAsync("fix", id);
        var revision = await proposals.ReviseAsync("fix", id, file: "a b.txt", hunks: [0]);
        Assert.Throws<ProposalServiceException>(() => proposals.ApproveProposal("fix", id, fix.TipCommit));
        proposals.ApproveProposal("fix", id, revision.TipCommit);
        // Tests that passed have passed, also when they leave a server running that holds on to their output.
        string[] tests = OperatingSystem.IsWindows()
            ? ["powershell", "-NoProfile", "-NonInteractive", "-Command", "'all passed'; (Start-Process ping -ArgumentList '-n 45 127.0.0.1' -NoNewWindow -PassThru).Id"]
            : ["sh", "-c", "echo all passed; sleep 45 & echo $!"];
        var clock = Stopwatch.StartNew();
        var validation = await proposals.ValidateAsync("fix", id, [.. tests], default);
        var took = clock.Elapsed;
        var said = validation.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        using (var server = Process.GetProcessById(said.Select(line => int.TryParse(line, out var n) ? n : 0).First(n => n > 0)))
        {
            server.Kill();
            await server.WaitForExitAsync();
        }
        Assert.Equal((0, "all passed"), (validation.ExitCode, said[0]));
        Assert.InRange(took.TotalSeconds, 0, 30);
        var applied = await proposals.ApplyProposalAsync("fix", id);
        Assert.Equal(ProposalStatus.Applied, applied.Status);
        Assert.Equal(source, await Git("rev-parse", "HEAD"));
        Assert.Equal("new changes", await Git("show", applied.AppliedCommit + ":a b.txt"));
    }

    [Fact]
    public async Task ServerInboxUsesTheCollectionAndFindsDirectTeamAndAuthoredPrsWithoutSessions()
    {
        const string collection = "https://example.test/tfs/DefaultCollection";
        var variable = "POWERREVIEW_TEST_" + Guid.NewGuid().ToString("N");
        _config.Providers.AzDo.Profiles.Add(new() { Organization = collection, ApiVersion = "7.0", Auth = new() { Method = "pat", PatEnvVar = variable } });
        var http = new FakeHttp(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            Assert.StartsWith(collection + "/", uri);
            Assert.Contains("api-version=7.0", uri);
            if (uri.Contains("connectionData")) return """{"authenticatedUser":{"id":"user"}}""";
            if (uri.Contains("teams?$mine=true")) return """{"value":[{"id":"team"}]}""";
            if (uri.Contains("projects?")) return """{"value":[{"name":"A b"}]}""";
            Assert.Contains("A%20b/_apis/git/pullrequests?searchCriteria.status=active", uri);
            if (uri.Contains("$skip=3")) return """{"value":[]}""";
            return """{"value":[{"pullRequestId":1,"repository":{"name":"x"},"createdBy":{"id":"user"}},{"pullRequestId":2,"repository":{"name":"y"},"reviewers":[{"id":"team","isRequired":true},{"id":"user"}]},{"pullRequestId":3,"repository":{"name":"y"},"reviewers":[{"id":"other"}]}]}""";
        });
        var connections = new AzureConnections(_config, new AuthResolver(_config.Auth), http);
        Assert.Throws<ReviewServiceException>(() => connections.Resolve("https://other.test/collection"));
        Environment.SetEnvironmentVariable(variable, "test");
        try
        {
            var result = await new InboxService(connections, _store, _config).ListAsync();
            Assert.Empty(result.Warnings);
            Assert.Equal(2, result.Items.Count);
            Assert.Equal(["assigned", "team", "required"], result.Items[0].Reasons);
            Assert.Equal(collection, UrlParser.Parse(result.Items[0].Url)!.Organization);
            Assert.Contains("mine", result.Items[1].Reasons);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public async Task ChecksUseCorrectPolicyArtifactAndIncludeFailedTestsAndBuildDiagnostics()
    {
        var provider = new AzDoProvider("org", "project", "repo", "Bearer test", handler: new FakeHttp(req =>
        {
            var uri = Uri.UnescapeDataString(req.RequestUri!.AbsoluteUri);
            if (uri.Contains("/policy/"))
            {
                Assert.Contains("vstfs:///CodeReview/CodeReviewId/guid/123", uri);
                return """{"value":[{"status":"rejected","configuration":{"isBlocking":true,"type":{"displayName":"Min reviewers"}}}]}""";
            }
            if (uri.Contains("/timeline")) return """{"records":[{"result":"failed","issues":[{"type":"error","message":"error","data":{"sourcepath":"foo.cs","linenumber":"3"}}]}]}""";
            if (uri.Contains("/build/builds")) return """{"value":[{"id":11,"result":"failed","definition":{"id":17,"name":"build"}}]}""";
            if (uri.Contains("/test/runs?")) return """{"value":[{"id":42}]}""";
            if (uri.Contains("/test/Runs/42/results")) return """{"value":[{"testCaseTitle":"Fails"}]}""";
            return """{"value":[]}""";
        }));
        var checks = await provider.ChecksAsync(new() { Id = 123, ProjectId = "guid" }, "abc", true, default);
        Assert.Empty(checks.Warnings);
        Assert.Contains(checks.Items, i => i.Kind == "test" && i.Name == "Fails");
        Assert.Contains(checks.Items, i => i.Kind == "diagnostic" && i.Line == 3);
        Assert.Contains(checks.Items, i => i.Kind == "policy" && i.Required);
    }

    [Fact]
    public async Task AzurePreservesChosenReplyParentAndSupportsRemovingLikes()
    {
        var requests = new List<(HttpMethod Method, string Path, string? Body)>();
        IProvider azure = new AzDoProvider("org", "project", "repo", "Bearer test", handler: new FakeHttp(req =>
        {
            requests.Add((req.Method, req.RequestUri!.AbsolutePath, req.Content?.ReadAsStringAsync().GetAwaiter().GetResult()));
            return """{"id":4,"parentCommentId":3,"content":"I checked"}""";
        }));
        var reply = await azure.ReplyToCommentAsync(33, 11, 3, "I checked");
        Assert.Equal(3, reply.ParentCommentId);
        var post = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.EndsWith("/pullrequests/33/threads/11/comments", post.Path);
        using var body = System.Text.Json.JsonDocument.Parse(post.Body!);
        Assert.Equal(3, body.RootElement.GetProperty("parentCommentId").GetInt32());
        await azure.SetCommentReactionAsync(33, 11, 3, CommentReaction.Like);
        await azure.SetCommentReactionAsync(33, 11, 3, CommentReaction.Unlike);
        Assert.Equal(HttpMethod.Post, requests[1].Method);
        Assert.Equal(HttpMethod.Delete, requests[2].Method);
        Assert.Equal(requests[1].Path, requests[2].Path);
        Assert.EndsWith("/pullrequests/33/threads/11/comments/3/likes", requests[2].Path);
    }

    [Fact]
    public async Task CommentsOnDeletedCodeUseLeftContextAndAzureTrackingId()
    {
        string? posted = null;
        var azure = new AzDoProvider("org", "project", "repo", "Bearer fixture", handler: new FakeHttp(req =>
        {
            posted = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return """{"id":3,"comments":[{"id":1,"commentType":"text","content":"why"}]}""";
        }));
        await azure.CreateThreadAsync(33, new()
        {
            FilePath = "removed.cs",
            Side = "left",
            LineStart = 4,
            LineEnd = 5,
            IterationId = 6,
            BaseIteration = 2,
            ChangeTrackingId = 20,
            Body = "why"
        });
        var payload = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(posted!);
        var context = payload.GetProperty("threadContext");
        Assert.Equal(4, context.GetProperty("leftFileStart").GetProperty("line").GetInt32());
        Assert.False(context.TryGetProperty("rightFileStart", out _));
        var tracking = payload.GetProperty("pullRequestThreadContext");
        Assert.Equal(20, tracking.GetProperty("changeTrackingId").GetInt32());
        Assert.Equal(2, tracking.GetProperty("iterationContext").GetProperty("firstComparingIteration").GetInt32());
    }

    [Fact]
    public async Task ChangesFollowServerContinuationAndSkipFolders()
    {
        var provider = new AzDoProvider("org", "project", "repo", "Bearer example", handler: new FakeHttp(req =>
        {
            var uri = Uri.UnescapeDataString(req.RequestUri!.AbsoluteUri);
            if (uri.Contains("/iterations?")) return """{"value":[{"id":2},{"id":1}]}""";
            Assert.Contains("iterations/2/changes", uri);
            if (uri.Contains("$skip=100&$top=37"))
                return """{"changeEntries":[{"changeTrackingId":101,"changeType":"rename, edit","item":{"path":"/renamed"}}]}""";
            Assert.Contains("$skip=0", uri);
            return """{"nextSkip":100,"nextTop":37,"changeEntries":[{"item":{"path":"/x"}},{"item":{"gitObjectType":"tree"}}]}""";
        }));
        var (files, _) = await provider.GetChangedFilesAsync(1);
        Assert.Equal(2, files.Count);
        Assert.Equal(ChangeType.Rename, files[1].ChangeType);
        Assert.Equal(101, files[1].ChangeTrackingId);
    }

    [Fact]
    public void SameCommentIdInDifferentThreadsIsNotSelfEchoAndAckIsScoped()
    {
        List<CommentThread> threads = [new() { Id = 1, Comments = [new() { Id = 1 }] }, new() { Id = 2, Comments = [new() { Id = 1 }] }];
        var (first, snapshot) = ReplyClassifier.Classify(threads, [], new Dictionary<string, ThreadAckEntry>(), null,
            [new() { PublishedCommentId = 1, PublishedThreadId = 1 }], true);
        Assert.Equal(2, first!.NewThreadOthers.Single().ThreadId);
        var (next, _) = ReplyClassifier.Classify(threads, snapshot, new Dictionary<string, ThreadAckEntry>(), null, []);
        var unread = ReplyClassifier.MergeUnread(first, next, snapshot, new());
        Assert.Single(unread!.NewThreadOthers);
        var session = new ReviewSession { Id = "replies", Threads = new() { Items = threads, LastDeltas = next, Unread = unread } };
        _store.Save(session);
        _drafts.AcknowledgeReplies(session.Id, [(1, 1)]);
        Assert.Single(_store.Load(session.Id)!.Threads.Unread!.NewThreadOthers);
        _drafts.AcknowledgeReplies(session.Id, [(2, 1)]);
        Assert.Empty(_store.Load(session.Id)!.Threads.Unread!.NewThreadOthers);
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}

internal sealed class FakeHttp(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request), Encoding.UTF8, "application/json") });
}
