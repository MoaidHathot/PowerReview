using System.Text.Json.Serialization;

namespace PowerReview.Core.Models;

public sealed record ReviewOrigin(string? ClientId = null, string? ReviewerId = null, string? ExecutionId = null);

// Advisory opinion, independent of file progress, leases, votes and draft approvals.
public sealed record Assessment(string Snapshot, string Comparison, string Conclusion,
    string Summary, int Reviewed, int Total, int Findings, int Leads);
public sealed record AssessmentReceipt(ReviewOrigin Origin, Assessment Result, string[] DraftIds,
    string At, string Fingerprint);

public record LocalReview(string Mode, string? Base, string? Head, bool IncludeUntracked = false);
public record ReviewPoint(int? Iteration, string? Commit, string? ObjectId, string At);
public record ReviewEvent(string At, string Kind, string? File = null, string? Commit = null,
    string? Actor = null, string? Id = null, string? ActorType = null, ReviewOrigin? Origin = null,
    string? Workspace = null, long? Revision = null);

public sealed record HistoryQuery(string? DraftId = null, string? Kind = null, string? Client = null, string? Reviewer = null,
    string? Execution = null, long? SinceRevision = null, int Offset = 0, int Limit = 100);

public record Finding(string Severity, string Category, double? Confidence = null, bool Blocking = false,
    [property: JsonPropertyName("suggested_fix_available")] bool SuggestedFixAvailable = false,
    [property: JsonPropertyName("follow_up")] string? FollowUp = null);

public record CheckItem(string Kind, string Name, string State, bool Required,
    string? Url = null, string? Detail = null, string? File = null, int? Line = null, int? Build = null);
public record CheckReport(string CheckedAt, string? Commit, List<CheckItem> Items, List<string> Warnings);
