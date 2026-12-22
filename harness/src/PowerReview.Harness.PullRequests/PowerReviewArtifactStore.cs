using PowerReview.Core.Configuration;
using PowerReview.Core.Store;

namespace PowerReview.Harness.PullRequests;

public sealed class PowerReviewArtifactStore(PowerReviewConfig platform, string? directory = null) : IReviewArtifactStore
{
    public IReviewArtifact Create(Subject subject, string runId, string kind, string? assignment = null, bool editable = false)
    {
        if (platform.Workspace != subject.Metadata["workspace"]) throw new InvalidOperationException("Artifact workspace mismatch.");
        int? iteration = int.TryParse(subject.Metadata.GetValueOrDefault("iteration"), out var n) ? n : null;
        var owner = new ArtifactOwner(subject.Metadata["resource"], subject.Version, iteration, runId, kind, assignment, editable);
        return new Lease(new ReviewArtifacts(platform).Create(owner, directory));
    }

    private sealed class Lease(ReviewArtifacts.ArtifactLease lease) : IReviewArtifact
    {
        public string Id => lease.Artifact.Id;
        public string Directory => lease.Artifact.Directory;
        public void Retain() => lease.Retain();
        public void Dispose() => lease.Dispose();
    }
}
