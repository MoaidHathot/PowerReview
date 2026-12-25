using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Services;

/// <summary>Where a draft written for an earlier version belongs now.</summary>
public sealed record DraftMove(string Id, string File, int Start, int End);

/// <summary>
/// Manages approval-gated draft operations within a review session.
/// All mutations acquire a file lock, load the session, mutate, save, and release.
/// </summary>
public sealed class SessionService
{
    private readonly SessionStore _store;

    public SessionService(SessionStore store)
    {
        _store = store;
    }

    public (string Id, DraftOperation Operation) CreateDraftComment(string sessionId, CreateDraftOperationRequest request, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);

        var operation = MakeComment(session, request);
        return SaveNewOperation(session, operation, request);
    }

    private static DraftOperation MakeComment(ReviewSession session, CreateDraftOperationRequest request, HashSet<string>? knownFiles = null)
    {
        var body = request.Body ?? "";
        if (string.IsNullOrWhiteSpace(body))
            throw new SessionServiceException("Comment body cannot be empty.");

        var filePath = request.FilePath ?? "";
        if (!string.IsNullOrEmpty(filePath))
        {
            var normalized = NormalizePath(filePath);
            var fileExists = knownFiles?.Contains(normalized) ?? session.Files.Any(f =>
                NormalizePath(f.Path).Equals(normalized, StringComparison.OrdinalIgnoreCase));

            if (!fileExists)
                throw new SessionServiceException(
                    $"File '{filePath}' is not part of this PR's changed files. " +
                    "Use 'files' command to see the list of changed files.");
        }

        var operation = CreateBaseOperation(DraftOperationType.Comment, request);
        if (request.Side is not ("left" or "right")) throw new SessionServiceException("Side must be left or right.");
        if (request.LineStart <= 0 || request.LineEnd < request.LineStart || request.ColStart <= 0 || request.ColEnd <= 0 ||
            request.LineEnd.HasValue && !request.LineStart.HasValue)
            throw new SessionServiceException("Invalid comment range.");
        if (request.Finding is { } finding && (finding.Severity is not ("info" or "low" or "medium" or "high" or "critical")
            || finding.Confidence is < 0 or > 1 || string.IsNullOrWhiteSpace(finding.Category)))
            throw new SessionServiceException("Invalid severity, category or confidence.");
        operation.Finding = request.Finding;
        operation.ReviewedCommit = session.Iteration.SourceCommit;
        if (request.ExpectedCommit != null && request.ExpectedCommit != operation.ReviewedCommit)
            throw new SessionServiceException("The diff is no longer current. Reopen the current revision to comment.");
        if (request.BaseIteration is int basis && (basis < 1 || basis > session.Iteration.Id))
            throw new SessionServiceException("Invalid base iteration.");
        operation.BaseIteration = request.BaseIteration;
        operation.Side = request.Side;
        operation.FilePath = filePath;
        operation.LineStart = request.LineStart;
        operation.LineEnd = request.LineEnd;
        operation.ColStart = request.ColStart;
        operation.ColEnd = request.ColEnd;
        operation.Body = body;
        operation.Anchor = AnchorFor(session, operation);

        return operation;
    }

    internal static ReviewAnchor AnchorFor(ReviewSession session, DraftOperation op)
    {
        var historical = op.ReviewedCommit != null && op.ReviewedCommit != session.Iteration.SourceCommit;
        var iteration = historical ? session.Review.Iterations.LastOrDefault(i => i.SourceCommit == op.ReviewedCommit) : session.Iteration;
        var file = NormalizePath(op.FilePath);
        if (op.Side == "left" && !historical)
            file = session.Files.FirstOrDefault(f => f.Path == file)?.OriginalPath ?? file;
        var commit = op.Side == "right" ? op.ReviewedCommit : op.BaseIteration.HasValue
            ? session.Review.Iterations.LastOrDefault(i => i.Id == op.BaseIteration)?.SourceCommit : iteration?.CommonCommit;
        return new(file, op.Side, op.LineStart, op.LineEnd ?? op.LineStart, op.ColStart, op.ColEnd, commit,
            iteration?.Id, op.BaseIteration, op.ReviewedCommit == null || commit == null ? "unverified" : "current",
            historical || op.ReviewedCommit == null ? null : ReviewService.ComparisonId(session));
    }

    public string[] CreateDraftBatch(string sessionId, IEnumerable<CreateDraftOperationRequest> requests,
        DraftAuthor? author, string? expectedCommit = null, string? clientOperationId = null)
    {
        using var lck = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        if (expectedCommit != null && expectedCommit != session.Iteration.SourceCommit)
            throw new SessionServiceException("The reviewed commit has changed.");
        var incoming = requests.Take(101).ToArray();
        if (incoming.Length > 100) throw new SessionServiceException("At most 100 drafts per batch.");
        if (clientOperationId != null && incoming.Any(x => x.ClientOperationId != null))
            throw new SessionServiceException("Use either a batch ID or individual operation IDs.");
        var batch = Token(clientOperationId, author, new { incoming, expectedCommit, kind = "batch" });
        if (Replay(session, batch) is { } previous) return previous;
        var ids = new List<string>();
        var created = new List<string>();
        var files = session.Files.Select(f => NormalizePath(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var request in incoming)
        {
            var op = MakeComment(session, request, files);
            op.Origin = _store.Origin;
            op.Author = author ?? op.Author;
            var token = Token(request.ClientOperationId, op.Author, new { request, op.OperationType });
            if (Replay(session, token) is { } saved) { ids.Add(saved.Single()); continue; }
            var id = Guid.NewGuid().ToString("D");
            session.DraftOperations.Add(id, op);
            Record(session, token, [id]);
            created.Add(id);
            session.History.Add(new(op.CreatedAt, "drafted", op.FilePath, session.Iteration.SourceCommit, op.AuthorName ?? op.Author.ToString(), id,
                op.Author == DraftAuthor.Ai ? "ai" : "human"));
            ids.Add(id);
        }
        if (created.Count > 0)
        {
            Record(session, batch, ids.ToArray());
            _store.SaveDrafts(session, created, created.Count);
        }
        return ids.ToArray();
    }

    /// <summary>Record one assessment and its AI drafts in a single session replacement.
    /// The execution identity, not the prose or a file location, identifies an exact retry.</summary>
    public AssessmentReceipt RecordAssessment(string sessionId, Assessment assessment,
        IReadOnlyList<CreateDraftOperationRequest> drafts, long expectedRevision)
    {
        var origin = _store.Origin;
        if (string.IsNullOrWhiteSpace(origin.ReviewerId) || string.IsNullOrWhiteSpace(origin.ExecutionId) ||
            string.IsNullOrWhiteSpace(origin.ClientId))
            throw new SessionServiceException("An assessment requires a client, reviewer and execution ID.");
        if (drafts.Count > 100 || string.IsNullOrWhiteSpace(assessment.Conclusion) || assessment.Summary.Length > 8192 ||
            assessment.Reviewed < 0 || assessment.Total < assessment.Reviewed || assessment.Leads < 0 || assessment.Findings < 0)
            throw new SessionServiceException("Invalid assessment counts or summary (at most 100 drafts).");
        var fingerprint = DiscoveryState.Hash(new { assessment, drafts });
        using var gate = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        if (session.Assessments?.FirstOrDefault(x => x.Origin == origin) is { } prior)
        {
            if (prior.Fingerprint != fingerprint) throw new SessionServiceException("Execution already recorded with different input.");
            if (prior.DraftIds.Any(id => !session.DraftOperations.ContainsKey(id)))
                throw new SessionServiceException("A recorded draft was deleted. Inspect history before restoring.");
            return prior;
        }
        if (ReviewService.ComparisonId(session) != assessment.Comparison ||
            _store.ReadSnapshot(sessionId, assessment.Snapshot).Comparison != assessment.Comparison)
            throw new SessionServiceException("The reviewed comparison changed. Review the new comparison first.");
        if (expectedRevision != session.Revision)
            throw new SessionServiceException("Session changed. Reconcile the latest discussions before delivery.") { ReconcileRequired = true };
        var ids = new List<string>();
        foreach (var request in drafts)
        {
            DraftOperation op;
            if (request.DiscussionVersion != null)
                op = PersonalDecision(session, request);
            else if (request.ToThreadStatus != null)
            {
                if (request.ToThreadStatus != ThreadStatus.Active || request.ThreadId is not int toOpen ||
                    string.IsNullOrWhiteSpace(request.Note) || session.LocalReview != null ||
                    !session.Threads.Items.Any(t => t.Id == toOpen && !t.IsDeleted && t.Status is not (ThreadStatus.Active or ThreadStatus.Pending)) ||
                    !session.DraftOperations.Values.Any(d => d.PublishedThreadId == toOpen && d.Status == DraftStatus.Submitted &&
                        d.Origin?.ClientId == origin.ClientId && d.Origin.ReviewerId == origin.ReviewerId && d.IsAiAuthored) ||
                    session.DraftOperations.Values.Any(d => d.ThreadId == toOpen && d.OperationType == DraftOperationType.ThreadStatusChange &&
                        d.Status != DraftStatus.Submitted))
                    throw new SessionServiceException("Reopening requires a resolved discussion with published feedback by this reviewer and no pending status action.");
                op = MakeThreadStatusChange(session, request);
            }
            else
            {
                if (request.ThreadId is int thread && (!session.Threads.Items.Any(t => t.Id == thread && !t.IsDeleted &&
                    t.Status is ThreadStatus.Active or ThreadStatus.Pending) || string.IsNullOrWhiteSpace(request.Body)))
                    throw new SessionServiceException("Expected an active discussion and nonempty reply.");
                op = request.ThreadId == null ? MakeComment(session, request) : MakeReply(session, request);
            }
            op.Origin = origin;
            op.Author = DraftAuthor.Ai;
            op.AuthorName = origin.ReviewerId;
            var id = Guid.NewGuid().ToString("D");
            ids.Add(id);
            session.DraftOperations.Add(id, op);
            session.History.Add(new(op.CreatedAt, "drafted", op.FilePath, session.Iteration.SourceCommit, origin.ReviewerId, id, "ai"));
        }
        var receipt = new AssessmentReceipt(origin, assessment, ids.ToArray(), Timestamp(), fingerprint);
        (session.Assessments ??= []).Add(receipt);
        session.History.Add(new(receipt.At, "assessed", Commit: session.Iteration.SourceCommit, Actor: origin.ReviewerId, ActorType: "ai"));
        _store.Save(session); // A full save invalidates the compact draft-only session patch.
        return receipt;
    }

    public static string DiscussionVersion(ReviewSession session, CommentThread thread) => DiscoveryState.Hash(new
    {
        version = ReviewService.ComparisonId(session), me = session.LocalIdentity?.Id, thread.Id, thread.Status, thread.IsDeleted,
        messages = thread.Comments.Select(c => new { c.Id, c.ParentCommentId, author = c.Author.Id, c.Body, c.UpdatedAt, c.IsDeleted,
            likes = c.Likes.Select(l => l.Id).Order() })
    });

    private static DraftOperation PersonalDecision(ReviewSession session, CreateDraftOperationRequest request)
    {
        var thread = session.Threads.Items.FirstOrDefault(t => t.Id == request.ThreadId && !t.IsDeleted);
        if (thread == null || session.LocalReview != null || session.LocalIdentity?.Id is not { Length: > 0 } me ||
            !thread.Comments.Any(c => !c.IsDeleted && string.Equals(c.Author.Id, me, StringComparison.OrdinalIgnoreCase)) ||
            request.DiscussionVersion != DiscussionVersion(session,thread))
            throw new SessionServiceException("The discussion is no longer current or doesn't contain your feedback.");
        var last = thread.Comments.Last(c=>!c.IsDeleted);
        var active = thread.Status is ThreadStatus.Active or ThreadStatus.Pending;
        DraftOperation op;
        if (request.Reaction == CommentReaction.Like && request.CommentId == last.Id &&
            !string.Equals(last.Author.Id, me, StringComparison.OrdinalIgnoreCase) &&
            !last.Likes.Any(l=>string.Equals(l.Id,me,StringComparison.OrdinalIgnoreCase)))
            op = MakeReaction(session, request);
        else if (request.ToThreadStatus == ThreadStatus.Active && !active ||
                 request.ToThreadStatus is ThreadStatus.Fixed or ThreadStatus.Closed && active)
            op = MakeThreadStatusChange(session,request);
        else if (!string.IsNullOrWhiteSpace(request.Body) && request.ToThreadStatus == null && request.Reaction == null &&
            (request.ParentCommentId == null || request.ParentCommentId == last.Id))
            op = MakeReply(session,request);
        else throw new SessionServiceException("Invalid discussion recommendation.");
        if (session.DraftOperations.Values.Any(d=>d.ThreadId==thread.Id && d.Status!=DraftStatus.Submitted && d.OperationType==op.OperationType))
            throw new SessionServiceException("There is already a pending operation for this thread.");
        op.DiscussionVersion = request.DiscussionVersion;
        op.ReviewedCommit = session.Iteration.SourceCommit;
        return op;
    }

    public (string Id, DraftOperation Operation) CreateDraftReply(string sessionId, CreateDraftOperationRequest request, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        return SaveNewOperation(session, MakeReply(session, request), request);
    }

    private static DraftOperation MakeReply(ReviewSession session, CreateDraftOperationRequest request)
    {
        if (!request.ThreadId.HasValue)
            throw new SessionServiceException("Reply operation requires a thread ID.");

        var filePath = request.FilePath ?? "";
        var lineStart = request.LineStart;
        var lineEnd = request.LineEnd;
        var colStart = request.ColStart;
        var colEnd = request.ColEnd;

        var thread = session.Threads.Items.FirstOrDefault(t => t.Id == request.ThreadId.Value);
        if (thread != null)
        {
            if (string.IsNullOrEmpty(filePath))
                filePath = thread.FilePath ?? "";
            lineStart ??= thread.LineStart;
            lineEnd ??= thread.LineEnd;
            colStart ??= thread.ColStart;
            colEnd ??= thread.ColEnd;
        }

        var operation = CreateBaseOperation(DraftOperationType.Reply, request);
        operation.FilePath = filePath;
        operation.LineStart = lineStart;
        operation.LineEnd = lineEnd;
        operation.ColStart = colStart;
        operation.ColEnd = colEnd;
        operation.Body = request.Body ?? "";
        operation.ThreadId = request.ThreadId;
        operation.ParentCommentId = request.ParentCommentId;

        return operation;
    }

    public (string Id, DraftOperation Operation) CreateDraftThreadStatusChange(string sessionId, CreateDraftOperationRequest request, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        return SaveNewOperation(session, MakeThreadStatusChange(session, request), request);
    }

    private static DraftOperation MakeThreadStatusChange(ReviewSession session, CreateDraftOperationRequest request)
    {
        if (!request.ThreadId.HasValue)
            throw new SessionServiceException("Thread status operation requires a thread ID.");
        if (!request.ToThreadStatus.HasValue)
            throw new SessionServiceException("Thread status operation requires a target status.");

        var thread = session.Threads.Items.FirstOrDefault(t => t.Id == request.ThreadId.Value)
            ?? throw new SessionServiceException($"Thread not found: {request.ThreadId.Value}");

        var operation = CreateBaseOperation(DraftOperationType.ThreadStatusChange, request);
        operation.ThreadId = request.ThreadId;
        operation.FromThreadStatus = thread.Status;
        operation.ToThreadStatus = request.ToThreadStatus;
        operation.Note = request.Note;
        return operation;
    }

    public (string Id, DraftOperation Operation) CreateDraftCommentReaction(string sessionId, CreateDraftOperationRequest request, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        return SaveNewOperation(session, MakeReaction(session, request), request);
    }

    private static DraftOperation MakeReaction(ReviewSession session, CreateDraftOperationRequest request)
    {
        if (!request.ThreadId.HasValue)
            throw new SessionServiceException("Comment reaction operation requires a thread ID.");
        if (!request.CommentId.HasValue)
            throw new SessionServiceException("Comment reaction operation requires a comment ID.");
        if (!request.Reaction.HasValue)
            throw new SessionServiceException("Comment reaction operation requires a reaction.");

        var thread = session.Threads.Items.FirstOrDefault(t => t.Id == request.ThreadId.Value)
            ?? throw new SessionServiceException($"Thread not found: {request.ThreadId.Value}");
        if (!thread.Comments.Any(c => c.Id == request.CommentId.Value && !c.IsDeleted))
            throw new SessionServiceException($"Comment not found: {request.CommentId.Value} in thread {request.ThreadId.Value}");

        var operation = CreateBaseOperation(DraftOperationType.CommentReaction, request);
        operation.ThreadId = request.ThreadId;
        operation.CommentId = request.CommentId;
        operation.Reaction = request.Reaction;
        operation.Note = request.Note;
        return operation;
    }

    /// <summary>
    /// Compatibility wrapper for older call sites that create either comments or replies.
    /// </summary>
    public (string Id, DraftOperation Draft) CreateDraft(string sessionId, CreateDraftOperationRequest request)
    {
        return request.ThreadId.HasValue
            ? CreateDraftReply(sessionId, request)
            : CreateDraftComment(sessionId, request);
    }

    public DraftOperation EditDraft(string sessionId, string operationId, string newBody, DraftAuthor? callerAuthor = null, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        var operation = GetOperationOrThrow(session, operationId);

        if (operation.SubmissionInProgress) throw new SessionServiceException("Submission not yet reconciled.");
        if (!operation.IsComment)
            throw new SessionServiceException($"Cannot edit draft operation {operationId}: operation type is '{operation.OperationType}'");

        if (callerAuthor.HasValue && operation.Author != callerAuthor.Value)
            throw new SessionServiceException(
                $"Cannot edit draft {operationId}: author mismatch (draft author: '{operation.Author}', caller: '{callerAuthor.Value}')");

        var historyStart = session.History.Count;
        if (!operation.CanEdit)
        {
            if (callerAuthor == DraftAuthor.Ai && operation.Status == DraftStatus.Pending)
            {
                operation.Status = DraftStatus.Draft;
                session.History.Add(new(Timestamp(), "unapproved", operation.FilePath, session.Iteration.SourceCommit, "ai", operationId));
            }
            else
            {
                throw new SessionServiceException(
                    $"Cannot edit draft {operationId}: status is '{operation.Status}' (only 'Draft' comment/reply operations can be edited)");
            }
        }

        if (string.IsNullOrWhiteSpace(newBody)) throw new SessionServiceException("Comment body cannot be empty.");
        operation.OriginalBody ??= operation.Body;
        (operation.Edits ??= []).Add(new(Timestamp(), callerAuthor == DraftAuthor.Ai ? "ai" : "human", newBody, _store.Origin));
        operation.Body = newBody;
        operation.UpdatedAt = Timestamp();
        session.History.Add(new(operation.UpdatedAt, "edited", operation.FilePath, session.Iteration.SourceCommit, callerAuthor?.ToString() ?? "human", operationId));
        _store.SaveDrafts(session, [operationId], session.History.Count - historyStart);
        return operation;
    }

    public void DeleteDraft(string sessionId, string operationId, DraftAuthor? callerAuthor = null, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        var operation = GetOperationOrThrow(session, operationId);

        if (callerAuthor.HasValue && operation.Author != callerAuthor.Value)
            throw new SessionServiceException(
                $"Cannot delete draft {operationId}: author mismatch (draft author: '{operation.Author}', caller: '{callerAuthor.Value}')");

        if (!operation.CanDelete)
            throw new SessionServiceException(
                $"Cannot delete draft {operationId}: status is '{operation.Status}' (only 'Draft' operations can be deleted)");

        Archive(session, operationId, callerAuthor);
        _store.SaveDrafts(session, [operationId], 1, archive: true);
    }

    public DraftOperation ApproveDraft(string sessionId, string operationId, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        var operation = GetOperationOrThrow(session, operationId);

        if (operation.Status != DraftStatus.Draft)
            throw new SessionServiceException(
                $"Cannot approve draft {operationId}: status is '{operation.Status}' (expected 'Draft')");

        if (operation.Outdated) throw new SessionServiceException("Re-anchor this outdated draft before approval.");
        operation.Status = DraftStatus.Pending;
        operation.UpdatedAt = Timestamp();
        session.History.Add(new(operation.UpdatedAt, "approved", operation.FilePath, session.Iteration.SourceCommit, "human", operationId));
        _store.SaveDrafts(session, [operationId], 1);
        return operation;
    }

    public DraftOperation UnapproveDraft(string sessionId, string operationId, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        var operation = GetOperationOrThrow(session, operationId);

        if (operation.Status != DraftStatus.Pending)
            throw new SessionServiceException(
                $"Cannot unapprove draft {operationId}: status is '{operation.Status}' (expected 'Pending')");

        if (operation.SubmissionInProgress) throw new SessionServiceException("Reconcile the previous submission first.");
        operation.Status = DraftStatus.Draft;
        operation.UpdatedAt = Timestamp();
        session.History.Add(new(operation.UpdatedAt, "unapproved", operation.FilePath, session.Iteration.SourceCommit, "human", operationId));
        _store.SaveDrafts(session, [operationId], 1);
        return operation;
    }

    public int ApproveAllDrafts(string sessionId, long? expectedRevision = null, string? file = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        if (expectedRevision != null && expectedRevision != session.Revision)
            throw new SessionServiceException("Drafts changed. Review the updated list before approving.");
        var now = Timestamp();
        var changed = new List<string>();

        foreach (var (id, operation) in session.DraftOperations)
        {
            if (file != null && (!operation.IsComment || NormalizePath(operation.FilePath) != NormalizePath(file))) continue;
            if (operation.Status == DraftStatus.Draft && !operation.Outdated)
            {
                operation.Status = DraftStatus.Pending;
                operation.UpdatedAt = now;
                session.History.Add(new(now, "approved", operation.FilePath, session.Iteration.SourceCommit, "human", id));
                changed.Add(id);
            }
        }

        if (changed.Count > 0)
            _store.SaveDrafts(session, changed, changed.Count);

        return changed.Count;
    }

    public int DeleteAllDrafts(string sessionId, DraftAuthor? authorFilter = null, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        if (expectedRevision.HasValue && expectedRevision != session.Revision)
            throw new SessionServiceException("Drafts changed. Refresh before deleting.");
        var toDelete = session.DraftOperations
            .Where(kvp => kvp.Value.Status == DraftStatus.Draft)
            .Where(kvp => !authorFilter.HasValue || kvp.Value.Author == authorFilter.Value)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var id in toDelete)
        {
            Archive(session, id);
        }

        if (toDelete.Count > 0)
            _store.SaveDrafts(session, toDelete, toDelete.Count, archive: true);

        return toDelete.Count;
    }

    /// <summary>Discard exactly these drafts together. If one of them can't be discarded, none are.</summary>
    public int DeleteDrafts(string sessionId, IReadOnlyCollection<string> ids, long? expectedRevision = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        var chosen = ids.Distinct().ToArray();
        if (chosen.Length is 0 or > 100) throw new SessionServiceException("Choose between 1 and 100 drafts.");
        if (chosen.FirstOrDefault(id => !GetOperationOrThrow(session, id).CanDelete) is { } kept)
            throw new SessionServiceException($"Draft {kept} is approved or submitted. Nothing was discarded.");
        foreach (var id in chosen) Archive(session, id);
        _store.SaveDrafts(session, chosen, chosen.Length, archive: true);
        return chosen.Length;
    }

    private static void Archive(ReviewSession session, string id, DraftAuthor? actor = null)
    {
        session.DeletedDrafts[id] = session.DraftOperations[id];
        session.DraftOperations.Remove(id);
        session.History.Add(new(Timestamp(), "deleted", session.DeletedDrafts[id].FilePath, session.Iteration.SourceCommit,
            actor == DraftAuthor.Ai ? "ai" : "human", id));
        while (session.DeletedDrafts.Count > 100) session.DeletedDrafts.Remove(session.DeletedDrafts.Keys.First());
    }

    public DraftOperation RestoreDraft(string sessionId, string? id)
    {
        using var lck = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        id ??= session.DeletedDrafts.Keys.LastOrDefault();
        var operation = Unarchive(session, id);
        _store.SaveDrafts(session, [id!], 1, archive: true);
        return operation;
    }

    /// <summary>Bring back drafts that were discarded together.</summary>
    public int RestoreDrafts(string sessionId, IReadOnlyCollection<string> ids)
    {
        using var lck = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        var chosen = ids.Distinct().ToArray();
        if (chosen.Length == 0) throw new SessionServiceException("Choose the drafts to restore.");
        foreach (var id in chosen) Unarchive(session, id);
        _store.SaveDrafts(session, chosen, chosen.Length, archive: true);
        return chosen.Length;
    }

    private static DraftOperation Unarchive(ReviewSession session, string? id)
    {
        if (id == null || !session.DeletedDrafts.Remove(id, out var operation)) throw new SessionServiceException("Deleted draft not found.");
        if (operation.ReviewedCommit != null && operation.ReviewedCommit != session.Iteration.SourceCommit) operation.Outdated = true;
        session.DraftOperations.Add(id, operation);
        session.History.Add(new(Timestamp(), "restored", operation.FilePath, session.Iteration.SourceCommit, "human", id));
        return operation;
    }

    public DraftOperation Reanchor(string sessionId, string id, string file, int? start, int? end, string side,
        long? expectedRevision = null, int? column = null, int? endColumn = null, string? expectedCommit = null)
    {
        using var lck = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        var op = Place(session, id, file, start, end, side, column, endColumn, expectedCommit);
        _store.SaveDrafts(session, [id], 1);
        return op;
    }

    /// <summary>Move several drafts to the lines their passages have now. If one of them can't move, none do.</summary>
    public int ReanchorDrafts(string sessionId, IReadOnlyCollection<DraftMove> moves, string expectedCommit, long? expectedRevision = null)
    {
        using var lck = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId, expectedRevision);
        var chosen = moves.DistinctBy(m => m.Id).ToArray();
        if (chosen.Length is 0 or > 100) throw new SessionServiceException("Choose between 1 and 100 drafts.");
        foreach (var m in chosen) Place(session, m.Id, m.File, m.Start, m.End, "right", null, null, expectedCommit);
        _store.SaveDrafts(session, chosen.Select(m => m.Id), chosen.Length);
        return chosen.Length;
    }

    private static DraftOperation Place(ReviewSession session, string id, string file, int? start, int? end, string side,
        int? column, int? endColumn, string? expectedCommit)
    {
        var op = GetOperationOrThrow(session, id);
        if (op.OperationType != DraftOperationType.Comment || op.Status == DraftStatus.Submitted || op.SubmissionInProgress)
            throw new SessionServiceException("Only unpublished comments can be re-anchored.");
        var updated = MakeComment(session, new() { Body = op.Body, FilePath = file, LineStart = start, LineEnd = end, Side = side,
            ColStart = column, ColEnd = endColumn, ExpectedCommit = expectedCommit });
        (op.PreviousAnchors ??= []).Add(op.Anchor ?? AnchorFor(session, op));
        op.Anchor = updated.Anchor;
        op.FilePath = updated.FilePath;
        op.LineStart = start;
        op.LineEnd = end;
        op.ColStart = column;
        op.ColEnd = endColumn;
        op.Side = side;
        op.Outdated = false;
        op.BaseIteration = null;
        op.ReviewedCommit = updated.ReviewedCommit;
        op.Status = DraftStatus.Draft;
        op.UpdatedAt = Timestamp();
        session.History.Add(new(op.UpdatedAt, "reanchored", op.FilePath, op.ReviewedCommit, "human", id));
        return op;
    }

    public DraftOperation ApproveDraftAction(string sessionId, string actionId) => ApproveDraft(sessionId, actionId);

    public DraftOperation UnapproveDraftAction(string sessionId, string actionId) => UnapproveDraft(sessionId, actionId);

    public void DeleteDraftAction(string sessionId, string actionId, DraftAuthor? callerAuthor = null) => DeleteDraft(sessionId, actionId, callerAuthor);

    public Dictionary<string, DraftOperation> GetDraftActions(string sessionId)
    {
        var session = _store.Load(sessionId);
        return session?.DraftOperations
            .Where(kvp => !kvp.Value.IsComment)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value)
            ?? new Dictionary<string, DraftOperation>();
    }

    public (string Id, DraftOperation Draft)? GetDraft(string sessionId, string operationId)
    {
        var session = _store.Load(sessionId);
        if (session == null)
            return null;

        return session.DraftOperations.TryGetValue(operationId, out var operation)
            ? (operationId, operation)
            : null;
    }

    public Dictionary<string, DraftOperation> GetDrafts(string sessionId, string? filePath = null)
    {
        var session = _store.Load(sessionId);
        if (session == null)
            return new Dictionary<string, DraftOperation>();

        var operations = session.DraftOperations.Where(kvp => kvp.Value.IsComment);
        if (filePath != null)
        {
            var normalized = NormalizePath(filePath);
            operations = operations.Where(kvp => NormalizePath(kvp.Value.FilePath) == normalized);
        }

        return operations.ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    public Dictionary<string, DraftOperation> GetDraftOperations(string sessionId, string? filePath = null)
    {
        var session = _store.Load(sessionId);
        return session == null ? [] : OperationsFor(session, filePath);
    }

    public static Dictionary<string, DraftOperation> OperationsFor(ReviewSession session, string? filePath = null)
    {
        if (filePath == null)
            return session.DraftOperations;

        var normalized = NormalizePath(filePath);
        return session.DraftOperations
            .Where(kvp => kvp.Value.IsComment && NormalizePath(kvp.Value.FilePath) == normalized)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    public Dictionary<string, DraftOperation> GetDraftsByStatus(string sessionId, DraftStatus status)
    {
        var session = _store.Load(sessionId);
        if (session == null)
            return new Dictionary<string, DraftOperation>();

        return session.DraftOperations
            .Where(kvp => kvp.Value.Status == status)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    public DraftCounts GetDraftCounts(string sessionId)
    {
        var session = _store.Load(sessionId);
        if (session == null)
            return new DraftCounts();

        var counts = new DraftCounts();
        foreach (var operation in session.DraftOperations.Values)
        {
            counts.Total++;
            switch (operation.Status)
            {
                case DraftStatus.Draft:
                    counts.Draft++;
                    break;
                case DraftStatus.Pending:
                    counts.Pending++;
                    break;
                case DraftStatus.Submitted:
                    counts.Submitted++;
                    break;
            }

            switch (operation.OperationType)
            {
                case DraftOperationType.Comment:
                    counts.Comments++;
                    break;
                case DraftOperationType.Reply:
                    counts.Replies++;
                    break;
                case DraftOperationType.ThreadStatusChange:
                    counts.ThreadStatusChanges++;
                    break;
                case DraftOperationType.CommentReaction:
                    counts.CommentReactions++;
                    break;
            }
        }
        return counts;
    }

    internal void MarkSubmitted(string sessionId, string operationId, int? publishedThreadId = null, int? publishedCommentId = null)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        var operation = GetOperationOrThrow(session, operationId);

        operation.Status = DraftStatus.Submitted;
        operation.UpdatedAt = Timestamp();
        if (publishedThreadId.HasValue)
            operation.PublishedThreadId = publishedThreadId;
        if (publishedCommentId.HasValue)
            operation.PublishedCommentId = publishedCommentId;
        session.History.Add(new(operation.UpdatedAt, "submitted", operation.FilePath, session.Iteration.SourceCommit, Id: operationId));
        _store.Save(session);
    }

    /// <summary>
    /// Advance the per-thread acknowledgement watermark, marking all comments
    /// in the given thread with <c>id &lt;= throughCommentId</c> as
    /// acknowledged. Subsequent calls to reply-classification will suppress
    /// these from <see cref="ThreadsInfo.LastDeltas"/>.
    ///
    /// Also re-runs classification against the existing snapshot so callers see
    /// the immediate effect (without waiting for the next sync).
    /// </summary>
    /// <param name="ackedBy">"ai" or "human" — recorded for audit.</param>
    /// <returns>Number of acks recorded (0 if all already acked at or above this watermark).</returns>
    public int AcknowledgeReplies(string sessionId, IReadOnlyList<(int ThreadId, int ThroughCommentId)> acks, string ackedBy = "human")
    {
        if (acks.Count == 0) return 0;

        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        var now = Timestamp();
        var changed = 0;

        session.Threads.ThreadAcks ??= new();

        foreach (var (threadId, through) in acks)
        {
            var key = threadId.ToString();
            var existing = session.Threads.ThreadAcks.GetValueOrDefault(key);
            // Watermark is monotonic: don't allow it to go backwards.
            if (existing != null && existing.ThroughCommentId >= through)
                continue;

            session.Threads.ThreadAcks[key] = new ThreadAckEntry
            {
                ThroughCommentId = through,
                At = now,
                AckedBy = string.IsNullOrEmpty(ackedBy) ? "human" : ackedBy,
            };
            session.History.Add(new(now, "acknowledged", Commit: session.Iteration.SourceCommit, Actor: ackedBy, Id: $"{threadId}:{through}"));
            changed++;
        }

        if (changed > 0)
        {
            var info = session.Threads;
            var snapshot = ReplyClassifier.BuildSnapshot(info.Items);
            info.LastDeltas = ReplyClassifier.MergeUnread(info.LastDeltas, null, snapshot, info.ThreadAcks)
                ?? new ReplyDeltas { ComputedAt = now };
            info.Unread = ReplyClassifier.MergeUnread(info.Unread ?? info.LastDeltas, null, snapshot, info.ThreadAcks);

            _store.Save(session);
        }

        return changed;
    }

    /// <summary>
    /// Replace the persisted local identity. Used by `pr identity --refresh` to
    /// rotate the cached value (e.g. after the PAT was reissued for a different
    /// user).
    /// </summary>
    public void SetLocalIdentity(string sessionId, LocalIdentity identity)
    {
        using var _ = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);
        session.LocalIdentity = identity;
        _store.Save(session);
    }

    public ReviewSession? LoadSession(string sessionId) => _store.Load(sessionId);

    public string GetSessionPath(string sessionId) => _store.GetSessionPath(sessionId);

    private sealed record OperationToken(string Key, string Fingerprint);

    private OperationToken? Token(string? key, DraftAuthor? author, object payload)
    {
        if (key == null) return null;
        if (string.IsNullOrWhiteSpace(key) || key.Length > 256 || key.Any(char.IsControl))
            throw new SessionServiceException("Use a nonempty client operation ID up to 256 characters.");
        return new(DiscoveryState.Hash(new { _store.Origin.ClientId, _store.Origin.ReviewerId, author, key }), DiscoveryState.Hash(payload));
    }

    private static string[]? Replay(ReviewSession session, OperationToken? token)
    {
        if (token == null || session.ClientOperations?.GetValueOrDefault(token.Key) is not { } prior) return null;
        if (prior.Fingerprint != token.Fingerprint) throw new SessionServiceException("Client operation ID already used for different input.");
        if (prior.Ids.Any(id => !session.DraftOperations.ContainsKey(id)))
            throw new SessionServiceException("This operation already completed and a draft was deleted. Inspect history before restoring.");
        return prior.Ids;
    }

    private static void Record(ReviewSession session, OperationToken? token, string[] ids)
    {
        if (token != null) (session.ClientOperations ??= [])[token.Key] = new(token.Fingerprint, ids);
    }

    private (string Id, DraftOperation Operation) SaveNewOperation(ReviewSession session, DraftOperation operation, CreateDraftOperationRequest request)
    {
        var token = Token(request.ClientOperationId, operation.Author, new { request, operation.OperationType });
        if (Replay(session, token) is { } saved) return (saved.Single(), session.DraftOperations[saved.Single()]);
        var id = Guid.NewGuid().ToString("D");
        Record(session, token, [id]);
        operation.Origin = _store.Origin;
        session.DraftOperations[id] = operation;
        session.History.Add(new(operation.CreatedAt, "drafted", operation.FilePath, session.Iteration.SourceCommit, operation.AuthorName ?? operation.Author.ToString(), id,
            operation.Author == DraftAuthor.Ai ? "ai" : "human"));
        _store.SaveDrafts(session, [id], 1);
        return (id, operation);
    }

    private static DraftOperation CreateBaseOperation(DraftOperationType type, CreateDraftOperationRequest request)
    {
        var now = Timestamp();
        return new DraftOperation
        {
            OperationType = type,
            Status = DraftStatus.Draft,
            Author = request.Author ?? DraftAuthor.User,
            AuthorName = request.AuthorName,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    private static DraftOperation GetOperationOrThrow(ReviewSession session, string operationId)
    {
        return session.DraftOperations.TryGetValue(operationId, out var operation)
            ? operation
            : throw new SessionServiceException($"Draft operation not found: {operationId}");
    }

    private ReviewSession LoadOrThrow(string sessionId, long? expectedRevision = null)
    {
        var session = _store.Load(sessionId)
            ?? throw new SessionServiceException($"Session not found: {sessionId}");
        if (expectedRevision.HasValue && expectedRevision != session.Revision)
            throw new SessionServiceException("Session changed. Refresh before acting on a draft.");
        return session;
    }

    private static string Timestamp() => DateTime.UtcNow.ToString("o");

    private static string NormalizePath(string path) => path.Replace('\\', '/');
}

public class CreateDraftOperationRequest
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DiscussionVersion { get; set; }
    public string? ClientOperationId { get; set; }
    public string? ExpectedCommit { get; set; }
    public int? BaseIteration { get; set; }
    public string Side { get; set; } = "right";
    public Finding? Finding { get; set; }
    public string? FilePath { get; set; }
    public int? LineStart { get; set; }
    public int? LineEnd { get; set; }
    public int? ColStart { get; set; }
    public int? ColEnd { get; set; }
    public string? Body { get; set; }
    public DraftAuthor? Author { get; set; }
    public string? AuthorName { get; set; }
    public int? ThreadId { get; set; }
    public int? ParentCommentId { get; set; }
    public int? CommentId { get; set; }
    public ThreadStatus? ToThreadStatus { get; set; }
    public CommentReaction? Reaction { get; set; }
    public string? Note { get; set; }
}

public sealed class DraftCounts
{
    public int Draft { get; set; }
    public int Pending { get; set; }
    public int Submitted { get; set; }
    public int Total { get; set; }
    public int Comments { get; set; }
    public int Replies { get; set; }
    public int ThreadStatusChanges { get; set; }
    public int CommentReactions { get; set; }
}

public static class DraftMetadataCompatibilityExtensions
{
    public static int ActionsTotal(this DraftMetadata metadata) => metadata.ThreadStatusChanges + metadata.CommentReactions;

    public static int ActionsPending(this DraftMetadata metadata) => 0;
}

public sealed class SessionServiceException : Exception
{
    public bool ReconcileRequired { get; init; }
    public SessionServiceException(string message) : base(message) { }
    public SessionServiceException(string message, Exception inner) : base(message, inner) { }
}
