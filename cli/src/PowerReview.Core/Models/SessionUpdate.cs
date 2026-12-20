namespace PowerReview.Core.Models;

public sealed record OperationReceipt(string Fingerprint, string[] Ids);

public sealed record SessionEdit(long PreviousRevision, string PreviousUpdatedAt, string[] DraftIds,
    int HistoryStart, bool ReviewChanged, bool ArchiveChanged);

public sealed record SessionChanges(Dictionary<string, DraftOperation> Upsert, string[] Removed,
    ReviewEvent[] History, ReviewMetadata Metadata, SessionEdit LastChange,
    ReviewState? Review = null, Dictionary<string, DraftOperation>? DeletedDrafts = null,
    Dictionary<string, OperationReceipt>? ClientOperations = null);

/// <summary>Exactly one of unchanged, changes, or an authoritative snapshot.</summary>
public sealed record SessionUpdate(string Id, long PreviousRevision, long Revision, string UpdatedAt,
    bool Unchanged = false, SessionChanges? Changes = null, ReviewSession? Session = null, string Workspace = "default");
