namespace PowerReview.Harness;

public sealed record ThreadMessage(int Id, string Author, bool Mine, string Body, string At, bool Liked);
public sealed record PersonalThread(int Id, Location Location, int? OriginalIteration, string State, bool Active,
    string Version, ThreadMessage[] Messages, bool Pending);
public enum ThreadAction { None, Reply, Reopen, Resolve, Close, Like }
public sealed record ThreadCitation(string Id, string? File = null, string? Lines = null, string? Side = null);
public sealed record ThreadJudgment(int ThreadId, string ThreadVersion, string ThreadState, Location Location,
    int? OriginalIteration, string Subject, FollowUpOutcome Outcome, string Reason, double Confidence,
    string[] Evidence, ThreadAction Action, string? Reply, int? TargetComment, bool Private = false,
    ThreadCitation[]? Citations = null, string? EvidenceIssue = null, bool Revalidated = false);

// Observed state and reviewer judgments deliberately use different contracts.
public sealed record PriorReview(string RunId, string Version, string Snapshot, string Conclusion,
    string Summary, DateTimeOffset Started, string? Iteration);
public sealed record DiscussionEntry(string Id, string Author, string Body, string? Updated, bool Deleted);
public sealed record PriorFeedback(string DraftId, string State, string? Body, string? FollowUp,
    string? Thread, string? Comment, string? ThreadState, DiscussionEntry[] Conversation, string[] Events,
    bool CanReply, bool CanReopen);
public sealed record PreviousExperiment(string EvidenceId, ExperimentDefinition Definition, ExperimentResult Result, bool Private);
public sealed record PriorFinding(string Key, string RunId, string FindingId, Concern Concern, FindingState State,
    bool Private, string AnchorState, Location? CurrentLocation, PriorFeedback? Feedback, PreviousExperiment[] Experiments,
    bool SameConfiguration, bool Revisit, string? LastOutcome = null, string? Delta = null, HumanRating? Rating = null);
public sealed record ReviewHistory(PriorReview[] Reviews, PriorFinding[] Findings);
public interface IReviewHistorySource
{
    Task<ReviewHistory> HistoryAsync(RunHeader header, Subject subject, long revision, CancellationToken ct);
}

public enum FollowUpOutcome { Addressed, PartiallyAddressed, StillApplies, Regressed, Obsolete, NeedsHuman }
public enum FollowUpAction { None, Reply, Reopen, NewComment }
public sealed record ExperimentComparison(string Original, string? Current, string Status);
public sealed record FollowUp(string Previous, string Title, string? CurrentFinding, FollowUpOutcome Outcome,
    FollowUpAction Action, string Reason, double Confidence, string[] Evidence, string? Thread, string? ThreadState,
    string? Message, ExperimentComparison[] Experiments, bool Private = false);
