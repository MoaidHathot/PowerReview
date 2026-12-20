namespace PowerReview.Core.Models;

// A snapshot deliberately omits draft operations, proposals, acknowledgements,
// human and agent progress and machine-specific checkout locations.
public sealed record ReviewSnapshot(string Resource, string Workspace, string? Account, string Comparison,
    ProviderInfo Provider, PullRequestInfo PullRequest, IterationMeta Iteration, ChangedFile[] Files,
    string? DiscussionsAt, CommentThread[] Discussions, CheckReport? Checks);

public sealed record SnapshotDescriptor(string Id, string Resource, string Workspace, string Comparison,
    string Url, string Title, IterationMeta Iteration, int FileCount, int DiscussionCount,
    string? DiscussionsAt, string? ChecksAt, string? Warning);

public sealed record SnapshotChanges(string From, string To, bool ComparisonChanged, bool MetadataChanged, bool ChecksChanged,
    string[] AddedFiles, string[] RemovedFiles, string[] ChangedFiles, string[] UnverifiedFiles,
    int[] NewDiscussions, int[] UpdatedDiscussions, int[] RemovedDiscussions);
