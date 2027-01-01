using PowerReview.Core.Models;
using PowerReview.Harness.Sources;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private static int? Number(JsonElement args, string key) => args.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;
    private static bool Flag(JsonElement args, string key) => args.TryGetProperty(key, out var b) && b.ValueKind == JsonValueKind.True;
    private static T Value<T>(JsonElement args, string key) => ReviewJson.Read<T>(args.GetProperty(key).GetRawText());
    private static long Revision(JsonElement p) => p.GetProperty("revision").GetInt64();

    private void RequirePublicationTarget(string url)
    {
        var s = Session(url);
        if (s.Provider.Type != ProviderType.AzDo || s.LocalReview != null || s.PullRequest.Status != PullRequestStatus.Active)
            throw new InvalidOperationException("Only an active Azure pull request accepts feedback.");
    }

    public async Task<object> DispatchAsync(string method, JsonElement p, CancellationToken ct = default)
    {
        string Url() => p.Required("url");
        string Id() => p.Required("id");
        string Topic() => p.Required("topic");
        switch (method)
        {
            case "init":
                // The desktop keeps each workspace alive. Another workspace may
                // have changed shared subscriptions while this one was away.
                await _refresh.WaitAsync(ct);
                try { Platform.Discovery = ConfigLoader.Load().Discovery; }
                finally { _refresh.Release(); }
                return await InitAsync();
            case "profile_preview":
                return Preview(Url(),p.Optional("profile"),p.Optional("previous")).Name;
            case "review_setup":
                return DescribeProfile(Preview(IsDesk(Url()) ? null : Url(),p.Optional("profile"),p.Optional("previous")),IsDocument(Url()) || IsDesk(Url()));
            case "settings":
                var edits = p.TryGetProperty("subscription_changes", out var changes) && changes.ValueKind != JsonValueKind.Null
                    ? Value<SubscriptionChange[]>(p, "subscription_changes") : [];
                // A refresh must finish with the same set of rules it started with.
                if (edits.Length > 0) await _refresh.WaitAsync(ct);
                try
                {
                    _files.Set(Value<Preferences>(p, "settings"), p.TryGetProperty("defaults", out var defaults) && defaults.ValueKind != JsonValueKind.Null
                        ? Value<Defaults>(p, "defaults") : null, edits);
                    foreach (var edit in edits)
                    {
                        var key = InboxRepositories.Normalize(edit.Key);
                        if (edit.Subscribe) _newSubscriptions.Add(key);
                        else _newSubscriptions.Remove(key);
                    }
                }
                finally { if (edits.Length > 0) _refresh.Release(); }
                _queue.Pump();
                PumpQuestions();
                return await InitAsync();
            case "connect": return await ProbeAsync(Id(), Flag(p,"interactive"), ct);
            case "connection_checks": return await ConnectionsAsync(Preview(p.Optional("url"),p.Optional("profile")).Profile, ct);
            case "models": return await ModelsAsync(Preview(p.Optional("url"),p.Optional("profile")).Profile, Flag(p,"reload"), ct);
            case "traffic": return PowerReview.Core.Providers.AzureDevOps.AzureTraffic.Snapshot();
            case "inbox": return await InboxAsync(Flag(p, "refresh"), Flag(p,"automatic"), ct);
            case "inbox_iterations": return await InboxIterationsAsync(ct);
            case "dismiss": return SetDismissed(Value<string[]>(p, "urls"), true);
            case "restore_inbox": return SetDismissed(Value<string[]>(p, "urls"), false);
            case "resolve": return await ResolveAsync(p.Required("reference"), p.Optional("organization"), ct);
            case "people":
                var target = Session(Url()).Provider;
                if (target.Type != ProviderType.AzDo) throw new ArgumentException("Open an Azure PR to search for people.");
                var connections = new AzureConnections(Platform, new PowerReview.Core.Auth.AuthResolver(Platform.Auth));
                var auth = await connections.AuthenticateAsync(target.Organization, ct);
                return await connections.Connect(target.Organization, target.Project, target.Repository, auth).SearchPeopleAsync(p.Required("query"), ct);
            case "document": return await RegisterDocumentAsync(p.Required("path"), ct);
            case "local":
                var mode = p.Required("mode");
                return (await Reviews.OpenLocalAsync(p.Required("path"), new(mode, p.Optional("base"), p.Optional("head"), Flag(p, "untracked")), ct)).Session.PullRequest.Url;
            case "open": return await OpenViewAsync(Url(), Flag(p, "refresh"), ct);
            case "arrange":
                // The closing window also says how much of the change history was on screen.
                if (Number(p, "through") is { } through) MarkChangesSeen(Url(), through);
                return _files.Arrange(Url(),p.GetProperty("panes"),p.GetProperty("review"));
            case "session":
                if (!IsDocument(Url()) && p.TryGetProperty("revision", out _) && Reviews.SessionSince(Url(), Revision(p))?.Unchanged == true)
                    return new { unchanged = true };
                return View(Url(), false, layout: Flag(p, "layout"));
            case "refresh": return await OpenViewAsync(Url(), true, ct);
            case "activity": return await ActivityAsync(Url(),ct);
            case "save":
                var address = Flag(p, "value") ? await EnsureAsync(Url(), false, ct) : Url();
                return _files.Change<Dictionary<string, Visit>>("visits", [], visits =>
                    visits[address] = (visits.GetValueOrDefault(address) ?? new Visit(null, null, "")) with { Saved = Flag(p, "value") })[address];
            case "discard": return await DiscardAsync(Url(), p.TryGetProperty("revision", out _) ? Revision(p) : null, ct);
            case "files": return await Reviews.ComparisonFilesAsync(Url(), Number(p, "from"), Number(p, "to"), ct);
            case "positions": return await Reviews.ComparisonThreadsAsync(Url(), Number(p, "from"), Number(p, "to"), ct);
            case "iterations": return await Reviews.IterationsAsync(Url(), ct);
            case "diff": return await DiffAsync(Url(), p.Required("file"), Number(p, "from"), Number(p, "to"), ct);
            case "track": return await Reviews.TrackDraftAsync(Url(), Id(), ct);
            case "places": return await PlacesAsync(Url(), Value<string[]>(p, "ids"), ct);
            case "markdown": return Markup.Render(p.GetProperty("text").GetString() ?? "", Flag(p,"discussion"));
            case "image": return await ImageAsync(Url(), p.Required("file"), p.Required("version"), p.Required("source"), ct);
            case "checks": return await Reviews.GetChecksAsync(Url(), !p.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.False, ct);
            case "faces": return await FacesAsync(p.Required("organization"), Value<string[]>(p, "ids"), ct);
            case "changes_seen": return MarkChangesSeen(Url(), p.GetProperty("through").GetInt32());
            case "pr_state": return await ChangeStateAsync(Url(), p.Required("action"), ct);
            case "inbox_view": return _files.InboxView = Value<InboxView>(p, "view");
            case "workspaces": return DescribeWorkspaces();
            case "tabs":
                _files.Write("tabs", Value<OpenTab[]>(p, "tabs").Take(40).ToArray());
                return true;
            case "replies": return Reviews.GetNewReplies(Url(), p.Optional("scope") ?? "all");
            case "ack": return _drafts.AcknowledgeReplies(Session(Url()).Id, [(p.GetProperty("thread").GetInt32(), p.GetProperty("through").GetInt32())]);
            case "reviewed": return Flag(p, "value")
                ? Reviews.MarkFileReviewed(Url(), p.Required("file"), p.Optional("comparison"))
                : Reviews.UnmarkFileReviewed(Url(), p.Required("file"), p.Optional("comparison"));
            case "draft": return MutateDraft(Url(), p);
            case "spelling": return Settings.Writing!.Spelling ? Spelling.Check(p.GetProperty("text").GetString() ?? "", Settings.Writing.Languages, _files.Words) : [];
            case "reword": return await RewordAsync(Url(), Id(), p, ct);
            case "continue": return await ContinueAsync(Url(), Id(), p, ct);
            case "compose": return await ComposeAsync(Url(), Id(), p, ct);
            case "reword_stop":
                try { if (_rewording.TryGetValue(Id(), out var rewording)) rewording.Cancel(); }
                catch (ObjectDisposedException) { /* It has just arrived. */ }
                return true;
            case "words": return _files.Teach(p.TryGetProperty("add", out _) ? Value<string[]>(p, "add") : [], p.TryGetProperty("remove", out _) ? Value<string[]>(p, "remove") : []);
            case "preview": RequirePublicationTarget(Url()); return Reviews.PreviewSubmit(Url());
            case "submit":
                RequirePublicationTarget(Url());
                var ids = Value<string[]>(p, "ids").ToHashSet();
                if (ids.Count == 0 || IsDocument(Url())) throw new ArgumentException("Select approved operations.");
                Observe(Session(Url()));
                var submitted = await Reviews.SubmitAsync(Url(), ct, ids, Revision(p), Upload);
                RecordOwn(Url());
                return submitted;
            case "vote":
                RequirePublicationTarget(Url());
                if (Session(Url()).Revision != Revision(p)) throw new InvalidOperationException("Review changed. Refresh first.");
                Observe(Session(Url()));
                await Reviews.VoteAsync(Url(), Value<VoteValue>(p, "vote"), ct);
                RecordOwn(Url());
                return View(Url(), false);
            case "queue": return QueueViews();
            case "review_seen": return MarkSeen(Id());
            case "enqueue":
                var job = Value<Assignment>(p, "assignment");
                var url = await ResolveAsync(job.Address, p.Optional("organization"), ct);
                var basis = Preview(url,job.Profile,job.SinceRun).Profile;
                var proposed = ReviewPolicy.Compose(basis,Platform,_files.Reviewer.Services,job.Depth,job.AllowCsharp!=false,IsDocument(url),Settings.LocalExperiments!=false);
                if (_files.Reviewer.Bindings is not {Length:>0} || IsDocument(url) || Reviews.GetSession(url)?.Session != null)
                    await ValidateModelAsync(proposed, job, ct);
                return _queue.Enqueue(job with { Address = url, Mode = IsDocument(url) ? "report" : job.Mode });
            case "cancel": _queue.Cancel(Id()); return QueueViews();
            case "recovery": return RecoveryInfo(Id());
            case "resume": return ResumeJob(Id(),p);
            case "retry": return _queue.Enqueue(_queue.Items.Single(i => i.Id == Id()).Assignment);
            case "runs": return Runs(Url());
            case "report": return ReportFor(Url(), Id());
            case "evidence": return EvidenceFor(Url(), Id(), p.Optional("finding"), p.Optional("evidence"));
            case "rate": return RunFor(Url(), Id()).Rate(p.Required("finding"), Value<RatingKind>(p, "rating"), note: p.Optional("note"));
            case "questions": return Questions(p.TryGetProperty("urls", out var asked) ? Value<string[]>(p, "urls") : []);
            case "conversation": return Conversation(Url(), Topic());
            case "conversation_seen": return SeenConversation(Url(), Topic());
            case "conversation_working": return Working(Url(), Topic());
            case "conversation_set": return Arrange(Url(), Topic(), p);
            case "conversation_branch": return Branch(Url(), Topic(), p.Optional("message"));
            case "conversation_delete": return DeleteConversation(Url(), Topic());
            case "conversations": return Conversations(p.Optional("words"));
            case "attach": return Attach(p.Optional("name") ?? "", p.Optional("path") is { } attached ? await ReadForAttachingAsync(attached, ct) : Convert.FromBase64String(p.Required("data")));
            case "attachment": return ReadAttachment(Id());
            case "stage": return StageUpload(p.Required("name"), Convert.FromBase64String(p.Required("data")));
            case "staged": return ReadUpload(Id(), p.Required("name"));
            case "pr_files": return await Reviews.AttachmentsAsync(Url(), ct);
            case "pr_file": return await RemoteFileAsync(Url(), p.Required("source"), ct);
            case "ask":
                Ask(Url(), p);
                return Conversation(Url(), Topic());
            case "stop": return StopAsking(Url(), Topic(), p.Optional("id"));
            // For automation that waits for the answer.
            case "chat":
                var reason = await Ask(Url(), p).Done.Task.WaitAsync(ct);
                SeenConversation(Url(), Topic());
                return reason == null ? _files.Conversation(Url(), Topic()) : throw new InvalidOperationException(reason);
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
                Body = p.Optional("body"), FilePath = p.Optional("file"), ThreadId = Number(p, "thread"), ParentCommentId = Number(p, "parent"),
                LineStart = Number(p, "start"), LineEnd = Number(p, "end"), ColStart = Number(p, "col_start"), ColEnd = Number(p, "col_end"),
                Side = p.Optional("side") ?? "right", ExpectedCommit = p.Optional("commit"), BaseIteration = Number(p, "from"),
                Author = DraftAuthor.User, AuthorName = s.LocalIdentity?.DisplayName ?? Environment.UserName
            };
            if (action is "create" or "edit" or "reply" && string.IsNullOrWhiteSpace(request.Body)) throw new ArgumentException("Add some text first.");
            if (IsDocument(url))
            {
                if (action is "create" or "reanchor")
                {
                    if (request.ExpectedCommit != s.Iteration.SourceCommit) throw new ArgumentException("This file has changed.");
                    if (action == "create")
                    {
                        id = Guid.NewGuid().ToString("N");
                        s.DraftOperations[id] = new() { Author = DraftAuthor.User, CreatedAt = DateTimeOffset.UtcNow.ToString("O"), Body = request.Body };
                    }
                    var note = s.DraftOperations[id!];
                    note.FilePath = request.FilePath ?? s.Files.Single().Path;
                    note.LineStart = request.LineStart;
                    note.LineEnd = request.LineEnd;
                    note.ColStart = request.ColStart;
                    note.ColEnd = request.ColEnd;
                    note.ReviewedCommit = request.ExpectedCommit;
                    note.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
                }
                else if (action == "delete") s.DraftOperations.Remove(id!);
                else if (action == "edit")
                {
                    var op = s.DraftOperations[id!];
                    op.OriginalBody ??= op.Body;
                    op.Body = request.Body;
                    op.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
                    (op.Edits ??= []).Add(new(op.UpdatedAt, "human", op.Body!, Platform.Origin));
                }
                else throw new InvalidOperationException("Local notes cannot be published.");
                s.Revision++;
                _files.Write(NoteKey(url), s);
            }
            else switch (action)
            {
                case "create": id = _drafts.CreateDraftComment(s.Id, request, rev).Id; break;
                case "reply": id = _drafts.CreateDraftReply(s.Id, request, rev).Id; break;
                case "reanchor": _drafts.Reanchor(s.Id, id!, p.Required("file"), request.LineStart, request.LineEnd,
                    request.Side, rev, request.ColStart, request.ColEnd, p.Required("commit")); break;
                case "edit":
                    // The core protects what was approved from being edited by accident. Here a person chose to.
                    bool approved = s.DraftOperations.GetValueOrDefault(id!)?.Status == DraftStatus.Pending;
                    if (approved) _drafts.UnapproveDraft(s.Id, id!, rev);
                    _drafts.EditDraft(s.Id, id!, request.Body!, expectedRevision: approved ? null : rev);
                    break;
                case "delete": _drafts.DeleteDraft(s.Id, id!, expectedRevision: rev); break;
                case "restore": _drafts.RestoreDraft(s.Id, id); break;
                case "reanchor_many": _drafts.ReanchorDrafts(s.Id, Value<DraftMove[]>(p, "moves"), p.Required("commit"), rev); break;
                case "delete_many": _drafts.DeleteDrafts(s.Id, Value<string[]>(p, "ids"), rev); break;
                case "restore_many": _drafts.RestoreDrafts(s.Id, Value<string[]>(p, "ids")); break;
                case "approve": _drafts.ApproveDraft(s.Id, id!, rev); break;
                case "unapprove": _drafts.UnapproveDraft(s.Id, id!, rev); break;
                case "approve_all": _drafts.ApproveAllDrafts(s.Id, rev); break;
                case "reaction": request.Reaction = Value<CommentReaction>(p, "reaction"); request.CommentId = Number(p, "comment");
                    id = _drafts.CreateDraftCommentReaction(s.Id, request, rev).Id; break;
                case "state": request.ToThreadStatus = Value<ThreadStatus>(p, "status");
                    id = _drafts.CreateDraftThreadStatusChange(s.Id, request, rev).Id; break;
                default: throw new ArgumentException("Unknown draft action.");
            }
            // Only this window can ask for it, and only for what the user just wrote or chose. Agents go through the
            // core, where nothing approves itself.
            string? waits = null;
            if (Flag(p, "approve") && action is "create" or "reply" or "edit" or "reaction" or "state" && !IsDocument(url))
                try { _drafts.ApproveDraft(s.Id, id!); }
                catch (SessionServiceException e) { waits = e.Message; } // Saved all the same.
            if (action is "create" or "reply" or "edit" && id != null && p.Optional("conversation") is { Length: > 0 } topic) Link(url, topic, new(id, p.Optional("message")));
            return new { id, waits, view = View(url, false) };
        }
    }
}
