using System.Text.Json;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public class SessionStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SessionStore _store;

    public SessionStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "powerreview-tests-" + Guid.NewGuid().ToString("N")[..8]);
        _store = new SessionStore(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private static ReviewSession CreateTestSession(string id = "test-session")
    {
        var now = DateTime.UtcNow.ToString("o");
        return new ReviewSession
        {
            Id = id,
            Provider = new ProviderInfo
            {
                Type = ProviderType.AzDo,
                Organization = "testorg",
                Project = "testproject",
                Repository = "testrepo",
            },
            PullRequest = new PullRequestInfo
            {
                Id = 42,
                Url = "https://dev.azure.com/testorg/testproject/_git/testrepo/pullrequest/42",
                Title = "Test PR",
                SourceBranch = "feature/test",
                TargetBranch = "main",
            },
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    [Fact]
    public void IndexReconcilesSameSizeReplacementsMissingRowsAndDamagedCache()
    {
        var s = CreateTestSession();
        _store.Save(s);
        var path = _store.GetSessionPath(s.Id);
        var cache = Path.Combine(_tempDir, ".index", "summaries.db");
        Assert.Equal("Test PR", Assert.Single(_store.List()).PrTitle);
        Assert.True(File.Exists(cache));
        var copy = Assert.Single(_store.List());
        copy.PrTitle = "mutated view";
        Assert.Equal("Test PR", Assert.Single(_store.List()).PrTitle);
        var date = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path + ".next", File.ReadAllText(path).Replace("Test PR", "Next PR"));
        File.SetLastWriteTimeUtc(path + ".next", date);
        File.Replace(path + ".next", path, null);
        Assert.Equal("Next PR", Assert.Single(new SessionStore(_tempDir).List()).PrTitle);
        Assert.Equal("Next PR", Assert.Single(_store.List()).PrTitle);
        File.WriteAllText(cache, "corrupted");
        Assert.Equal("Next PR", Assert.Single(new SessionStore(_tempDir).List()).PrTitle);
        Assert.True(new FileInfo(cache).Length > 100);
        File.Delete(path);
        Assert.Empty(_store.List());
        Assert.Empty(new SessionStore(_tempDir).List());
    }

    [Fact]
    public void Save_CreatesFile()
    {
        var session = CreateTestSession();
        _store.Save(session);

        var path = _store.GetSessionPath("test-session");
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void SaveAndLoad_RoundTrips()
    {
        var session = CreateTestSession();
        session.DraftOperations["draft-1"] = new DraftOperation
        {
            FilePath = "src/main.cs",
            LineStart = 10,
            Body = "Fix this",
            Status = DraftStatus.Draft,
            Author = DraftAuthor.User,
            CreatedAt = DateTime.UtcNow.ToString("o"),
            UpdatedAt = DateTime.UtcNow.ToString("o"),
        };

        _store.Save(session);
        var loaded = _store.Load("test-session");

        Assert.NotNull(loaded);
        Assert.Equal("test-session", loaded.Id);
        Assert.Equal(ReviewSession.CurrentVersion, loaded.Version);
        Assert.Equal(ProviderType.AzDo, loaded.Provider.Type);
        Assert.Equal("testorg", loaded.Provider.Organization);
        Assert.Equal(42, loaded.PullRequest.Id);
        Assert.Equal("Test PR", loaded.PullRequest.Title);
        Assert.Single(loaded.DraftOperations);
        Assert.True(loaded.DraftOperations.ContainsKey("draft-1"));
        Assert.Equal("Fix this", loaded.DraftOperations["draft-1"].Body);
    }

    [Fact]
    public void Load_NonexistentSession_ReturnsNull()
    {
        var result = _store.Load("does-not-exist");
        Assert.Null(result);
    }

    [Fact]
    public void Delete_ExistingSession_RemovesFile()
    {
        var session = CreateTestSession();
        _store.Save(session);

        var deleted = _store.Delete("test-session");
        Assert.True(deleted);
        Assert.False(File.Exists(_store.GetSessionPath("test-session")));
    }

    [Fact]
    public void Delete_NonexistentSession_ReturnsFalse()
    {
        var deleted = _store.Delete("nonexistent");
        Assert.False(deleted);
    }

    [Fact]
    public void List_ReturnsAllSessions()
    {
        _store.Save(CreateTestSession("session-1"));
        _store.Save(CreateTestSession("session-2"));

        var summaries = _store.List();
        Assert.Equal(2, summaries.Count);
        Assert.Contains(summaries, s => s.Id == "session-1");
        Assert.Contains(summaries, s => s.Id == "session-2");
    }

    [Fact]
    public void List_EmptyDir_ReturnsEmpty()
    {
        var summaries = _store.List();
        Assert.Empty(summaries);
    }

    [Fact]
    public void Clean_DeletesAllSessions()
    {
        _store.Save(CreateTestSession("s1"));
        _store.Save(CreateTestSession("s2"));
        _store.Save(CreateTestSession("s3"));

        var count = _store.Clean();
        Assert.Equal(3, count);
        Assert.Empty(_store.List());
    }

    [Fact]
    public void Save_UpdatesTimestamp()
    {
        var session = CreateTestSession();
        var originalTimestamp = session.UpdatedAt;

        // Small delay to ensure timestamp differs
        Thread.Sleep(10);
        _store.Save(session);

        Assert.NotEqual(originalTimestamp, session.UpdatedAt);
    }

    [Fact]
    public void GetSessionPath_ReturnsExpectedPath()
    {
        var path = _store.GetSessionPath("my-session");
        Assert.EndsWith("my-session.json", path);
        Assert.StartsWith(_tempDir, path);
    }

    [Fact]
    public void ComputeId_IsDeterministic()
    {
        var id1 = ReviewSession.ComputeId(ProviderType.AzDo, "org", "proj", "repo", 42);
        var id2 = ReviewSession.ComputeId(ProviderType.AzDo, "org", "proj", "repo", 42);
        Assert.Equal(id1, id2);
    }

    [Fact]
    public void ComputeId_IsLowercase()
    {
        var id = ReviewSession.ComputeId(ProviderType.AzDo, "MyOrg", "MyProject", "MyRepo", 1);
        Assert.Equal(id, id.ToLowerInvariant());
    }

    [Fact]
    public void ComputeId_SanitizesSpecialChars()
    {
        var id = ReviewSession.ComputeId(ProviderType.AzDo, "my org", "my project", "my repo", 1);
        Assert.DoesNotContain(" ", id);
        Assert.Matches("^[a-z0-9_-]+$", id);
    }

    // --- Migration ---

    [Fact]
    public void Load_MigratesV4ToCurrent_AddsProposalsFixWorktreeMetadataAndDraftOperations()
    {
        // Create a v4-style session (manually set version to 4)
        var now = DateTime.UtcNow.ToString("o");
        var session = new ReviewSession
        {
            Id = "migration-test",
            Version = 4,
            Provider = new ProviderInfo { Type = ProviderType.AzDo, Organization = "org", Project = "proj", Repository = "repo" },
            PullRequest = new PullRequestInfo { Id = 1, Title = "Test" },
            CreatedAt = now,
            UpdatedAt = now,
        };

        // Save as v4 (bypass normal save which sets version)
        var json = System.Text.Json.JsonSerializer.Serialize(session, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
        });
        Directory.CreateDirectory(Path.GetDirectoryName(_store.GetSessionPath("migration-test"))!);
        File.WriteAllText(_store.GetSessionPath("migration-test"), json);

        // Load should trigger migration
        var loaded = _store.Load("migration-test");

        Assert.NotNull(loaded);
        Assert.Equal(ReviewSession.CurrentVersion, loaded.Version);
        Assert.NotNull(loaded.Proposals);
        Assert.Empty(loaded.Proposals);
        Assert.NotNull(loaded.DraftOperations);
        Assert.Empty(loaded.DraftOperations);
        Assert.Null(loaded.FixWorktree);
        Assert.NotNull(loaded.Metadata);
        Assert.Equal(0, loaded.Metadata.Files.Total);
    }
}
