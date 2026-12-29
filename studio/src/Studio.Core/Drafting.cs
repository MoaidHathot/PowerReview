using PowerReview.Core.Models;
using PowerReviewer.Strategies;
using System.Text.RegularExpressions;

namespace PowerReviewer.Studio;

/// <summary>A comment that came out of a conversation. Published, it is still found by the draft it was.</summary>
/// <param name="Message">The answer it was written from.</param>
public sealed record WrittenComment(string Draft, string? Message = null);

// A conversation is private, and a comment isn't. Nothing gets from one to the other by itself: what is written here goes
// back to the user, who changes it and saves it like any other text.
public sealed partial class StudioDesk
{
    private const int EnoughSamples = 6;
    [GeneratedRegex(@"@<[^>\n]+>")] private static partial Regex Mention();
    [GeneratedRegex(@"^(?<fence>```|~~~).*?(?:^\k<fence>|\z)", RegexOptions.Multiline | RegexOptions.Singleline)] private static partial Regex Listing();

    private async Task<Reworded> ComposeAsync(string url, string id, JsonElement p, CancellationToken ct)
    {
        var topic = p.Required("topic");
        var all = _files.Conversation(url, topic);
        int at = p.Optional("message") is { } chosen ? all.FindIndex(m => m.Id == chosen) : all.FindLastIndex(m => m.Speaker != "You");
        if (at < 0) throw new ArgumentException(p.Optional("message") == null ? "There is no answer to write from yet." : "That message isn't there any more.");
        var kind = p.Optional("kind") ?? "comment";
        // Others read it. Everything that only the user can see needs a second look.
        bool open = kind is "comment" or "reply" or "rewrite";
        // The last word can be the user's own, and it counts for how things ended.
        var said = kind == "conclusion" ? all : all[..(at + 1)];
        var s = IsDesk(url) ? null : Session(url);

        static string? Part(string? text, int most, bool end = false) => string.IsNullOrEmpty(text) ? null : text.Length <= most ? text : end ? text[^most..] : text[..most];
        var place = p.TryGetProperty("place", out var where) && where.ValueKind == JsonValueKind.Object ? ReviewJson.Read<CommentPlace>(where.GetRawText()) : null;
        bool whole = place?.Code is { Length: > 0 and <= 8000 };
        if (place != null) place = place with { Code = Part(place.Code, 8000), Before = Part(place.Before, 3000, end: true), After = Part(place.After, 3000) };

        Remark[]? discussion = null;
        if (s != null && Number(p, "thread") is { } threadId)
        {
            var thread = s.Threads.Items.FirstOrDefault(t => t.Id == threadId && !t.IsDeleted) ?? throw new InvalidOperationException("This discussion is no longer available. Refresh the PR.");
            var messages = thread.Comments.Where(c => !c.IsDeleted).ToArray();
            var focus = Number(p, "focus");
            discussion = [.. messages.Where((c, i) => i == 0 || i >= messages.Length - 14 || c.Id == focus).Select(c => new Remark(c.Author.Name, Clip(Mention().Replace(c.Body, "@someone"), 2500),
                You: Same(c.Author.Id, s.LocalIdentity?.Id), Answer: c.Id == focus && c.Id != messages[^1].Id))];
        }

        var room = Math.Min((Preview(IsDesk(url) ? null : url, null).Profile.Budget ?? new()).MaxInputChars / 2, 60_000);
        var brief = new Brief(kind, History(said, room), p.Optional("approach") ?? "fits", p.Optional("voice") ?? "me", !p.TryGetProperty("evidence", out var shows) || shows.ValueKind != JsonValueKind.False,
            Part(p.Optional("instruction")?.Trim(), 2000), Part(p.Optional("point")?.Trim(), 6000), place, Part(p.Optional("current"), 8000), discussion,
            _files.Memory(url, topic), open && s != null ? SamplesOf(s) : null, s?.PullRequest.Title, Suggest: whole && Flag(p, "suggest"));
        var written = await WriteAsync(url, id, (desk, choice, stop) => desk.ComposeAsync(brief, choice.Model, choice.Effort, stop), ct);
        return open && Confidential(said) is { Length: > 0 } names ? written with { Notes = [.. written.Notes,
            $"It may rest on {string.Join(" and ", names.Select(n => $"“{n}”"))}, which others may not be able to open. Check that you can share it."] } : written;
    }

    /// <summary>Whoever reads a comment later can go back to the conversation it came from. If it was rewritten, that is the last one.</summary>
    private void Link(string url, string topic, WrittenComment comment) => _files.Change<Dictionary<string, Talk>>("conversations", [], talks =>
    {
        foreach (var (key, talk) in talks.Where(t => t.Value.Wrote?.Any(w => w.Draft == comment.Draft) == true).ToArray())
            talks[key] = talk with { Wrote = [.. talk.Wrote!.Where(w => w.Draft != comment.Draft)] };
        var home = StudioFiles.ChatKey(url, topic);
        if (talks.TryGetValue(home, out var own)) talks[home] = own with { Wrote = [.. (own.Wrote ?? []).TakeLast(39), comment] };
    });

    /// <summary>What the user wrote to others lately, here first, so a text can sound like them. Agents post under the same account, and their words don't count.</summary>
    private string[] SamplesOf(ReviewSession here)
    {
        if (here.Provider.Type != ProviderType.AzDo) return [];
        var found = new List<string>();
        void Read(ReviewSession s)
        {
            var agents = s.DraftOperations.Values.Where(d => d.IsAiAuthored && d.Status == DraftStatus.Submitted).ToArray();
            bool Agent(CommentThread t, Comment c) => c.Body.Contains("<!-- powerreview-agent:", StringComparison.OrdinalIgnoreCase) || agents.Any(d => (d.PublishedThreadId ?? d.ThreadId) == t.Id &&
                (d.PublishedCommentId is { } posted ? posted == c.Id : d.OperationType == DraftOperationType.Comment && c.Id == t.Comments[0].Id));
            found.AddRange(s.Threads.Items.Where(t => !t.IsDeleted).SelectMany(t => t.Comments.Where(c => !c.IsDeleted && Same(c.Author.Id, s.LocalIdentity?.Id) && !Agent(t, c)))
                .OrderByDescending(c => c.CreatedAt, StringComparer.Ordinal).Select(c => Mention().Replace(Listing().Replace(c.Body, "[code]"), "@someone").Trim())
                // A "done" says nothing about a style, and an essay says too much.
                .Where(text => text.Length is >= 25 and <= 900).Except(found).ToArray());
        }
        Read(here);
        foreach (var other in _sessions.List().Where(o => o.ProviderType == ProviderType.AzDo && o.Id != here.Id && string.Equals(o.Organization, here.Provider.Organization, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.UpdatedAt, StringComparer.Ordinal).Take(8))
        {
            if (found.Count >= EnoughSamples) break;
            try { if (_sessions.Load(other.Id) is { } session) Read(session); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { /* A style can do without it. */ }
        }
        return [.. found.Take(EnoughSamples)];
    }

    /// <summary>What the answers rest on that isn't open to everybody: attachments, and sources marked as private.</summary>
    private string[] Confidential(List<Message> said)
    {
        bool Private(Message m, Citation c)
        {
            if (c.Evidence.StartsWith(VerifiedReview.Attached, StringComparison.Ordinal)) return true;
            try { return m.Run != null && _api.Store.Open(m.Run).GetEvidence(c.Evidence).Result.Private; }
            // Parts of the change have no record of their own, and an old run can be gone.
            catch (Exception e) when (e is IOException or JsonException or ArgumentException or InvalidOperationException) { return false; }
        }
        return [.. said.Where(m => m.Answer != null).Reverse().Take(6)
            .SelectMany(m => m.Answer!.Citations.Concat((m.Answer.Team ?? []).SelectMany(t => t.Citations)).Where(c => Private(m, c)).Select(c => c.Label)).Distinct().Take(2)];
    }
}
