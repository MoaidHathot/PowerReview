using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public sealed class ArtifactTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, true);
    private PowerReviewConfig Config => new() { DataDir = _root, Artifacts = new() { Directory = Path.Combine(_root, "shared") } };

    [Fact]
    public void ActiveExpiringAndModifiedFilesAreIsolatedAcrossWorkspaces()
    {
        var one = new ReviewArtifacts(Config);
        var two = new ReviewArtifacts(Config.ForWorkspace("other"));
        var first = new ArtifactOwner("pr", "a", 1, "run", "experiment");
        using var active = one.Create(first);
        active.Retain();
        var edit = one.Create(first with { Comparison = "b", Iteration = 2, Kind = "playground", Editable = true });
        var file = Path.Combine(edit.Artifact.Directory, "Test.cs");
        File.WriteAllText(file, "original");
        edit.Retain();
        edit.Dispose();
        var peer = two.Create(first);
        peer.Retain();
        peer.Dispose();
        Assert.Contains(one.Inspect("pr", true, true), a => a.State == "would_remove");
        File.WriteAllText(file, "my changes");
        var cleanup = one.Inspect("pr", true);
        Assert.Contains(cleanup, a => a.State == "deferred");
        Assert.Contains(cleanup, a => a.State == "modified");
        active.Dispose();
        Assert.False(Directory.Exists(active.Artifact.Directory));
        Assert.True(File.Exists(file));
        Assert.Throws<ArgumentException>(() => one.Inspect("pr", true, discardModified: true));
        one.Inspect("pr", true, id: edit.Artifact.Id, discardModified: true);
        Assert.False(File.Exists(file));
        Assert.True(Directory.Exists(peer.Artifact.Directory));
    }

    [Fact]
    public void DeletionUsesTheRegisteredRootAndNeverRemovesUnownedData()
    {
        var cfg = Config;
        var sessions = new SessionStore(cfg);
        var catalog = new ReviewArtifacts(cfg);
        sessions.Save(new ReviewSession { Id = "a" });
        sessions.Save(new ReviewSession { Id = "b" });
        var owner = new ArtifactOwner("a", "rev", 1, "execution", "sample");
        var item = catalog.Create(owner);
        item.Retain();
        item.Dispose();
        var other = catalog.Create(owner with { Resource = "b" });
        other.Retain();
        other.Dispose();
        File.Delete(Path.Combine(other.Artifact.Directory, ".powerreview-owner"));
        cfg.Artifacts.Directory = Path.Combine(_root, "new-root");
        cfg.Artifacts.CleanupOnDelete = false;
        Assert.True(sessions.Delete("a"));
        Assert.True(Directory.Exists(item.Artifact.Directory));
        cfg.Artifacts.CleanupOnDelete = true;
        Assert.Equal(1, sessions.Clean());
        Assert.True(Directory.Exists(other.Artifact.Directory));
        Assert.Equal("removed", Assert.Single(catalog.Inspect("a", true)).State);
        Assert.Equal("preserved", Assert.Single(catalog.Inspect("b", true)).State);
    }
}
