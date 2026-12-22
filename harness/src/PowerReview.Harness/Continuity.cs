namespace PowerReview.Harness;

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
