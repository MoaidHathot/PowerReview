namespace PowerReview.Core.Models;

public sealed record ThreadTracking(int? ChangeTrackingId, int? OriginalBase, int? OriginalIteration,
    int? TrackedBase, int? TrackedIteration, string? OriginalPath, ReviewAnchor? OriginalLeft, ReviewAnchor? OriginalRight);

public sealed record AnchorMapping(string State, ReviewAnchor Original, ReviewAnchor? Current, string? Reason = null);

public sealed record LocationQuery(string GroupBy = "hunk", int Distance = 3, string? File = null,
    bool IncludeDrafts = true, bool IncludePublished = true, bool IncludeResolved = true, bool Details = false,
    string[]? Workspaces = null, string? LocationId = null, int Offset = 0, int Limit = 100, int? Context = null,
    bool IncludeDraftReplies = true);

public sealed record ReviewAnchor(string? File, string Side, int? Start, int? End, int? Column, int? EndColumn,
    string? Commit, int? Iteration, int? BaseIteration, string Basis, string? Comparison = null);

public sealed record LocationMember(string Id, string Kind, string Workspace, string Status, ReviewAnchor Anchor,
    string? Author, string? Body, int? ThreadId, string? DraftId, string[] LinkedDraftIds,
    LocationMember[] DraftReplies, CommentThread? Discussion = null, DraftOperation? Operation = null);

public sealed record LocationContext(int Start, List<string> Lines);
public sealed record CommentLocation(string Id, string Kind, string Comparison, string? File, string Side,
    int? Start, int? End, LocationMember[] Members, LocationContext? Context = null);
public sealed record LocationPage(int Total, int Offset, int DistinctItems, Dictionary<string, long> Revisions,
    CommentLocation[] Items, string[] Warnings);
