using PowerReview.Core.Models;
using PowerReview.Harness.Sources;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private static int? Number(JsonElement args, string key) => args.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;
    private static bool Flag(JsonElement args, string key) => args.TryGetProperty(key, out var b) && b.ValueKind == JsonValueKind.True;
    private static T Value<T>(JsonElement args, string key) => ReviewJson.Read<T>(args.GetProperty(key).GetRawText());
    private static long Revision(JsonElement p) => p.GetProperty("revision").GetInt64();

    public async Task<object> DispatchAsync(string method, JsonElement p, CancellationToken ct = default)
    {
        string Url() => p.Required("url");
        string Id() => p.Required("id");
        string Topic() => p.Required("topic");
        switch (method)
        {
            case "init": return await InitAsync();
            case "settings": _files.Set(Value<Preferences>(p, "settings")); _queue.Pump(); return await InitAsync();
            case "connect":
                await using (var sources = _files.Reviewer.Sources()) return await sources.ProbeAsync(Id(), Flag(p, "interactive"), ct);
            case "inbox": return await InboxAsync(Flag(p, "refresh"), ct);
            case "resolve": return await ResolveAsync(p.Required("reference"), p.Optional("organization"), ct);
            case "document": return await RegisterDocumentAsync(p.Required("path"), ct);
            case "local":
                var mode = p.Required("mode");
                return (await Reviews.OpenLocalAsync(p.Required("path"), new(mode, p.Optional("base"), p.Optional("head"), Flag(p, "untracked")), ct)).Session.PullRequest.Url;
            case "open":
                if (IsDocument(Url())) await RegisterDocumentAsync(DocumentFor(Url()).Path, ct);
                return View(await EnsureAsync(Url(), Flag(p, "refresh"), ct), true);
            case "session": return View(Url(), false);
            case "refresh":
                if (IsDocument(Url())) await RegisterDocumentAsync(DocumentFor(Url()).Path, ct);
                else await Reviews.RefreshAsync(Url(), ct);
                return View(Url(), true);
            case "save":
                return _files.Change<Dictionary<string, Visit>>("visits", [], visits =>
                    visits[Url()] = (visits.GetValueOrDefault(Url()) ?? new Visit(null, null, "")) with { Saved = Flag(p, "value") })[Url()];
            case "discard": return await DiscardAsync(Url(), ct);
            case "files": return await Reviews.ComparisonFilesAsync(Url(), Number(p, "from"), Number(p, "to"), ct);
            case "iterations": return await Reviews.IterationsAsync(Url(), ct);
            case "diff": return await DiffAsync(Url(), p.Required("file"), Number(p, "from"), Number(p, "to"), ct);
            case "track": return await Reviews.TrackDraftAsync(Url(), Id(), ct);
            case "markdown": return Markup.Render(p.GetProperty("text").GetString() ?? "");
            case "checks": return await Reviews.GetChecksAsync(Url(), true, ct);
            case "replies": return Reviews.GetNewReplies(Url(), p.Optional("scope") ?? "all");
            case "ack": return _drafts.AcknowledgeReplies(Session(Url()).Id, [(p.GetProperty("thread").GetInt32(), p.GetProperty("through").GetInt32())]);
            case "reviewed": return Flag(p, "value") ? Reviews.MarkFileReviewed(Url(), p.Required("file")) : Reviews.UnmarkFileReviewed(Url(), p.Required("file"));
            case "draft": return MutateDraft(Url(), p);
            case "preview": return Reviews.PreviewSubmit(Url());
            case "submit":
                var ids = Value<string[]>(p, "ids").ToHashSet();
                if (ids.Count == 0 || IsDocument(Url())) throw new ArgumentException("Select approved operations.");
                return await Reviews.SubmitAsync(Url(), ct, ids, Revision(p));
            case "vote":
                if (Session(Url()).Revision != Revision(p)) throw new InvalidOperationException("Review changed. Refresh first.");
                await Reviews.VoteAsync(Url(), Value<VoteValue>(p, "vote"), ct);
                return View(Url(), false);
            case "queue": return _queue.Items;
            case "enqueue":
                var job = Value<Assignment>(p, "assignment");
                var url = await ResolveAsync(job.Address, p.Optional("organization"), ct);
                return _queue.Enqueue(job with { Address = url, Mode = IsDocument(url) ? "report" : job.Mode });
            case "cancel": _queue.Cancel(Id()); return _queue.Items;
            case "retry": return _queue.Enqueue(_queue.Items.Single(i => i.Id == Id()).Assignment);
            case "runs": return Runs(Url());
            case "report": return _api.Workbench(RunFor(Url(), Id()).Header.Id);
            case "evidence": return EvidenceFor(Url(), Id(), p.Optional("finding"), p.Optional("evidence"));
            case "rate": return RunFor(Url(), Id()).Rate(p.Required("finding"), Value<RatingKind>(p, "rating"), note: p.Optional("note"));
            case "conversation": return _files.Conversation(Url(), Topic());
            case "chat": return await ChatAsync(Url(), p, ct);
            case "stop":
                if (_turns.TryGetValue(ReviewJson.Hash(new { url = Url(), topic = Topic() }), out var cts)) await cts.CancelAsync();
                return true;
            default: throw new ArgumentException("Unknown Studio operation: " + method);
        }
    }

    private object MutateDraft(string url, JsonElement p)
    {
        lock (_documents)
        {
            var s = Session(url);
            long rev = Revision(p);
            if (s.Revision != rev) throw new InvalidOperationException("Another client changed the review. Refresh and try again.");
            var action = p.Required("action");
            var id = p.Optional("id");
            var request = new CreateDraftOperationRequest
            {
                Body = p.Optional("body"), FilePath = p.Optional("file"), ThreadId = Number(p, "thread"),
                LineStart = Number(p, "start"), LineEnd = Number(p, "end"), ColStart = Number(p, "col_start"), ColEnd = Number(p, "col_end"),
                Side = p.Optional("side") ?? "right", ExpectedCommit = p.Optional("commit"), BaseIteration = Number(p, "from"),
                Author = DraftAuthor.User, AuthorName = s.LocalIdentity?.DisplayName ?? Environment.UserName
            };
            if (action is "create" or "edit" or "reply" && string.IsNullOrWhiteSpace(request.Body)) throw new ArgumentException("Add some text first.");
            if (IsDocument(url))
            {
                if (action == "create")
                {
                    if (request.ExpectedCommit != s.Iteration.SourceCommit) throw new ArgumentException("This file has changed.");
                    id = Guid.NewGuid().ToString("N");
                    s.DraftOperations[id] = new() { Author = DraftAuthor.User, CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                        Body = request.Body, FilePath = request.FilePath!, LineStart = request.LineStart, LineEnd = request.LineEnd,
                        ColStart = request.ColStart, ColEnd = request.ColEnd, ReviewedCommit = request.ExpectedCommit };
                }
                else if (action == "delete") s.DraftOperations.Remove(id!);
                else if (action == "edit")
                {
                    var op = s.DraftOperations[id!];
                    op.OriginalBody ??= op.Body;
                    op.Body = request.Body;
                    (op.Edits ??= []).Add(new(DateTimeOffset.UtcNow.ToString("O"), "human", op.Body!, Platform.Origin));
                }
                else throw new InvalidOperationException("Local notes cannot be published.");
                s.Revision++;
                _files.Write(NoteKey(url), s);
            }
            else switch (action)
            {
                case "create": id = _drafts.CreateDraftComment(s.Id, request).Id; break;
                case "reply": id = _drafts.CreateDraftReply(s.Id, request).Id; break;
                case "edit": _drafts.EditDraft(s.Id, id!, request.Body!, expectedRevision: rev); break;
                case "delete": _drafts.DeleteDraft(s.Id, id!, expectedRevision: rev); break;
                case "restore": _drafts.RestoreDraft(s.Id, id); break;
                case "approve": _drafts.ApproveDraft(s.Id, id!, rev); break;
                case "unapprove": _drafts.UnapproveDraft(s.Id, id!, rev); break;
                case "approve_all": _drafts.ApproveAllDrafts(s.Id, rev); break;
                case "reaction": request.Reaction = Value<CommentReaction>(p, "reaction"); request.CommentId = Number(p, "comment");
                    id = _drafts.CreateDraftCommentReaction(s.Id, request).Id; break;
                case "state": request.ToThreadStatus = Value<ThreadStatus>(p, "status");
                    id = _drafts.CreateDraftThreadStatusChange(s.Id, request).Id; break;
                default: throw new ArgumentException("Unknown draft action.");
            }
            return new { id, view = View(url, false) };
        }
    }
}
