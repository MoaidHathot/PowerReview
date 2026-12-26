using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using PowerReview.Core.Git;
using PowerReview.Core.Models;

namespace PowerReview.Core.Services;

public sealed partial class ProposalService
{
    private static ProposedFix Require(ReviewSession session, string id) => session.Proposals.GetValueOrDefault(id)
        ?? throw new ProposalServiceException($"Proposal not found: {id}");

    private static string RequirePath(ReviewSession session) => session.FixWorktree?.Path
        ?? throw new ProposalServiceException("Prepare the fix worktree first.");

    private static string IntegrationBranch(ReviewSession session) => $"{session.BranchPrefix}/applied/{session.PullRequest.Id}";

    private static List<string> ChangedPaths(ReviewSession s, ProposedFix p) => GitOperations.RunAsync(
        ["diff", "--name-only", "-z", p.BaseCommit!, p.TipCommit!], RequirePath(s), raw: true)
        .GetAwaiter().GetResult().Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static string ResolveTip(ReviewSession s, ProposedFix p)
    {
        if (!p.BranchName.StartsWith($"{s.BranchPrefix}/fix/{s.PullRequest.Id}/", StringComparison.Ordinal) ||
            !s.FixWorktree!.OwnedBranches.Contains(p.BranchName))
            throw new ProposalServiceException("Use a fix branch created for this review.");
        var path = RequirePath(s);
        var tip = GitOperations.RunAsync(["rev-parse", "--verify", $"refs/heads/{p.BranchName}^{{commit}}"], path).GetAwaiter().GetResult();
        if (tip == p.BaseCommit || p.BaseCommit == null ||
            !GitOperations.TryRunAsync(["merge-base", "--is-ancestor", p.BaseCommit, tip], path).GetAwaiter().GetResult().Success)
            throw new ProposalServiceException("Commit the proposed fix on top of the current PR revision first.");
        return tip;
    }

    private static void VerifyApproval(ReviewSession s, ProposedFix p, string? expectedTip)
    {
        if (s.FixWorktree == null && s.Git.RepoPath == null) return; // Legacy metadata-only proposals cannot be applied.
        if (s.FixWorktree == null || p.TipCommit == null || p.BaseCommit != s.Iteration.SourceCommit ||
            p.RevisionRequest != null || expectedTip != null && expectedTip != p.TipCommit || ResolveTip(s, p) != p.TipCommit)
            throw new ProposalServiceException("Proposal is stale. Register a revision and inspect the diff before approval.");
    }

    private async Task FinishApplyAsync(ReviewSession s, ProposedFix p, CancellationToken ct)
    {
        var head = await GitOperations.RunAsync(["rev-parse", "HEAD"], RequirePath(s), ct: ct);
        if (s.FixWorktree!.IntegrationCommit == head) throw new ProposalServiceException("No changes applied.");
        s.FixWorktree.IntegrationCommit = p.AppliedCommit = head;
        p.Status = ProposalStatus.Applied;
        p.UpdatedAt = Timestamp();
        p.Conflict = false;
        s.History.Add(new(p.UpdatedAt, "applied", Commit: head));
        _store.Save(s);
    }

    private static async Task PushAsync(ReviewSession s, CancellationToken ct)
    {
        var commit = s.FixWorktree?.IntegrationCommit;
        if (commit == null || s.PullRequest.ForkUrl != null || s.Proposals.Values.Any(p => p.Conflict))
            throw new ProposalServiceException("No completed same-repository integration to push.");
        await GitOperations.RunAsync(["push", "origin", $"{commit}:refs/heads/{s.PullRequest.SourceBranch}"], RequirePath(s), ct: ct);
    }

    public async Task PushAppliedAsync(string sessionId, CancellationToken ct)
    {
        using var lck = _store.AcquireLock(sessionId);
        await PushAsync(LoadOrThrow(sessionId), ct);
    }

    public async Task<ProposedFix> RecoverAsync(string sessionId, string id, bool abort, CancellationToken ct)
    {
        using var lck = _store.AcquireLock(sessionId);
        var s = LoadOrThrow(sessionId);
        var p = Require(s, id);
        var path = RequirePath(s);
        if (!p.Conflict || await GitOperations.GetCurrentBranchAsync(path, ct) != IntegrationBranch(s))
            throw new ProposalServiceException("No interrupted apply on the current branch.");
        var result = await GitOperations.TryRunAsync(["-c", "core.editor=true", "cherry-pick", abort ? "--abort" : "--continue"], path, ct: ct);
        if (!result.Success) throw new ProposalServiceException(result.Stderr);
        if (!abort) await FinishApplyAsync(s, p, ct);
        else { p.Conflict = false; _store.Save(s); }
        return p;
    }

    public async Task<ProposedFix> ReviseAsync(string sessionId, string id, string? request = null,
        string? file = null, int[]? hunks = null, CancellationToken ct = default)
    {
        using var lck = _store.AcquireLock(sessionId);
        var s = LoadOrThrow(sessionId);
        var p = Require(s, id);
        if (p.Status == ProposalStatus.Applied || p.Conflict) throw new ProposalServiceException("Cannot revise this proposal.");
        p.Revisions.Add(new(Timestamp(), p.BranchName, p.TipCommit, p.RevisionRequest));
        if (file != null)
        {
            VerifyApproval(s, p, null);
            if (!p.FilesChanged.Contains(file)) throw new ProposalServiceException("Select one of the proposed files.");
            var path = RequirePath(s);
            var patch = await GitOperations.RunAsync(["--literal-pathspecs", "diff", "--no-ext-diff", "--no-color", "--binary",
                p.BaseCommit!, p.TipCommit!, "--", file], path, ct: ct, raw: true, maxChars: 2_000_000);
            if (patch.Length == 0) throw new ProposalServiceException("No changes for selected file.");
            if (hunks is { Length: > 0 })
            {
                var parts = Regex.Split(patch, "(?m)(?=^@@ )");
                if (hunks.Any(i => i < 0 || i >= parts.Length - 1)) throw new ProposalServiceException("Invalid hunk index.");
                patch = parts[0] + string.Concat(hunks.Distinct().Order().Select(i => parts[i + 1]));
            }
            var index = Path.Combine(Path.GetTempPath(), $"powerreview-{Guid.NewGuid():N}.index");
            try
            {
                await GitOperations.RunAsync(["read-tree", p.BaseCommit!], path, ct: ct, indexFile: index);
                await GitOperations.RunAsync(["apply", "--cached", "-"], path, ct: ct, indexFile: index, input: patch);
                var tree = await GitOperations.RunAsync(["write-tree"], path, ct: ct, indexFile: index);
                var tip = await GitOperations.RunAsync(["commit-tree", tree, "-p", p.BaseCommit!, "-m", "Select proposal changes"], path, ct: ct);
                p.BranchName = $"{s.BranchPrefix}/fix/{s.PullRequest.Id}/selection-{Guid.NewGuid():N}";
                await GitOperations.RunAsync(["branch", p.BranchName, tip], path, ct: ct);
                s.FixWorktree!.OwnedBranches.Add(p.BranchName);
                p.FilesChanged = [file];
            }
            finally { File.Delete(index); }
        }
        if (request == null)
        {
            p.BaseCommit = s.Iteration.SourceCommit;
            p.TipCommit = ResolveTip(s, p);
            p.FilesChanged = ChangedPaths(s, p);
        }
        p.RevisionRequest = request;
        p.Validation = null;
        p.Status = ProposalStatus.Draft;
        p.UpdatedAt = Timestamp();
        if (p.ReplyDraftId != null && s.DraftOperations.TryGetValue(p.ReplyDraftId, out var reply) && reply.Status == DraftStatus.Pending)
            reply.Status = DraftStatus.Draft;
        _store.Save(s);
        return p;
    }

    public async Task<string> CheckoutAsync(string sessionId, string id, CancellationToken ct)
    {
        using var lck = _store.AcquireLock(sessionId);
        var s = LoadOrThrow(sessionId);
        var p = Require(s, id);
        var path = RequirePath(s);
        if (!s.FixWorktree!.OwnedBranches.Contains(p.BranchName) || s.Proposals.Values.Any(other => other.Conflict)
            || await WorktreeManager.IsDirtyAsync(path, ct)) throw new ProposalServiceException("Fix worktree unavailable or dirty.");
        await GitOperations.RunAsync(["checkout", p.BranchName], path, ct: ct);
        return path;
    }

    public async Task<ProposalValidation> ValidateAsync(string sessionId, string id, List<string> command, CancellationToken ct)
    {
        if (command.Count == 0) throw new ProposalServiceException("Set test_command in your user configuration first.");
        var path = await CheckoutAsync(sessionId, id, ct);
        var s = LoadOrThrow(sessionId);
        var p = Require(s, id);
        VerifyApproval(s, p, null);
        var start = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = path,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };
        foreach (var arg in command.Skip(1)) start.ArgumentList.Add(arg);
        // Running tests is no reason for a new .NET SDK to add its tools folder to the user's registered PATH.
        start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false";
        using var proc = Process.Start(start) ?? throw new ProposalServiceException("Could not start tests.");
        proc.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        StringBuilder output = new(), errors = new();
        var reading = Task.WhenAll(ReadAsync(proc.StandardOutput, output), ReadAsync(proc.StandardError, errors));
        try { await proc.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { if (!proc.HasExited) proc.Kill(true); throw; }
        // A server the tests leave running can hold their output open for good. What they said themselves has arrived by then.
        await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5), timeout.Token));
        string text;
        lock (output) lock (errors) text = output.ToString() + errors;
        using var lck = _store.AcquireLock(sessionId);
        s = LoadOrThrow(sessionId);
        var current = Require(s, id);
        if (current.TipCommit != p.TipCommit || await GitOperations.RunAsync(["rev-parse", "HEAD"], path, ct: ct) != p.TipCommit)
            throw new ProposalServiceException("Proposal changed during tests.");
        current.Validation = new(Timestamp(), p.TipCommit!, proc.ExitCode, text[Math.Max(0, text.Length - 16000)..]);
        _store.Save(s);
        return current.Validation;
    }

    private static async Task ReadAsync(StreamReader reader, StringBuilder text)
    {
        var buffer = new char[4096];
        for (int n; (n = await reader.ReadAsync(buffer)) > 0;)
            lock (text) text.Append(buffer, 0, n);
    }
}
