using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerReview.Harness;

public enum DeliveryMode { Report, Assessment, Drafts }
public interface IServiceWaitSource { IDisposable ObserveWaits(Action<TimeSpan> credit); }
public enum ReplayStage { Investigate, Verify, Render }
public enum FindingState { Confirmed, Lead, Question, Dismissed }
public enum CoverageState { Reviewed, Excluded, Unavailable, Outstanding }
public enum Severity { Info, Low, Medium, High, Critical }

public sealed record ReviewTarget(string Module, string Address, string Workspace = "default",
    string? Snapshot = null, string? Since = null);
public sealed record ReviewRequest(ReviewTarget Target, string Profile = "default", DeliveryMode Delivery = DeliveryMode.Report,
    string? Question = null, Location? Selection = null, string? Overlay = null,
    string? Parent = null, ReplayStage From = ReplayStage.Investigate, bool PlanOnly = false, bool Independent = false,
    string? Agent = null, ConversationTurn[]? Conversation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Depth = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dialogue? Dialogue = null);

/// <summary>How a question is asked, and in what company. Reviews have none of this.</summary>
/// <param name="Mode">explore, investigate or challenge.</param>
/// <param name="Self">Who answers.</param>
/// <param name="Team">Who else may be asked. Empty if the user wants this agent alone.</param>
/// <param name="Memory">What the conversation has established. Its agents keep it, and the user can correct it.</param>
/// <param name="Shown">What the user put in front of the agent, by name.</param>
public sealed record Dialogue(string Mode, Participant Self, Participant[] Team, string[]? Memory = null, string[]? Shown = null);
/// <param name="Focus">What the agent is told about itself.</param>
/// <param name="Good">What others are told about it.</param>
public sealed record Participant(string Role, string Name, string Focus, string Good = "");

/// <summary>Something said earlier, and by whom.</summary>
/// <param name="You">The agent that reads this said it.</param>
/// <param name="To">Whom the user asked.</param>
/// <param name="Version">The version of the code it was about.</param>
/// <param name="Evidence">What it rested on, by name.</param>
public sealed record ConversationTurn(string Speaker, string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool You = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? To = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? At = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Model = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Evidence = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Contribution[]? Consulted = null);
/// <summary>What another agent said when the speaker asked it.</summary>
public sealed record Contribution(string Speaker, string Task, string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool You = false);
public sealed record Citation(string Evidence, string Label, string? Locator = null);
public sealed record ReviewExhibit(string Title, string Kind, string[] Columns, string[][] Rows, string Evidence);

public enum FigureKind { Table, Bar, Line, Scatter }
public enum FigureBasis { Measured, Estimated, Illustrative }
/// <summary>Data to look at. The first column has the names or the x values, the others have numbers.</summary>
/// <param name="Basis">Where the numbers come from. Measured ones name the evidence. Null if they claimed to be measured and weren't.</param>
/// <param name="Note">How it was calculated, or what to keep in mind.</param>
public sealed record Figure(string Title, FigureKind Kind, string[] Columns, string[][] Rows, string? Evidence = null, FigureBasis? Basis = null, string? Note = null);
/// <summary>Something only the user knows or decides.</summary>
/// <param name="Why">What depends on it.</param>
public sealed record Inquiry(string Question, string? Why = null, string[]? Options = null);
/// <summary>What another agent added to an answer.</summary>
/// <param name="Problem">Why it has nothing to say.</param>
public sealed record Consultation(string Role, string Name, string Task, string Text, Citation[] Citations, string? Problem = null, Figure[]? Exhibits = null, double Seconds = 0);
/// <param name="AlsoRead">What the agents looked at without citing it.</param>
/// <param name="Memory">What the conversation has established by now, or null if this answer changed nothing about it.</param>
public sealed record ConversationAnswer(string Text, string? ProposedBody, Citation[] Citations, Figure[] Exhibits, string[] Contributors,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Citation[]? AlsoRead = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Consultation[]? Team = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Inquiry? Inquiry = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Memory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null);

// Resource and aspect have module-defined meanings. Ranges, when present, are 1-based and inclusive.
public sealed record Location(string Resource, int? Start = null, int? End = null, string? Aspect = null);
public sealed record ReviewPart(string Id, Location Location, string Text, string? Unavailable = null,
    string? Excluded = null, string? Topic = null, Location? Alternate = null);
public sealed record Reference(string Name, string Source, string Content, bool Private = true);
public sealed record Subject(string Version, string Snapshot, string Title, string Overview,
    ReviewPart[] Parts, Reference[] References, Dictionary<string, string> Metadata);

public sealed record Slice(string Topic, string[] Parts, string Role = "investigator", string? Parent = null);
public sealed record ReviewPlan(string Intent, Slice[] Slices);
public sealed record Coverage(string Part, CoverageState State, string? Reason = null);
public sealed record Concern(string Title, string Condition, string Claim, string Impact, string Recommendation,
    Severity Severity, string Category, Location Location, string[] Evidence, string? Replacement = null,
    Citation[]? Citations = null, ReviewExhibit[]? Exhibits = null);
public sealed record Observation(string Id, string Assignment, Concern Concern, bool Private = false);
public sealed record Relation(string Kind, string Target, string Reason);
public sealed record Finding(string Id, Concern Concern, FindingState State, string Reason, double Confidence,
    string[] Observations, Relation[] Relations, bool Private = false);
public sealed record Feedback(string Id, Location Location, string Body, string Status, bool CanReply = false);
public sealed record Discussions(long Revision, Feedback[] Items, PersonalThread[]? Personal = null);
public sealed record Draft(string Finding, string Body, string? ReplyTo = null, bool Reopen = false, string? Previous = null,
    ThreadAction? ThreadAction = null, int? TargetComment = null);
public sealed record DeliveryReceipt(string[] DraftIds, string AssessmentId);
public sealed record RunUsage(int AgentCalls, int ToolCalls, int Experiments, long InputTokens,
    long OutputTokens, double ElapsedSeconds, int RecoveredWithoutTools = 0);
public sealed record ReviewReport(string RunId, string Reviewer, string Version, string Snapshot, string Conclusion,
    string Summary, ReviewPlan Plan, Coverage[] Coverage, Observation[] Observations, Finding[] Findings,
    Draft[] Drafts, string[] Limitations, long? DiscussionRevision = null, RunUsage? Usage = null, DeliveryReceipt? Receipt = null,
    FollowUp[]? FollowUps = null, ConversationAnswer? Answer = null, ThreadJudgment[]? ThreadReviews = null);

public sealed record Budget(int MaxAgents = 256, int Parallelism = 3, int MaxTools = 512, int MaxExperiments = 4,
    int Seconds = 7200, int AgentSeconds = Budget.DefaultAgentSeconds, int MaxInputChars = 96000, int MaxEvidenceChars = 20000,
    int MaxDelegationDepth = 2, int MaxToolsPerAgent = 12)
{
    public const int DefaultAgentSeconds = 40 * 60;

    public void Validate()
    {
        if (MaxAgents < 1 || Parallelism is < 1 or > 64 || MaxTools < 0 || MaxToolsPerAgent < 0 || MaxExperiments < 0 || MaxDelegationDepth is < 0 or > 8 ||
            Seconds is < 1 or > 86400 || AgentSeconds is < 1 or > 86400 || MaxInputChars < 4000 || MaxEvidenceChars < 256)
            throw new ArgumentException("Invalid review budget.");
    }
}

public sealed record AgentSettings(string Runtime = "copilot", string Model = "gpt-6.3-astra", string? Effort = null,
    string? Instructions = null, string[]? Tools = null, string[]? DelegateTo = null);
public sealed record HarnessOptions(string Reviewer, Budget Budget, Dictionary<string, AgentSettings> Agents,
    string ConfigurationId, int Retries = 1, bool ImplicitBudget = false)
{
    /// <summary>Pictures that belong to a question. They go to the agent and aren't kept with the run.</summary>
    public AgentImage[] Images { get; init; } = [];
}

public interface IReviewModule
{
    string Name { get; }
    Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct);
}

public interface IReviewStrategy
{
    Task<ReviewReport> ReviewAsync(ReviewContext context, CancellationToken ct);
}

public interface IReviewStep<in TInput, TOutput>
{
    Task<TOutput> ExecuteAsync(TInput input, ReviewContext context, CancellationToken ct);
}

public interface IReviewPublisher
{
    Task<Discussions> DiscussionsAsync(Subject subject, CancellationToken ct);
    Task<DeliveryReceipt> DeliverAsync(Subject subject, ReviewReport report, DeliveryMode mode, CancellationToken ct);
}

public sealed record EvidenceAsset(string Title, string Kind, string? Url = null, string? MimeType = null,
    string? Data = null, string? Locator = null);
public sealed record ToolResult(string Source, string Content, string? Version = null, bool Private = false,
    EvidenceAsset[]? Assets = null);
public sealed record Evidence(string Id, string Tool, JsonElement Input, ToolResult Result, DateTimeOffset ObservedAt, string? Assignment = null);
public sealed record ReviewTool(string Name, string Description, Func<JsonElement, CancellationToken, Task<ToolResult>> Execute,
    bool Experiment = false, bool Cache = true, string[]? Roles = null,
    Func<string, JsonElement, CancellationToken, Task<ToolResult>>? ExecuteForAssignment = null);

public interface IContextProvider
{
    Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct);
}

// The runtime can only request tools already bound to the assignment. The host
// performs permission checks, metering, caching and provenance capture.
public sealed record AgentTool(string Name, string Description, Func<JsonElement, CancellationToken, Task<string>> Call);
public sealed record AgentAssignment(string Id, string Role, AgentSettings Settings, string Instructions, string Input,
    string OutputSchema, AgentTool[] Tools)
{
    // The harness starts the per-attempt clock only after it acquires a slot.
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(Budget.DefaultAgentSeconds);
    /// <summary>Who the agent is, if its role doesn't say it well enough.</summary>
    public string? Persona { get; init; }
    public AgentImage[] Images { get; init; } = [];
}
/// <param name="Data">The picture itself, in Base64.</param>
public sealed record AgentImage(string Name, string MimeType, string Data);
public sealed record AgentResponse(string Content, long InputTokens = 0, long OutputTokens = 0);
public sealed record AgentResult<T>(T Value, string[] Evidence, bool Private)
{
    /// <summary>The agent had to start again without tools. Whatever it learned from them before is lost to it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool WithoutTools { get; init; }
}
/// <summary>What a conversation gives an agent beyond its input. Its colleagues answer through tools, and need a place to work meanwhile.</summary>
public sealed record Company(string? Persona = null, AgentTool[]? Colleagues = null, AgentImage[]? Images = null);

public interface IAgentRuntime
{
    Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct);
}

public sealed class ReviewLimitException(string message) : Exception(message);
public sealed class ReviewDeadlineException(int seconds, Exception inner) : TimeoutException(
    $"Review reached its {TimeSpan.FromSeconds(seconds):g} time limit. Finished steps are saved: resume to continue from there, or allow more time.", inner);
/// <summary>Use only if the publisher knows that nothing was committed and feedback changed.</summary>
public sealed class FeedbackChangedException(string message, Exception inner) : Exception(message, inner);
public sealed class AgentOutputException(string message, Exception? inner = null) : Exception(message, inner);
