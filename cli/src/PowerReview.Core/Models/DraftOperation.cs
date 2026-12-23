using System.Text.Json.Serialization;

namespace PowerReview.Core.Models;

/// <summary>
/// A local approval-gated operation that has not yet been applied to the remote provider.
/// Follows the lifecycle: Draft -> Pending -> Submitted.
/// </summary>
public class DraftOperation
{
    [JsonPropertyName("discussion_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiscussionVersion { get; set; }

    [JsonPropertyName("origin")]
    public ReviewOrigin? Origin { get; set; }

    [JsonPropertyName("finding")]
    public Finding? Finding { get; set; }

    [JsonPropertyName("side")]
    public string Side { get; set; } = "right";

    [JsonPropertyName("base_iteration")]
    public int? BaseIteration { get; set; }

    [JsonPropertyName("reviewed_commit")]
    public string? ReviewedCommit { get; set; }

    [JsonPropertyName("anchor")]
    public ReviewAnchor? Anchor { get; set; }

    [JsonPropertyName("previous_anchors")]
    public List<ReviewAnchor>? PreviousAnchors { get; set; }

    [JsonPropertyName("outdated")]
    public bool Outdated { get; set; }

    [JsonPropertyName("submission_in_progress")]
    public bool SubmissionInProgress { get; set; }

    [JsonPropertyName("operation_type")]
    public DraftOperationType OperationType { get; set; }

    [JsonPropertyName("status")]
    public DraftStatus Status { get; set; } = DraftStatus.Draft;

    [JsonPropertyName("author")]
    public DraftAuthor Author { get; set; } = DraftAuthor.User;

    [JsonPropertyName("author_name")]
    public string? AuthorName { get; set; }

    [JsonPropertyName("file_path")]
    public string FilePath { get; set; } = "";

    /// <summary>
    /// Null means a file-level comment (no specific line).
    /// </summary>
    [JsonPropertyName("line_start")]
    public int? LineStart { get; set; }

    [JsonPropertyName("line_end")]
    public int? LineEnd { get; set; }

    [JsonPropertyName("col_start")]
    public int? ColStart { get; set; }

    [JsonPropertyName("col_end")]
    public int? ColEnd { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("original_body")]
    public string? OriginalBody { get; set; }

    [JsonPropertyName("edits")]
    public List<DraftEdit>? Edits { get; set; }

    [JsonPropertyName("thread_id")]
    public int? ThreadId { get; set; }

    [JsonPropertyName("parent_comment_id")]
    public int? ParentCommentId { get; set; }

    [JsonPropertyName("comment_id")]
    public int? CommentId { get; set; }

    /// <summary>
    /// Provider-assigned thread id of the thread that was published as a result
    /// of this draft operation. Set on submit for <see cref="DraftOperationType.Comment"/>
    /// (which creates a new thread). Used by reply-classification to recognize
    /// our own server-side comments without ambiguity.
    /// </summary>
    [JsonPropertyName("published_thread_id")]
    public int? PublishedThreadId { get; set; }

    /// <summary>
    /// Provider-assigned comment id of the comment that was published as a
    /// result of this draft operation. Set on submit for
    /// <see cref="DraftOperationType.Comment"/> (the first comment of the new thread)
    /// and <see cref="DraftOperationType.Reply"/>. Used by reply-classification to
    /// recognize our own server-side comments and to suppress them as "self echo".
    /// </summary>
    [JsonPropertyName("published_comment_id")]
    public int? PublishedCommentId { get; set; }

    [JsonPropertyName("from_thread_status")]
    public ThreadStatus? FromThreadStatus { get; set; }

    [JsonPropertyName("to_thread_status")]
    public ThreadStatus? ToThreadStatus { get; set; }

    [JsonPropertyName("reaction")]
    public CommentReaction? Reaction { get; set; }

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = "";

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = "";

    [JsonIgnore]
    public bool CanEdit => Status == DraftStatus.Draft && OperationType is DraftOperationType.Comment or DraftOperationType.Reply;

    [JsonIgnore]
    public bool CanDelete => Status == DraftStatus.Draft;

    [JsonIgnore]
    public bool IsComment => OperationType is DraftOperationType.Comment or DraftOperationType.Reply;

    [JsonIgnore]
    public bool IsReply => OperationType == DraftOperationType.Reply || (OperationType == DraftOperationType.Comment && ThreadId.HasValue);

    [JsonIgnore]
    public bool IsAiAuthored => Author == DraftAuthor.Ai;
}

public sealed record DraftEdit(string At, string Actor, string Body, ReviewOrigin Origin);
