namespace PowerReview.Core.Models;

public record DiscoveryReason(string Kind, string Source = "azure_devops", string? Rule = null, string? File = null,
    string? Topic = null, string? Location = null, int? Line = null, int? ThreadId = null, int? CommentId = null);

public record DiscoveryMention(int ThreadId, int CommentId, string At, string Author, string Url, bool Acknowledged = false, long? EventId = null);
public record DiscoveryReviewer(string Id, string DisplayName, string? UniqueName, int Vote, bool IsRequired, bool IsContainer, bool HasDeclined);
public record VoteUpdate(string? Id, string Name, int Vote, string At);
public record DiscoveryTokens(string RevisionToken, string ConversationToken, string AssignmentToken, string HealthToken,
    string AvailabilityToken, string DiscoveryToken, string EventToken, string ChangeToken);
public record DiscoveryEvent(long Id, string Url, string Type, string ObservedAt, string? Commit, string? Previous,
    string? Current, int? ThreadId = null, int? CommentId = null, bool Acknowledged = false);

public record DiscoverySweep(string Before, int Skip);

public record DiscoveryQuery(string? Organization = null, string? Project = null, string Scope = "all", string? Search = null,
    string Sort = "attention", string Refresh = "fast", string Mode = "all", string? State = null, long? Since = null,
    int[]? HintPrs = null, bool Checks = false, bool UnreadOnly = false, string? ExpectedUser = null,
    string Channel = "default", bool DirectOnly = false, bool Preview = false, DiscoverySweep? InitialSweep = null,
    bool Paced = false)
{
    /// <summary>Give this configured subscription the next turn in a paced refresh.</summary>
    public string? PreferredRepository { get; init; }
}

public record RepositoryMatch(string Key, string Availability, string? Path, string? WorkingPath, string? Destination, string[] Candidates);
public record RepositoryInventory(List<RepositoryMatch> Items, List<string> Warnings);

public record ReviewAssessment(string Name, string Status, string Summary, int Findings = 0);
public record ReviewReceipt(string Url, string Commit, string Profile, string Owner, string CompletedAt, ReviewAssessment[] Outputs,
    int FilesReviewed, int FilesTotal, string? RevisionToken = null);
public record ReviewClaim(string Url, string Commit, string Profile, string Owner, string LeaseId, DateTimeOffset Until, string? RevisionToken);
