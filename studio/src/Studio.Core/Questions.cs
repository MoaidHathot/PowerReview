using PowerReview.Core.Models;
using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;
using ReviewEvent = PowerReview.Harness.ReviewEvent;

namespace PowerReviewer.Studio;

/// <summary>A private conversation as lists and comment cards show it. What was said stays in its own file.</summary>
/// <param name="About">The pull request or document it belongs to.</param>
/// <param name="Place">What the page needs to open it again: the passage, the version, the reply in focus.</param>
/// <param name="Question">The last thing asked, shortened. Two conversations can be about the same line.</param>
/// <param name="Open">Something is still unanswered. If nobody works on it, Studio ended without a chance to say so.</param>
/// <param name="Title">The place it is about, such as a file and its lines.</param>
/// <param name="Name">What it is about. An agent proposes it, and the user can change it.</param>
/// <param name="Named">The user chose the name, so no agent changes it.</param>
/// <param name="Settled">Done. It stays, but out of the way.</param>
/// <param name="Asks">What an agent needs to know from the user. It waits until somebody answers, dismisses or defers it.</param>
/// <param name="Later">The user will get to it. It no longer counts as waiting.</param>
/// <param name="From">The conversation it branched off from.</param>
/// <param name="Conclusion">What came of it, in the user's words or approved by them.</param>
/// <param name="Concluded">When that was written. Whatever was said later isn't in it.</param>
/// <param name="Wrote">Comments that came out of it.</param>
public sealed record Talk(string Url, string Topic, string Title, string About, DateTimeOffset At, int Answers = 0,
    bool Unseen = false, string? Error = null, JsonElement? Place = null, string? Question = null, bool Open = false,
    string? Name = null, bool Named = false, bool Pinned = false, bool Settled = false, string? Mode = null, string? Agent = null,
    string? Asks = null, bool Later = false, string? From = null, string? Conclusion = null, DateTimeOffset? Concluded = null, WrittenComment[]? Wrote = null);

// Questions are answered in the background. Those in one conversation follow each other, because each can build
// on the answer before it. Different conversations don't wait for one another.
public sealed partial class StudioDesk
{
    private sealed class Turn(string id, string url, string topic, string text, JsonElement args)
    {
        public readonly string Id = id, Url = url, Topic = topic, Text = text;
        public readonly JsonElement Args = args;
        public readonly CancellationTokenSource Stop = new();
        /// <summary>Why there is no answer, or null once there is one.</summary>
        public readonly TaskCompletionSource<string?> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>The code and discussion as they were when the question was asked, however long it waits.</summary>
        public Task<Pinned> Pinned = null!;
        public Task? Work;
        public DateTimeOffset? Started;
        /// <summary>The user ended it, so its end is no news.</summary>
        public volatile bool Ended;
        public volatile string Step = "Getting ready";
        public volatile string? Run;
        /// <summary>What each agent has done so far: first the one who answers, then everybody it asked.</summary>
        public readonly List<Lane> Lanes = [];
        public bool In(string url, string topic) => Topic == topic && string.Equals(Url, url, StringComparison.OrdinalIgnoreCase);
    }
    private sealed record Pinned(ReviewRequest Request, ReviewerProfile Profile, Dialogue Dialogue, string Question, bool RequireCheck, string? Version, Reference[] Materials);

    private const int MostWaiting = 40;
    private const string Closed = "Studio closed before this was answered.";
    private readonly Lock _asking = new();
    private readonly List<Turn> _turns = [];
    private readonly HashSet<string> _indexed = new(StringComparer.OrdinalIgnoreCase);
    private bool _closing, _recovered;
    private bool Answering { get { lock (_asking) return _turns.Count > 0; } }
    private bool Discussing(string url) { lock (_asking) return _turns.Any(t => string.Equals(t.Url, url, StringComparison.OrdinalIgnoreCase)); }

    /// <summary>Saves the question and answers it in the background. Asking a failed one again keeps its place.</summary>
    private Turn Ask(string url, JsonElement args)
    {
        string topic = args.Required("topic"), text = args.Required("question"), mode = args.Optional("mode") ?? "investigate", to = args.Optional("agent") is { Length: > 0 } agent ? agent : "auto";
        if (text.Length > 16000 || topic.Length > 400) throw new ArgumentException("Shorten the message.");
        if (!ConversationAgents.Modes.Contains(mode)) throw new ArgumentException("Choose to explore, investigate or challenge.");
        var about = AboutOf(url);
        var attachments = AttachedTo(args);
        Message Asked(string id) => new(id, "You", text, DateTimeOffset.UtcNow, To: to, Mode: mode, Shown: args.TryGetProperty("shown", out var shown) && shown.ValueKind == JsonValueKind.Array ? Value<string[]>(args, "shown") : null,
            Attachments: attachments.Length > 0 ? attachments : null, Reply: args.Optional("reply"));
        lock (_asking)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            if (_turns.Count >= MostWaiting) throw new InvalidOperationException($"{MostWaiting} questions are waiting already. Let some of them finish first.");
            var id = Guid.NewGuid().ToString("N");
            _files.Converse(url, topic, messages =>
            {
                var again = args.Optional("again");
                int open = messages.FindIndex(m => m.Id == again);
                // The same words after a failure are the same question, also when they were typed again.
                if (open < 0 && messages.Count > 0 && messages[^1].Text == text) open = messages.Count - 1;
                if (open < 0 || messages[open].Speaker != "You" || Answered(messages, open) || _turns.Any(t => t.Id == messages[open].Id))
                    messages.Add(Asked(id));
                else
                {
                    (id, text) = (messages[open].Id, messages[open].Text);
                    messages[open] = Asked(id) with { Attachments = messages[open].Attachments ?? Asked(id).Attachments, Reply = messages[open].Reply };
                }
                // Whatever the user says now is the answer an agent was waiting for, or makes it unnecessary.
                for (int i = 0; i < messages.Count; i++)
                    if (messages[i] is { Answer.Inquiry: not null, Resolved: null }) messages[i] = messages[i] with { Resolved = "answered" };
            });
            _files.KeepUnsent(url, topic, "");
            var turn = new Turn(id, url, topic, text, args.Clone());
            turn.Pinned = Task.Run(() => PinAsync(turn));
            _ = turn.Pinned.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); // Reported when its turn comes.
            _turns.Add(turn);
            Note(url, topic, talk => (talk ?? new(url, topic, "", about, default)) with
            {
                Title = args.Optional("title") ?? talk?.Title ?? "", About = about, At = DateTimeOffset.UtcNow, Unseen = false, Error = null, Question = Clip(text, 200), Open = true,
                Mode = mode, Agent = to, Asks = null, Later = false, Settled = false,
                Place = args.TryGetProperty("place", out var place) && place.ValueKind == JsonValueKind.Object ? place.Clone() : talk?.Place
            });
            PumpQuestions();
            return turn;
        }
    }

    private static bool Answered(List<Message> messages, int question) =>
        question + 1 < messages.Count && messages[question + 1].Speaker != "You";

    private void PumpQuestions()
    {
        lock (_asking)
            while (!_closing && _turns.Count(t => t.Started != null) < Settings.QuestionConcurrency)
            {
                var next = _turns.FirstOrDefault(t => t.Started == null && !_turns.Any(other => other.Started != null && other.In(t.Url, t.Topic)));
                if (next == null) return;
                next.Started = DateTimeOffset.UtcNow;
                next.Work = Task.Run(() => AnswerAsync(next));
            }
    }

    private async Task AnswerAsync(Turn turn)
    {
        string? error = null;
        ConversationAnswer? said = null;
        var ct = turn.Stop.Token;
        try
        {
            var pinned = await turn.Pinned.WaitAsync(ct);
            var (self, watch) = (pinned.Dialogue.Self, System.Diagnostics.Stopwatch.StartNew());
            var all = _files.Conversation(turn.Url, turn.Topic);
            int at = all.FindIndex(m => m.Id == turn.Id);
            var given = _files.Memory(turn.Url, turn.Topic);
            // What was attached earlier can still be meant.
            var (texts, pictures) = Materials(at < 0 ? all : all[..(at + 1)], pinned.Materials);
            var request = pinned.Request with { Conversation = History(all[..Math.Max(0, at)], (pinned.Profile.Budget ?? new()).MaxInputChars / 3), Agent = self.Role, Question = pinned.Question,
                Dialogue = pinned.Dialogue with { Memory = given.Length > 0 ? given : null } };
            turn.Step = "Thinking";
            lock (turn.Lanes) turn.Lanes.Add(new("ask", self.Role, self.Name, null) { Step = turn.Step });
            await using var host = Host(request, pinned.Profile, watch: e => Follow(turn, e), attached: texts, images: pictures);
            var handle = host.Harness.Start(request, ct);
            turn.Run = handle.Id;
            var answer = await handle.Completion;
            // A model's prose is not an execution receipt. Link the tool record
            // even if the model forgot to cite it, including unsuccessful trials.
            var trials = _api.Store.Open(answer.RunId).Evidence().Where(e => e.Tool == "experiment").Select(TrialOf).ToArray();
            var settings = pinned.Profile.Agents?.GetValueOrDefault(self.Role) ?? DefaultAgent(pinned.Profile);
            _files.Converse(turn.Url, turn.Topic, messages =>
            {
                var reply = new Message(Guid.NewGuid().ToString("N"), self.Name, answer.Summary, DateTimeOffset.UtcNow,
                    answer.RunId, answer.Answer, answer.Snapshot, trials, pinned.RequireCheck, Role: self.Role, Mode: pinned.Dialogue.Mode,
                    Model: settings.Model, Effort: settings.Effort, Version: pinned.Version, Seconds: Math.Round(watch.Elapsed.TotalSeconds, 1));
                int asked = messages.FindIndex(m => m.Id == turn.Id);
                if (asked < 0) messages.Add(reply);
                else
                {
                    messages[asked] = messages[asked] with { Source = pinned.Request.Target.Snapshot, Version = pinned.Version };
                    messages.Insert(asked + 1, reply);
                }
            });
            said = answer.Answer;
            if (said?.Memory is { } points)
            {
                // The user may have corrected it while the agent was thinking.
                var now = _files.Memory(turn.Url, turn.Topic);
                _files.Remember(turn.Url, turn.Topic, [.. points.Except(given.Except(now)).Concat(now.Except(given)).Distinct().Take(12)]);
            }
        }
        catch (OperationCanceledException) when (turn.Stop.IsCancellationRequested)
        { error = _closing ? Closed : "You stopped this answer."; }
        catch (Exception e) when (e is not OutOfMemoryException) { error = e is OperationCanceledException ? "The agent was interrupted. Check its connection and try again." : e.Message; }
        // Whatever goes wrong while cleaning up, the answer is there.
        Settle(turn, said != null ? null : error, said);
        PumpQuestions();
    }

    private void Settle(Turn turn, string? error, ConversationAnswer? said = null)
    {
        bool more;
        lock (_asking) more = _turns.Any(t => t != turn && t.In(turn.Url, turn.Topic));
        try
        {
            if (error != null)
                _files.Converse(turn.Url, turn.Topic, messages =>
                {
                    int asked = messages.FindIndex(m => m.Id == turn.Id);
                    if (asked >= 0) messages[asked] = messages[asked] with { Error = error };
                });
            Note(turn.Url, turn.Topic, talk => talk == null ? null : talk with
                { At = DateTimeOffset.UtcNow, Answers = talk.Answers + (error == null ? 1 : 0), Error = error, Unseen = !turn.Ended, Open = more,
                    // Somebody who already asked the next question isn't waiting to be asked.
                    Asks = more ? null : said?.Inquiry?.Question, Later = false, Name = talk.Named ? talk.Name : talk.Name ?? said?.Title });
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { error ??= "The answer couldn't be saved. " + e.Message; }
        finally
        {
            lock (_asking) _turns.Remove(turn);
            turn.Done.TrySetResult(error);
        }
    }

    private static Trial TrialOf(Evidence e)
    {
        try
        {
            var measurements = ReviewJson.Read<ExperimentResult>(e.Result.Content).Measurements;
            var problem = measurements.Select(m => m.Problem ?? Measurement.ProblemOf(m.ExitCode, m.Output)).FirstOrDefault(p => p != null);
            return new(e.Id, e.Result.Source, measurements.Length > 0 && measurements.All(m => m.ExitCode == 0), problem ?? "");
        }
        catch (JsonException) { return new(e.Id, e.Result.Source, null, ""); } // Truncated evidence still has an ID.
    }

    private static string Clip(string text, int length) => text.Length > length ? text[..length] + " … [abbreviated]" : text;

    /// <summary>What a check can be written in under these settings.</summary>
    private static string[] ChecksOf(ReviewerProfile profile) =>
        (profile.Experiments?.ScratchRecipes ?? []).Keys.Select(name => ReviewPolicy.LanguageNames.GetValueOrDefault(name, name)).ToArray();

    /// <summary>One conversation: what was said, and what is still on its way.</summary>
    private object Conversation(string url, string topic)
    {
        var messages = _files.Conversation(url, topic);
        if (messages.Any(m => m.Trials?.Any(t => t.Problem == null) == true || m.Answer?.Citations.Any(Nameless) == true))
            _files.Converse(url, topic, list => { for (int i = 0; i < list.Count; i++) list[i] = Clarify(list[i]); messages = list; });
        lock (_asking)
        {
            var turns = _turns.Where(t => t.In(url, topic)).Select(Describe).ToArray();
            return new { messages, responding = turns.Length > 0, turns, memory = _files.Memory(url, topic), unsent = _files.Unsent(url, topic) };
        }
    }

    // Answers saved by earlier versions name evidence by its number or its record, and call a check that never ran a failure.
    private static bool Nameless(Citation c) => c.Label == "references" || c.Label.StartsWith("scratch:", StringComparison.Ordinal) ||
        c.Label.StartsWith("experiment:", StringComparison.Ordinal) || c.Label.Length < 8 && c.Label.StartsWith('p') && int.TryParse(c.Label.AsSpan(1), out _);
    private Message Clarify(Message m)
    {
        if (m.Run == null) return m;
        ConversationAnswer? Sorted(Func<string, Citation?> name)
        {
            if (m.Answer is not { } answer || !answer.Citations.Any(Nameless)) return m.Answer;
            var cited = answer.Citations.Where(c => !Nameless(c)).ToArray();
            var rest = answer.Citations.Where(Nameless).Select(c => name(c.Evidence)).OfType<Citation>().ToArray();
            return cited.Length == 0 ? answer with { Citations = rest } : answer with { Citations = cited, AlsoRead = rest };
        }
        try
        {
            var run = _api.Store.Open(m.Run);
            var subject = new Lazy<Subject>(() => run.Subject);
            return m with
            {
                Trials = m.Trials?.Select(t => t.Problem != null ? t : TrialOf(run.GetEvidence(t.Evidence))).ToArray(),
                Answer = Sorted(id => VerifiedReview.Named(id, subject.Value, run.GetEvidence))
            };
        }
        // The review it belongs to is gone. What was said still reads fine without it.
        catch (Exception e) when (e is IOException or ArgumentException or JsonException)
        { return m with { Trials = m.Trials?.Select(t => t with { Problem = t.Problem ?? "" }).ToArray(), Answer = Sorted(_ => null) }; }
    }

    /// <summary>Stops one answer, or takes back a question that is still waiting. Without an ID, all of this conversation.</summary>
    private object StopAsking(string url, string topic, string? id)
    {
        Turn[] chosen, waiting;
        lock (_asking)
        {
            chosen = _turns.Where(t => t.In(url, topic) && (id == null || t.Id == id)).ToArray();
            waiting = chosen.Where(t => t.Started == null).ToArray();
            foreach (var turn in waiting) _turns.Remove(turn);
            foreach (var turn in chosen) turn.Ended = true;
        }
        if (waiting.Length > 0) TakeBack(url, topic, waiting);
        // An answer can end right here, on this thread, and make room for the next question.
        foreach (var turn in chosen) turn.Stop.Cancel();
        foreach (var turn in waiting) turn.Done.TrySetResult("You took this question back.");
        return Conversation(url, topic);
    }

    private void TakeBack(string url, string topic, Turn[] questions)
    {
        Message[] left = [];
        _files.Converse(url, topic, messages =>
        {
            messages.RemoveAll(m => questions.Any(t => t.Id == m.Id));
            left = messages.ToArray();
        });
        bool more;
        lock (_asking) more = _turns.Any(t => t.In(url, topic));
        _files.Change<Dictionary<string, Talk>>("conversations", [], talks =>
        {
            var key = StudioFiles.ChatKey(url, topic);
            // Without a word in it, there is no conversation.
            if (left.Length == 0) talks.Remove(key);
            else if (talks.TryGetValue(key, out var talk))
                talks[key] = talk with { Open = more, Question = left.LastOrDefault(m => m.Speaker == "You") is { } last ? Clip(last.Text, 200) : null };
        });
    }

    private void Note(string url, string topic, Func<Talk?, Talk?> change) => _files.Change<Dictionary<string, Talk>>("conversations", [], talks =>
    {
        var key = StudioFiles.ChatKey(url, topic);
        if (change(talks.GetValueOrDefault(key)) is { } talk) talks[key] = talk;
    });

    private object SeenConversation(string url, string topic)
    {
        Note(url, topic, talk => talk == null ? null : talk with { Unseen = false });
        return true;
    }

    /// <summary>The conversations of these reviews, and any other that is being answered or has something new.</summary>
    private object Questions(string[] urls) => Listed(urls, all: false).Select(row => row.Shown).ToArray();

    private (Talk Talk, object Shown)[] Listed(string[] urls, bool all)
    {
        MarkInterrupted();
        foreach (var url in urls) IndexConversations(url);
        var unsent = _files.Read<Dictionary<string, string>>("unsent", []);
        (Turn Turn, DateTimeOffset? Started, string Step)[] turns;
        // An answer leaves this list right after it is saved. Look here first, so it can't be missing from both.
        lock (_asking) turns = _turns.Select(t => (t, t.Started, t.Step)).ToArray();
        return _files.Read<Dictionary<string, Talk>>("conversations", []).Values
            .Select(talk => (talk, mine: turns.Where(t => t.Turn.In(talk.Url, talk.Topic)).ToArray()))
            .Where(row => all || row.talk.Unseen || row.talk is { Asks: not null, Later: false } || row.mine.Length > 0 || urls.Contains(row.talk.Url, StringComparer.OrdinalIgnoreCase))
            .Select((Talk, object) (row) =>
            {
                var (talk, mine) = row;
                var now = mine.OrderBy(t => t.Started == null).FirstOrDefault();
                return (talk, new { talk.Url, talk.Topic, talk.Title, talk.About, talk.At, talk.Answers, talk.Unseen, talk.Error, talk.Place,
                    talk.Name, talk.Named, talk.Pinned, talk.Settled, talk.Mode, talk.Agent, talk.From, talk.Later, talk.Conclusion, talk.Concluded, talk.Wrote, unsent = unsent.ContainsKey(StudioFiles.ChatKey(talk.Url, talk.Topic)),
                    asks = mine.Length > 0 ? null : talk.Asks, team = now.Turn == null ? [] : Helping(now.Turn),
                    state = now.Turn == null ? null : now.Started != null ? "working" : "waiting",
                    question = now.Turn == null ? talk.Question : Clip(now.Turn.Text, 200),
                    step = now.Started == null ? null : now.Step, now.Started, waiting = mine.Count(t => t.Started == null) });
            }).ToArray();
    }

    // After a crash or a forced restart, nobody was left to write down that a question stayed without an answer.
    private void MarkInterrupted()
    {
        lock (_asking)
        {
            if (_recovered) return;
            _recovered = true;
        }
        foreach (var talk in _files.Read<Dictionary<string, Talk>>("conversations", []).Values.Where(t => t.Open).ToArray())
        {
            lock (_asking) if (_turns.Any(t => t.In(talk.Url, talk.Topic))) continue;
            _files.Converse(talk.Url, talk.Topic, messages =>
            {
                for (int i = messages.Count - 1; i >= 0 && messages[i] is { Speaker: "You", Error: null }; i--) messages[i] = messages[i] with { Error = Closed };
            });
            Note(talk.Url, talk.Topic, t => t == null ? null : t with { Open = false, Error = Closed, Unseen = true });
        }
    }

    // Conversations from before this list existed are found by what they can be about.
    private void IndexConversations(string url)
    {
        if (IsDesk(url)) return;
        lock (_asking) if (!_indexed.Add(url)) return;
        try
        {
            if (!_files.HasConversations(url)) return;
            var s = Session(url);
            var known = _files.Read<Dictionary<string, Talk>>("conversations", []);
            var topics = s.Threads.Items.SelectMany(t => t.Comments.Select(c => $"thread:{t.Id}:{c.Id}").Prepend($"thread:{t.Id}"))
                .Concat(s.DraftOperations.Keys).Prepend("review");
            foreach (var topic in topics.Where(topic => !known.ContainsKey(StudioFiles.ChatKey(url, topic))))
                if (_files.Conversation(url, topic) is { Count: > 0 } messages)
                    Note(url, topic, talk => talk ?? new(url, topic, "", s.PullRequest.Title, messages[^1].At, messages.Count(m => m.Speaker != "You"),
                        Question: messages.LastOrDefault(m => m.Speaker == "You") is { } last ? Clip(last.Text, 200) : null));
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or ArgumentException or ReviewServiceException) { /* The review isn't open here. */ }
    }

    private async Task StopQuestionsAsync()
    {
        Turn[] open;
        lock (_asking)
        {
            _closing = true;
            open = _turns.ToArray();
        }
        foreach (var turn in open) turn.Stop.Cancel();
        await Task.WhenAll(open.Select(t => t.Work).OfType<Task>());
        foreach (var turn in open.Where(t => t.Work == null)) Settle(turn, Closed);
    }
}
