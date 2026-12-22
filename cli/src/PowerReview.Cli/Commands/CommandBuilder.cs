using System.CommandLine;
using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReview.Cli.Commands;

/// <summary>
/// Builds all CLI commands for the powerreview tool.
/// </summary>
internal static partial class CommandBuilder
{
    internal static RootCommand Build(ServiceFactory services)
    {
        var root = new RootCommand("PowerReview — PR review management CLI tool");

        root.Subcommands.Add(BuildOpen(services));
        root.Subcommands.Add(BuildSession(services));
        root.Subcommands.Add(BuildFiles(services));
        root.Subcommands.Add(BuildDiff(services));
        root.Subcommands.Add(BuildThreads(services));
        root.Subcommands.Add(BuildThreadStatus(services));
        root.Subcommands.Add(BuildComment(services));
        root.Subcommands.Add(BuildReply(services));
        root.Subcommands.Add(BuildSubmit(services));
        root.Subcommands.Add(BuildVote(services));
        root.Subcommands.Add(BuildSync(services));
        root.Subcommands.Add(BuildRefresh(services));
        root.Subcommands.Add(BuildClose(services));
        root.Subcommands.Add(BuildSessions(services));
        root.Subcommands.Add(BuildConfig(services));
        root.Subcommands.Add(BuildMarkReviewed(services));
        root.Subcommands.Add(BuildUnmarkReviewed(services));
        root.Subcommands.Add(BuildMarkAllReviewed(services));
        root.Subcommands.Add(BuildCheckIteration(services));
        root.Subcommands.Add(BuildIterationDiff(services));
        root.Subcommands.Add(BuildWorkingDir(services));
        root.Subcommands.Add(BuildReadFile(services));
        root.Subcommands.Add(BuildFileContent(services));
        root.Subcommands.Add(BuildUpdateDescription(services));
        root.Subcommands.Add(BuildFixWorktree(services));
        root.Subcommands.Add(BuildProposal(services));
        root.Subcommands.Add(BuildAction(services));
        root.Subcommands.Add(BuildIdentity(services));
        root.Subcommands.Add(BuildReplies(services));
        root.Subcommands.Add(BuildAck(services));
        AddWorkspace(root, services);
        AddLocations(root, services);
        AddSnapshots(root, services);
        AddWork(root, services);

        return root;
    }

    // --- Shared options ---

    private static Option<string> PrUrlOption(bool required = true) => new("--pr-url")
    {
        Description = "The pull request URL",
        Required = required,
    };

    private static Option<string> SessionIdOption() => new("--session-id")
    {
        Description = "The session ID (alternative to --pr-url)",
    };

    // --- open ---

    private static Command BuildOpen(ServiceFactory services)
    {
        var prUrl = PrUrlOption(false);
        var basis = new Option<string?>("--base");
        var discover = new Option<bool>("--discover-repo") { Description = "Use cwd only when origin matches this PR" };
        var expectedSource = new Option<string?>("--expected-source");
        var expectedTarget = new Option<string?>("--expected-target");
        var head = new Option<string?>("--head");
        var commit = new Option<string?>("--commit");
        var staged = new Option<bool>("--staged");
        var working = new Option<bool>("--working-tree");
        var untracked = new Option<bool>("--include-untracked");
        var repoPath = new Option<string?>("--repo-path")
        {
            Description = "Path to an existing local git repository",
        };
        var autoClone = new Option<bool>("--auto-clone")
        {
            Description = "Automatically clone the repository if the repo path doesn't exist",
        };

        var cmd = new Command("open", "Open a review for a pull request. Fetches PR data, sets up git, creates/resumes session.")
        {
            prUrl, repoPath, autoClone, basis, head, commit, staged, working, untracked, discover, expectedSource, expectedTarget
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var repo = parseResult.GetValue(repoPath);
            var clone = parseResult.GetValue(autoClone);

            try
            {
                var modes = new[] { url != null, parseResult.GetValue(basis) != null, parseResult.GetValue(commit) != null,
                    parseResult.GetValue(staged), parseResult.GetValue(working) };
                if (modes.Count(m => m) != 1 || (parseResult.GetValue(head) != null && !modes[1]) || (parseResult.GetValue(untracked) && !modes[4]))
                    return CliOutput.WriteUsageError("Choose one of --pr-url, --base [--head], --commit, --staged, --working-tree [--include-untracked].");
                if (url != null && repo == null && parseResult.GetValue(discover))
                    repo = await services.ReviewService.DiscoverRepositoryAsync(url, Environment.CurrentDirectory, ct);
                var result = url != null ? await services.ReviewService.OpenAsync(url, repo, clone, ct, parseResult.GetValue(expectedSource), parseResult.GetValue(expectedTarget))
                    : await services.ReviewService.OpenLocalAsync(repo ?? Environment.CurrentDirectory,
                        new LocalReview(modes[1] ? "range" : modes[2] ? "commit" : modes[3] ? "staged" : "working-tree",
                            parseResult.GetValue(basis), parseResult.GetValue(head) ?? parseResult.GetValue(commit), parseResult.GetValue(untracked)), ct);
                var sessionFilePath = services.Store.GetSessionPath(result.Session.Id);
                CliOutput.WriteJson(new { action = result.Action, session_file_path = sessionFilePath, session = result.Session });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- session ---

    private static Command BuildSession(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var ifModifiedSince = new Option<string?>("--if-modified-since")
        {
            Description = "Only return session if updated after this ISO timestamp",
        };
        var pathOnly = new Option<bool>("--path-only")
        {
            Description = "Only output the session file path",
        };
        var sinceRevision = new Option<long?>("--since-revision")
        {
            Description = "Request unchanged, a one-revision patch, or a full session if the baseline is unavailable",
        };

        var cmd = new Command("session", "Get session info for a PR. No auth required.")
        {
            prUrl, ifModifiedSince, pathOnly, sinceRevision
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var since = parseResult.GetValue(ifModifiedSince);
            var onlyPath = parseResult.GetValue(pathOnly);

            try
            {
                var service = services.ReviewService;
                if (parseResult.GetValue(sinceRevision) is long revision)
                {
                    if (onlyPath) return CliOutput.WriteUsageError("Choose --path-only or --since-revision.");
                    var update = service.SessionSince(url, revision, since);
                    if (update != null) CliOutput.WriteJson(update);
                    else CliOutput.WriteJson(new { found = false });
                }
                else if (onlyPath)
                {
                    var path = service.SessionPath(url, since);
                    if (path != null) CliOutput.WriteJson(new { path });
                    else CliOutput.WriteJson(new { found = false });
                }
                else
                {
                    var result = service.GetSession(url, since);
                    if (result != null) CliOutput.WriteJson(result.Session);
                    else CliOutput.WriteJson(new { found = false });
                }
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- files ---

    private static Command BuildFiles(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("files", "List changed files in a PR session. No auth required.")
        {
            prUrl
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var files = services.ReviewService.GetFiles(url);
                if (files == null)
                    return CliOutput.WriteError("No session found for this PR.");
                CliOutput.WriteJson(files);
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- diff ---

    private static Command BuildDiff(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var file = new Option<string>("--file")
        {
            Description = "File path to get diff info for",
            Required = true,
        };
        var format = new Option<string?>("--format")
        {
            Description = "Output format: patch (default), raw, metadata or sides",
        };

        var since = new Option<bool>("--since-review");
        var from = new Option<int?>("--from");
        var to = new Option<int?>("--to");
        var agent = new Option<string?>("--agent");
        var cmd = new Command("diff", "Get the unified diff or a pair of immutable snapshots.")
        {
            prUrl, file, format, since, from, to, agent
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var filePath = parseResult.GetValue(file)!;
            var outputFormat = (parseResult.GetValue(format) ?? "patch").Trim().ToLowerInvariant();

            if (outputFormat is not ("patch" or "metadata" or "raw" or "sides"))
                return CliOutput.WriteUsageError("Invalid diff format. Use patch, raw, sides or metadata.");

            try
            {
                if (outputFormat == "sides")
                    CliOutput.WriteJson(await services.ReviewService.GetDiffViewAsync(url, filePath, parseResult.GetValue(since),
                        parseResult.GetValue(from), parseResult.GetValue(to), parseResult.GetValue(agent), ct));
                else if (parseResult.GetValue(from) != null || parseResult.GetValue(to) != null || parseResult.GetValue(agent) != null)
                    return CliOutput.WriteUsageError("Use --format sides for iteration or agent selection.");
                else if (parseResult.GetValue(since))
                {
                    var diff = await services.ReviewService.GetIterationDiffAsync(url, filePath, ct);
                    if (outputFormat == "raw") CliOutput.Output.Write(diff); else CliOutput.WriteJson(new { file = filePath, diff });
                }
                else if (outputFormat == "metadata")
                {
                    var result = services.ReviewService.GetFileDiff(url, filePath);
                    if (result == null)
                        return CliOutput.WriteError("File not found in session.");
                    CliOutput.WriteJson(result);
                }
                else
                {
                    var result = await services.ReviewService.GetFileDiffWithPatchAsync(url, filePath, ct);
                    if (outputFormat == "raw") CliOutput.Output.Write(result.Diff); else CliOutput.WriteJson(result);
                }
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- threads ---

    private static Command BuildThreads(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var file = new Option<string?>("--file")
        {
            Description = "Filter threads by file path",
        };

        var unresolved = new Option<bool>("--unresolved");
        var search = new Option<string?>("--search");
        var cmd = new Command("threads", "List comment threads in a PR session. No auth required.")
        {
            prUrl, file, unresolved, search
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var filePath = parseResult.GetValue(file);
            try
            {
                var threads = services.ReviewService.GetThreads(url, filePath);
                if (threads == null)
                    return CliOutput.WriteError("No session found for this PR.");
                if (parseResult.GetValue(unresolved)) threads.RemoveAll(t => t.IsDeleted || t.Status is not (ThreadStatus.Active or ThreadStatus.Pending));
                if (parseResult.GetValue(search) is string q) threads.RemoveAll(t => !t.Comments.Any(c =>
                    $"{c.Author.Name} {c.Body} {t.FilePath} {t.Status}".Contains(q, StringComparison.OrdinalIgnoreCase)));
                CliOutput.WriteJson(threads);
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- thread-status ---

    private static Command BuildThreadStatus(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadIdOpt = new Option<int>("--thread-id")
        {
            Description = "The remote thread ID to update",
            Required = true,
        };
        var statusOpt = new Option<string>("--status")
        {
            Description = "New thread status: active, fixed, wontfix, closed, bydesign, pending",
            Required = true,
        };

        var cmd = new Command("thread-status", "Update the status of a comment thread. Auth required.")
        {
            prUrl, threadIdOpt, statusOpt
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var threadId = parseResult.GetValue(threadIdOpt);
            var statusStr = parseResult.GetValue(statusOpt)!;

            var threadStatus = ParseThreadStatus(statusStr);
            if (threadStatus == null)
                return CliOutput.WriteUsageError(
                    $"Invalid thread status: '{statusStr}'. Use: active, fixed, wontfix, closed, bydesign, pending");

            try
            {
                var result = await services.ReviewService.UpdateThreadStatusAsync(url, threadId, threadStatus.Value, ct);
                CliOutput.WriteJson(new { thread_id = threadId, status = statusStr, thread = result });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- comment (subcommands: create, edit, delete, delete-all, approve, approve-all, unapprove) ---

    private static Command BuildComment(ServiceFactory services)
    {
        var cmd = new Command("comment", "Manage draft comments. No auth required.");

        cmd.Subcommands.Add(BuildCommentCreate(services));
        cmd.Subcommands.Add(BuildCommentEdit(services));
        cmd.Subcommands.Add(BuildCommentDelete(services));
        cmd.Subcommands.Add(BuildCommentDeleteAll(services));
        cmd.Subcommands.Add(BuildCommentApprove(services));
        cmd.Subcommands.Add(BuildCommentApproveAll(services));
        cmd.Subcommands.Add(BuildCommentUnapprove(services));
        cmd.Subcommands.Add(BuildCommentUpdateRemote(services));
        cmd.Subcommands.Add(BuildCommentDeleteRemote(services));

        return cmd;
    }

    private static Command BuildCommentCreate(ServiceFactory services)
    {
        var expectedCommit = new Option<string?>("--expected-commit");
        var baseIteration = new Option<int?>("--base-iteration");
        var side = new Option<string?>("--side");
        var severity = new Option<string?>("--severity");
        var category = new Option<string?>("--category");
        var confidence = new Option<double?>("--confidence");
        var blocking = new Option<bool>("--blocking");
        var prUrl = PrUrlOption();
        var filePath = new Option<string?>("--file") { Description = "File path for the comment" };
        var lineStart = new Option<int?>("--line-start") { Description = "Starting line number" };
        var lineEnd = new Option<int?>("--line-end") { Description = "Ending line number (for range comments)" };
        var colStart = new Option<int?>("--col-start") { Description = "Starting column" };
        var colEnd = new Option<int?>("--col-end") { Description = "Ending column" };
        var body = new Option<string?>("--body") { Description = "Comment body text" };
        var bodyStdin = new Option<bool>("--body-stdin") { Description = "Read comment body from stdin" };
        var author = new Option<string?>("--author") { Description = "Author type: 'user' or 'ai' (default: user)" };
        var authorName = new Option<string?>("--author-name") { Description = "Display name for the comment author (e.g. 'SecurityReviewer')" };
        var threadId = new Option<int?>("--thread-id") { Description = "Reply to existing thread (thread ID)" };
        var parentCommentId = new Option<int?>("--parent-comment-id") { Description = "Parent comment ID for nested replies" };

        var operationId = new Option<string?>("--client-operation-id");
        var cmd = new Command("create", "Create a new draft comment")
        {
            prUrl, filePath, lineStart, lineEnd, colStart, colEnd, operationId,
            body, bodyStdin, author, authorName, threadId, parentCommentId, side, severity, category, confidence, blocking, expectedCommit, baseIteration
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var useStdin = parseResult.GetValue(bodyStdin);

            var commentBody = parseResult.GetValue(body);
            if (useStdin)
            {
                commentBody = CliOutput.Input.ReadToEnd().TrimEnd();
            }

            var authorStr = parseResult.GetValue(author);
            DraftAuthor? draftAuthor = authorStr?.ToLowerInvariant() switch
            {
                "ai" => DraftAuthor.Ai,
                "user" => DraftAuthor.User,
                null => null,
                _ => DraftAuthor.User,
            };

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var (id, operation) = services.SessionService.CreateDraft(sessionId, new CreateDraftOperationRequest
                {
                    ClientOperationId = parseResult.GetValue(operationId),
                    FilePath = parseResult.GetValue(filePath),
                    Side = parseResult.GetValue(side) ?? "right",
                    BaseIteration = parseResult.GetValue(baseIteration),
                    ExpectedCommit = parseResult.GetValue(expectedCommit),
                    Finding = parseResult.GetValue(severity) != null || parseResult.GetValue(blocking) || parseResult.GetValue(category) != null
                        ? new Finding(parseResult.GetValue(severity) ?? "info", parseResult.GetValue(category) ?? "general",
                            parseResult.GetValue(confidence), parseResult.GetValue(blocking), commentBody?.Contains("```suggestion") == true) : null,
                    LineStart = parseResult.GetValue(lineStart),
                    LineEnd = parseResult.GetValue(lineEnd),
                    ColStart = parseResult.GetValue(colStart),
                    ColEnd = parseResult.GetValue(colEnd),
                    Body = commentBody,
                    Author = draftAuthor,
                    AuthorName = parseResult.GetValue(authorName),
                    ThreadId = parseResult.GetValue(threadId),
                    ParentCommentId = parseResult.GetValue(parentCommentId),
                });

                CliOutput.WriteJson(new { id, operation });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentEdit(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var draftId = new Option<string>("--draft-id") { Description = "Draft comment ID", Required = true };
        var body = new Option<string?>("--body") { Description = "New comment body text" };
        var bodyStdin = new Option<bool>("--body-stdin") { Description = "Read new body from stdin" };

        var revision = new Option<long?>("--revision");
        var cmd = new Command("edit", "Edit an existing draft comment's body")
        {
            prUrl, draftId, body, bodyStdin, revision
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(draftId)!;
            var useStdin = parseResult.GetValue(bodyStdin);

            var newBody = parseResult.GetValue(body);
            if (useStdin)
            {
                newBody = CliOutput.Input.ReadToEnd().TrimEnd();
            }

            if (newBody == null)
                return CliOutput.WriteUsageError("Provide --body or --body-stdin");

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var operation = services.SessionService.EditDraft(sessionId, id, newBody, expectedRevision: parseResult.GetValue(revision));
                CliOutput.WriteJson(new { id, operation });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentDelete(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var draftId = new Option<string>("--draft-id") { Description = "Draft comment ID", Required = true };

        var revision = new Option<long?>("--revision");
        var cmd = new Command("delete", "Delete a draft comment")
        {
            prUrl, draftId, revision
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(draftId)!;

            try
            {
                var sessionId = ResolveSessionId(services, url);
                services.SessionService.DeleteDraft(sessionId, id, expectedRevision: parseResult.GetValue(revision));
                CliOutput.WriteJson(new { deleted = true, id });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentApprove(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var draftId = new Option<string>("--draft-id") { Description = "Draft comment ID", Required = true };

        var revision = new Option<long?>("--revision");
        var cmd = new Command("approve", "Approve a draft comment (draft -> pending)")
        {
            prUrl, draftId, revision
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(draftId)!;

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var operation = services.SessionService.ApproveDraft(sessionId, id, parseResult.GetValue(revision));
                CliOutput.WriteJson(new { id, operation });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentApproveAll(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var revision = new Option<long?>("--revision");
        var file = new Option<string?>("--file") { Description = "Only approve comments/replies on this file" };

        var cmd = new Command("approve-all", "Approve all current draft operations except outdated ones")
        {
            prUrl, revision, file
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var count = services.SessionService.ApproveAllDrafts(sessionId, parseResult.GetValue(revision), parseResult.GetValue(file));
                CliOutput.WriteJson(new { approved = count });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentDeleteAll(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var revision = new Option<long?>("--revision");
        var authorOpt = new Option<string?>("--author")
        {
            Description = "Filter by author: 'ai' or 'user'. Omit to delete all.",
        };

        var cmd = new Command("delete-all", "Delete all draft comments in 'draft' status. Optionally filter by author.")
        {
            prUrl, authorOpt, revision
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var authorStr = parseResult.GetValue(authorOpt);

            DraftAuthor? authorFilter = authorStr?.ToLowerInvariant() switch
            {
                "ai" => DraftAuthor.Ai,
                "user" => DraftAuthor.User,
                null => null,
                _ => throw new ArgumentException("Use --author ai or user."),
            };

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var count = services.SessionService.DeleteAllDrafts(sessionId, authorFilter, parseResult.GetValue(revision));
                CliOutput.WriteJson(new { deleted = count, author_filter = authorStr });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentUnapprove(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var draftId = new Option<string>("--draft-id") { Description = "Draft comment ID", Required = true };

        var revision = new Option<long?>("--revision");
        var cmd = new Command("unapprove", "Unapprove a draft comment (pending -> draft)")
        {
            prUrl, draftId, revision
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(draftId)!;

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var operation = services.SessionService.UnapproveDraft(sessionId, id, parseResult.GetValue(revision));
                CliOutput.WriteJson(new { id, operation });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentUpdateRemote(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadIdOpt = new Option<int>("--thread-id") { Description = "Remote thread ID", Required = true };
        var commentIdOpt = new Option<int>("--comment-id") { Description = "Remote comment ID", Required = true };
        var body = new Option<string?>("--body") { Description = "New comment body text" };
        var bodyStdin = new Option<bool>("--body-stdin") { Description = "Read new body from stdin" };

        var cmd = new Command("update-remote", "Update a published comment on the remote provider. Auth required.")
        {
            prUrl, threadIdOpt, commentIdOpt, body, bodyStdin
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var threadId = parseResult.GetValue(threadIdOpt);
            var commentId = parseResult.GetValue(commentIdOpt);
            var useStdin = parseResult.GetValue(bodyStdin);

            var newBody = parseResult.GetValue(body);
            if (useStdin)
            {
                newBody = CliOutput.Input.ReadToEnd().TrimEnd();
            }

            if (newBody == null)
                return CliOutput.WriteUsageError("Provide --body or --body-stdin");

            try
            {
                var result = await services.ReviewService.UpdateRemoteCommentAsync(url, threadId, commentId, newBody, ct);
                CliOutput.WriteJson(new { updated = true, thread_id = threadId, comment_id = commentId, comment = result });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildCommentDeleteRemote(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadIdOpt = new Option<int>("--thread-id") { Description = "Remote thread ID", Required = true };
        var commentIdOpt = new Option<int>("--comment-id") { Description = "Remote comment ID", Required = true };

        var cmd = new Command("delete-remote", "Delete a published comment from the remote provider. Auth required.")
        {
            prUrl, threadIdOpt, commentIdOpt
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var threadId = parseResult.GetValue(threadIdOpt);
            var commentId = parseResult.GetValue(commentIdOpt);

            try
            {
                await services.ReviewService.DeleteRemoteCommentAsync(url, threadId, commentId, ct);
                CliOutput.WriteJson(new { deleted = true, thread_id = threadId, comment_id = commentId });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- reply ---

    private static Command BuildReply(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadIdOpt = new Option<int>("--thread-id") { Description = "Remote thread ID to reply to", Required = true };
        var body = new Option<string?>("--body") { Description = "Reply body text" };
        var bodyStdin = new Option<bool>("--body-stdin") { Description = "Read reply body from stdin" };
        var author = new Option<string?>("--author") { Description = "Author type: 'user' or 'ai' (default: user)" };
        var authorName = new Option<string?>("--author-name") { Description = "Display name for the comment author (e.g. 'SecurityReviewer')" };

        var operationId = new Option<string?>("--client-operation-id");
        var cmd = new Command("reply", "Create a reply draft to an existing thread. No auth required.")
        {
            prUrl, threadIdOpt, body, bodyStdin, author, authorName, operationId
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var tid = parseResult.GetValue(threadIdOpt);
            var useStdin = parseResult.GetValue(bodyStdin);

            var replyBody = parseResult.GetValue(body);
            if (useStdin)
            {
                replyBody = CliOutput.Input.ReadToEnd().TrimEnd();
            }

            var authorStr = parseResult.GetValue(author);
            DraftAuthor? draftAuthor = authorStr?.ToLowerInvariant() switch
            {
                "ai" => DraftAuthor.Ai,
                "user" => DraftAuthor.User,
                null => null,
                _ => DraftAuthor.User,
            };

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var (id, operation) = services.SessionService.CreateDraftReply(sessionId, new CreateDraftOperationRequest
                {
                    ClientOperationId = parseResult.GetValue(operationId),
                    Body = replyBody,
                    ThreadId = tid,
                    Author = draftAuthor,
                    AuthorName = parseResult.GetValue(authorName),
                });

                CliOutput.WriteJson(new { id, operation });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- submit ---

    private static Command BuildSubmit(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var preview = new Option<bool>("--dry-run");
        var ids = new Option<string?>("--ids") { Description = "Comma-separated operation IDs" };
        var revision = new Option<long?>("--revision");
        var cmd = new Command("submit", "Submit approved operations to the remote provider.")
        {
            prUrl, preview, ids, revision
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var selected = parseResult.GetValue(ids)?.Split(',', StringSplitOptions.TrimEntries).ToHashSet();
                if (parseResult.GetValue(preview))
                {
                    CliOutput.WriteJson(services.ReviewService.PreviewSubmit(url, selected));
                    return 0;
                }
                var result = await services.ReviewService.SubmitAsync(url, ct, selected, parseResult.GetValue(revision));
                CliOutput.WriteJson(result);
                return result.Failed > 0 ? 1 : 0;
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
        });

        return cmd;
    }

    // --- vote ---

    private static Command BuildVote(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var value = new Option<string>("--value")
        {
            Description = "Vote value: approve, approve-with-suggestions, no-vote, wait-for-author, reject",
            Required = true,
        };

        var cmd = new Command("vote", "Set your review vote on the PR. Auth required.")
        {
            prUrl, value
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var voteStr = parseResult.GetValue(value)!;

            var voteValue = ParseVoteValue(voteStr);
            if (voteValue == null)
                return CliOutput.WriteUsageError(
                    $"Invalid vote value: '{voteStr}'. Use: approve, approve-with-suggestions, no-vote, wait-for-author, reject");

            try
            {
                await services.ReviewService.VoteAsync(url, voteValue.Value, ct);
                CliOutput.WriteJson(new { voted = true, vote = voteStr });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- sync ---

    private static Command BuildSync(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var freshness = new Option<string?>("--freshness") { Description = "cached, prefer-cached, refresh or force-refresh" };
        var age = new Option<int?>("--max-age") { Description = "Maximum age in seconds when preferring cached discussions" };
        var cmd = new Command("sync", "Sync threads from the remote provider. Auth required except for cached reads.")
        {
            prUrl, freshness, age
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var result = await services.ReviewService.SyncAsync(url, ct, Core.Store.ReadOptions.Parse(parseResult.GetValue(freshness), parseResult.GetValue(age)));
                CliOutput.WriteJson(new
                {
                    synced = true,
                    result.Cached,
                    result.ObservedAt,
                    result.Warning,
                    thread_count = result.ThreadCount,
                    iteration_check = result.IterationCheck,
                    silent_priming = result.Deltas == null,
                    deltas = result.Deltas == null ? null : new
                    {
                        reply_to_ai = result.Deltas.ReplyToAi.Count,
                        reply_to_human = result.Deltas.ReplyToHuman.Count,
                        reply_in_others_thread = result.Deltas.ReplyInOthersThread.Count,
                        new_thread_others = result.Deltas.NewThreadOthers.Count,
                    },
                });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- refresh ---

    private static Command BuildRefresh(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("refresh", "Refresh the session from the remote provider. Re-fetches PR metadata, files, and threads. Auth required.")
        {
            prUrl
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var session = await services.ReviewService.RefreshAsync(url, ct);
                var sessionFilePath = services.Store.GetSessionPath(session.Id);
                CliOutput.WriteJson(new { session_file_path = sessionFilePath, session });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- close ---

    private static Command BuildClose(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("close", "Close a review session. Cleans up git worktree if configured. No auth required.")
        {
            prUrl
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var artifacts = await services.ReviewService.CloseWithArtifactsAsync(url, ct);
                CliOutput.WriteJson(new { closed = true, artifacts });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- sessions (subcommands: list, delete, clean) ---

    private static Command BuildSessions(ServiceFactory services)
    {
        var cmd = new Command("sessions", "Manage saved sessions");

        cmd.Subcommands.Add(BuildSessionsList(services));
        cmd.Subcommands.Add(BuildSessionsDelete(services));
        cmd.Subcommands.Add(BuildSessionsClean(services));
        AddPrune(cmd, services);

        return cmd;
    }

    private static Command BuildSessionsList(ServiceFactory services)
    {
        var cmd = new Command("list", "List all saved sessions");

        cmd.SetAction(_ =>
        {
            var summaries = services.Store.List();
            CliOutput.WriteJson(summaries);
            return 0;
        });

        return cmd;
    }

    private static Command BuildSessionsDelete(ServiceFactory services)
    {
        var sessionId = new Option<string>("--session-id")
        {
            Description = "Session ID to delete",
            Required = true,
        };

        var cmd = new Command("delete", "Delete a specific session")
        {
            sessionId
        };

        cmd.SetAction(parseResult =>
        {
            var id = parseResult.GetValue(sessionId)!;
            using var gate = services.Store.AcquireLock(id);
            var deleted = services.Store.Delete(id);
            CliOutput.WriteJson(new { deleted, session_id = id });
            return 0;
        });

        return cmd;
    }

    private static Command BuildSessionsClean(ServiceFactory services)
    {
        var cmd = new Command("clean", "Delete all saved sessions");

        cmd.SetAction(_ =>
        {
            var count = services.Store.Clean();
            CliOutput.WriteJson(new { cleaned = count });
            return 0;
        });

        return cmd;
    }

    // --- config ---

    private static Command BuildConfig(ServiceFactory services)
    {
        var pathOnly = new Option<bool>("--path-only")
        {
            Description = "Only output the config file path",
        };

        var cmd = new Command("config", "Show configuration. No auth required.")
        {
            pathOnly
        };

        cmd.SetAction(parseResult =>
        {
            var onlyPath = parseResult.GetValue(pathOnly);
            if (onlyPath)
            {
                CliOutput.WriteJson(new { path = ConfigLoader.GetConfigFilePath() });
            }
            else
            {
                CliOutput.WriteJson(services.Config);
            }
            return 0;
        });

        return cmd;
    }

    // --- mark-reviewed ---

    private static Command BuildMarkReviewed(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var file = new Option<string>("--file")
        {
            Description = "File path to mark as reviewed",
            Required = true,
        };

        var cmd = new Command("mark-reviewed", "Mark a file as reviewed in the current iteration. No auth required.")
        {
            prUrl, file
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var filePath = parseResult.GetValue(file)!;
            try
            {
                var review = services.ReviewService.MarkFileReviewed(url, filePath);
                CliOutput.WriteJson(new { marked = true, file = filePath, review });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- unmark-reviewed ---

    private static Command BuildUnmarkReviewed(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var file = new Option<string>("--file")
        {
            Description = "File path to unmark as reviewed",
            Required = true,
        };

        var cmd = new Command("unmark-reviewed", "Remove the reviewed mark from a file. No auth required.")
        {
            prUrl, file
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var filePath = parseResult.GetValue(file)!;
            try
            {
                var review = services.ReviewService.UnmarkFileReviewed(url, filePath);
                CliOutput.WriteJson(new { unmarked = true, file = filePath, review });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- mark-all-reviewed ---

    private static Command BuildMarkAllReviewed(ServiceFactory services)
    {
        var prUrl = PrUrlOption();

        var cmd = new Command("mark-all-reviewed", "Mark all changed files as reviewed. No auth required.")
        {
            prUrl
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var review = services.ReviewService.MarkAllFilesReviewed(url);
                CliOutput.WriteJson(new { marked_all = true, review });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- check-iteration ---

    private static Command BuildCheckIteration(ServiceFactory services)
    {
        var prUrl = PrUrlOption();

        var cmd = new Command("check-iteration", "Check for new iterations from the remote. Auth required.")
        {
            prUrl
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var result = await services.ReviewService.CheckIterationAsync(url, ct);
                CliOutput.WriteJson(result);
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- iteration-diff ---

    private static Command BuildIterationDiff(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var file = new Option<string>("--file")
        {
            Description = "File path to get iteration diff for",
            Required = true,
        };

        var cmd = new Command("iteration-diff", "Get diff between iterations for a file. No auth required.")
        {
            prUrl, file
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var filePath = parseResult.GetValue(file)!;
            try
            {
                var diff = await services.ReviewService.GetIterationDiffAsync(url, filePath, ct);
                CliOutput.WriteJson(new { file = filePath, diff });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- working-dir ---

    private static Command BuildWorkingDir(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("working-dir", "Get the filesystem path to the working directory for a PR review. No auth required.")
        {
            prUrl
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var result = services.ReviewService.GetSession(url);
                if (result == null)
                    return CliOutput.WriteError("No session found for this PR.");

                var session = result.Session;
                var workingDir = session.Git.WorktreePath ?? session.Git.RepoPath;

                if (string.IsNullOrEmpty(workingDir))
                    return CliOutput.WriteError("No local git repository available for this session.");

                CliOutput.WriteJson(new
                {
                    path = workingDir,
                    strategy = session.Git.Strategy.ToString(),
                    repo_path = session.Git.RepoPath,
                });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- read-file ---

    private static Command BuildReadFile(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var file = new Option<string>("--file")
        {
            Description = "Relative file path within the repository",
            Required = true,
        };
        var offset = new Option<int?>("--offset")
        {
            Description = "Line number to start reading from (1-indexed, default: 1)",
        };
        var limit = new Option<int?>("--limit")
        {
            Description = "Maximum number of lines to return (default: all)",
        };

        var cmd = new Command("read-file", "Read a file at the pinned revision. Uses remote content when no checkout is available.")
        {
            prUrl, file, offset, limit
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var filePath = parseResult.GetValue(file)!;
            var lineOffset = parseResult.GetValue(offset);
            var lineLimit = parseResult.GetValue(limit);

            try
            {
                var readResult = await services.ReviewService.ReadSnapshotAsync(url, filePath, lineOffset ?? 1, lineLimit, ct);

                if (readResult.IsError)
                    return CliOutput.WriteError(readResult.ErrorMessage!);

                CliOutput.WriteJson(new
                {
                    path = readResult.Path,
                    content = readResult.Content,
                    total_lines = readResult.TotalLines,
                    offset = readResult.Offset,
                    limit = readResult.Limit,
                });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- file-content ---

    private static Command BuildFileContent(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var file = new Option<string>("--file")
        {
            Description = "Relative file path within the repository",
            Required = true,
        };
        var branch = new Option<string>("--branch")
        {
            Description = "Branch to read from (e.g. 'main', 'feature/xyz'). Uses the target branch by default.",
            Required = true,
        };

        var cmd = new Command("file-content", "Read the content of a file at a specific branch from the remote provider. Auth required.")
        {
            prUrl, file, branch
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var filePath = parseResult.GetValue(file)!;
            var branchName = parseResult.GetValue(branch)!;

            try
            {
                var content = await services.ReviewService.GetFileContentAsync(url, filePath, branchName, ct);
                CliOutput.WriteJson(new { file = filePath, branch = branchName, content });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- update-description ---

    private static Command BuildUpdateDescription(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var body = new Option<string?>("--body") { Description = "New PR description body text" };
        var bodyStdin = new Option<bool>("--body-stdin") { Description = "Read description body from stdin" };

        var cmd = new Command("update-description", "Update the PR description on the remote provider. Auth required.")
        {
            prUrl, body, bodyStdin
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var useStdin = parseResult.GetValue(bodyStdin);

            var newBody = parseResult.GetValue(body);
            if (useStdin)
            {
                newBody = CliOutput.Input.ReadToEnd().TrimEnd();
            }

            if (newBody == null)
                return CliOutput.WriteUsageError("Provide --body or --body-stdin");

            try
            {
                await services.ReviewService.UpdateDescriptionAsync(url, newBody, ct);
                CliOutput.WriteJson(new { updated = true });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // --- Helpers ---

    /// <summary>
    /// Resolve a PR URL to a session ID.
    /// </summary>
    private static string ResolveSessionId(ServiceFactory services, string prUrl)
    {
        var parsed = UrlParser.Parse(prUrl)
            ?? throw new ReviewServiceException($"Could not parse PR URL: {prUrl}");

        return Core.Models.ReviewSession.ComputeId(
            parsed.ProviderType,
            parsed.Organization,
            parsed.Project,
            parsed.Repository,
            parsed.PrId);
    }

    private static VoteValue? ParseVoteValue(string value)
    {
        return value.ToLowerInvariant() switch
        {
            "approve" or "approved" => VoteValue.Approve,
            "approve-with-suggestions" or "approved-with-suggestions" => VoteValue.ApproveWithSuggestions,
            "no-vote" or "novote" or "none" or "reset" => VoteValue.NoVote,
            "wait-for-author" or "wait" => VoteValue.WaitForAuthor,
            "reject" or "rejected" => VoteValue.Reject,
            _ => null,
        };
    }

    private static ThreadStatus? ParseThreadStatus(string value)
    {
        return value.ToLowerInvariant() switch
        {
            "active" => ThreadStatus.Active,
            "fixed" or "resolved" => ThreadStatus.Fixed,
            "wontfix" or "wont-fix" or "won't fix" => ThreadStatus.WontFix,
            "closed" => ThreadStatus.Closed,
            "bydesign" or "by-design" => ThreadStatus.ByDesign,
            "pending" => ThreadStatus.Pending,
            _ => null,
        };
    }

    private static CommentReaction? ParseCommentReaction(string value)
    {
        return value.ToLowerInvariant() switch
        {
            "like" => CommentReaction.Like,
            "unlike" => CommentReaction.Unlike,
            _ => null,
        };
    }

    private static DraftAuthor? ParseDraftAuthor(string? value, DraftAuthor? defaultValue = null)
    {
        return value?.ToLowerInvariant() switch
        {
            "ai" => DraftAuthor.Ai,
            "user" => DraftAuthor.User,
            null => defaultValue,
            _ => defaultValue,
        };
    }

    // =========================================================================
    // action commands
    // =========================================================================

    private static Command BuildAction(ServiceFactory services)
    {
        var cmd = new Command("action", "Manage non-comment draft operations. Draft operations require approval before submit applies them remotely.");

        cmd.Subcommands.Add(BuildActionCreateThreadStatus(services));
        cmd.Subcommands.Add(BuildActionCreateReaction(services));
        cmd.Subcommands.Add(BuildActionList(services));
        cmd.Subcommands.Add(BuildActionApprove(services));
        cmd.Subcommands.Add(BuildActionUnapprove(services));
        cmd.Subcommands.Add(BuildActionDelete(services));

        return cmd;
    }

    private static Command BuildActionCreateThreadStatus(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadId = new Option<int>("--thread-id") { Description = "Remote thread ID", Required = true };
        var status = new Option<string>("--status") { Description = "Target status: active, fixed, wontfix, closed, bydesign, pending", Required = true };
        var note = new Option<string?>("--note") { Description = "Optional rationale shown to the user" };
        var author = new Option<string?>("--author") { Description = "Author type: user or ai" };
        var authorName = new Option<string?>("--author-name") { Description = "Display name for the operation author" };

        var operationId = new Option<string?>("--client-operation-id");
        var cmd = new Command("create-thread-status", "Create a draft operation to change a thread status")
        {
            prUrl, threadId, status, note, author, authorName, operationId
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var targetStatus = ParseThreadStatus(parseResult.GetValue(status)!);
            if (targetStatus == null)
                return CliOutput.WriteUsageError("Invalid thread status. Use: active, fixed, wontfix, closed, bydesign, pending");

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var (id, operation) = services.SessionService.CreateDraftThreadStatusChange(sessionId, new CreateDraftOperationRequest
                {
                    ClientOperationId = parseResult.GetValue(operationId),
                    ThreadId = parseResult.GetValue(threadId),
                    ToThreadStatus = targetStatus,
                    Note = parseResult.GetValue(note),
                    Author = ParseDraftAuthor(parseResult.GetValue(author), DraftAuthor.User),
                    AuthorName = parseResult.GetValue(authorName),
                });
                CliOutput.WriteJson(new { id, operation, note = "Draft operation created. The user must approve it before submit applies it remotely." });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildActionCreateReaction(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadId = new Option<int>("--thread-id") { Description = "Remote thread ID", Required = true };
        var commentId = new Option<int>("--comment-id") { Description = "Remote comment ID", Required = true };
        var reaction = new Option<string>("--reaction") { Description = "Reaction to apply: like or unlike", Required = true };
        var note = new Option<string?>("--note") { Description = "Optional rationale shown to the user" };
        var author = new Option<string?>("--author") { Description = "Author type: user or ai" };
        var authorName = new Option<string?>("--author-name") { Description = "Display name for the operation author" };

        var operationId = new Option<string?>("--client-operation-id");
        var cmd = new Command("create-reaction", "Create a draft operation to react to a thread comment")
        {
            prUrl, threadId, commentId, reaction, note, author, authorName, operationId
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var parsedReaction = ParseCommentReaction(parseResult.GetValue(reaction)!);
            if (parsedReaction == null)
                return CliOutput.WriteUsageError("Invalid reaction. Use: like or unlike");

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var (id, operation) = services.SessionService.CreateDraftCommentReaction(sessionId, new CreateDraftOperationRequest
                {
                    ClientOperationId = parseResult.GetValue(operationId),
                    ThreadId = parseResult.GetValue(threadId),
                    CommentId = parseResult.GetValue(commentId),
                    Reaction = parsedReaction,
                    Note = parseResult.GetValue(note),
                    Author = ParseDraftAuthor(parseResult.GetValue(author), DraftAuthor.User),
                    AuthorName = parseResult.GetValue(authorName),
                });
                CliOutput.WriteJson(new { id, operation, note = "Draft operation created. The user must approve it before submit applies it remotely." });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildActionList(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("list", "List non-comment draft operations") { prUrl };

        cmd.SetAction(parseResult =>
        {
            try
            {
                var sessionId = ResolveSessionId(services, parseResult.GetValue(prUrl)!);
                var operations = services.SessionService.GetDraftActions(sessionId)
                    .Select(kvp => new { id = kvp.Key, operation = kvp.Value })
                    .ToList();
                CliOutput.WriteJson(operations);
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildActionApprove(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var actionId = new Option<string>("--action-id") { Description = "Draft operation UUID", Required = true };
        var cmd = new Command("approve", "Approve a draft operation (draft -> pending)") { prUrl, actionId };

        cmd.SetAction(parseResult =>
        {
            try
            {
                var id = parseResult.GetValue(actionId)!;
                var sessionId = ResolveSessionId(services, parseResult.GetValue(prUrl)!);
                var operation = services.SessionService.ApproveDraftAction(sessionId, id);
                CliOutput.WriteJson(new { id, operation });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildActionUnapprove(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var actionId = new Option<string>("--action-id") { Description = "Draft operation UUID", Required = true };
        var cmd = new Command("unapprove", "Unapprove a draft operation (pending -> draft)") { prUrl, actionId };

        cmd.SetAction(parseResult =>
        {
            try
            {
                var id = parseResult.GetValue(actionId)!;
                var sessionId = ResolveSessionId(services, parseResult.GetValue(prUrl)!);
                var operation = services.SessionService.UnapproveDraftAction(sessionId, id);
                CliOutput.WriteJson(new { id, operation });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildActionDelete(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var actionId = new Option<string>("--action-id") { Description = "Draft operation UUID", Required = true };
        var cmd = new Command("delete", "Delete a draft operation") { prUrl, actionId };

        cmd.SetAction(parseResult =>
        {
            try
            {
                var id = parseResult.GetValue(actionId)!;
                var sessionId = ResolveSessionId(services, parseResult.GetValue(prUrl)!);
                services.SessionService.DeleteDraftAction(sessionId, id);
                CliOutput.WriteJson(new { deleted = true, id });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // =========================================================================
    // fix-worktree commands
    // =========================================================================

    private static Command BuildFixWorktree(ServiceFactory services)
    {
        var cmd = new Command("fix-worktree", "Manage the fix worktree for AI agents to make code changes in response to PR comments.");

        cmd.Subcommands.Add(BuildFixWorktreePrepare(services));
        cmd.Subcommands.Add(BuildFixWorktreeCleanup(services));
        cmd.Subcommands.Add(BuildFixWorktreePath(services));
        cmd.Subcommands.Add(BuildFixWorktreeCreateBranch(services));

        return cmd;
    }

    private static Command BuildFixWorktreePrepare(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("prepare", "Create a fix worktree for AI agents to work in. Idempotent — returns existing worktree if already created.")
        {
            prUrl
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var result = await services.FixWorktreeService.PrepareAsync(sessionId, ct);
                CliOutput.WriteJson(new
                {
                    worktree_path = result.WorktreePath,
                    base_branch = result.BaseBranch,
                    created = result.Created,
                });
            }
            catch (FixWorktreeServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildFixWorktreeCleanup(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("cleanup", "Remove the fix worktree and clean up all fix branches.")
        {
            prUrl
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                await services.FixWorktreeService.CleanupAsync(sessionId, ct);
                CliOutput.WriteJson(new { cleaned = true });
            }
            catch (FixWorktreeServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildFixWorktreePath(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("path", "Get the fix worktree path for a PR. No auth required.")
        {
            prUrl
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var path = services.FixWorktreeService.GetWorktreePath(sessionId);

                if (path == null)
                    return CliOutput.WriteError("No fix worktree exists for this session. Run 'fix-worktree prepare' first.");

                CliOutput.WriteJson(new { path });
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildFixWorktreeCreateBranch(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadIdOpt = new Option<int>("--thread-id")
        {
            Description = "The thread ID to create a fix branch for",
            Required = true,
        };

        var cmd = new Command("create-branch", "Create a fix branch in the worktree for a specific comment thread.")
        {
            prUrl, threadIdOpt
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var threadId = parseResult.GetValue(threadIdOpt);
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var branchName = await services.FixWorktreeService.CreateFixBranchAsync(sessionId, threadId, ct);
                var worktreePath = services.FixWorktreeService.GetWorktreePath(sessionId);
                CliOutput.WriteJson(new
                {
                    branch = branchName,
                    worktree_path = worktreePath,
                    thread_id = threadId,
                });
            }
            catch (FixWorktreeServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // =========================================================================
    // proposal commands
    // =========================================================================

    private static Command BuildProposal(ServiceFactory services)
    {
        var cmd = new Command("proposal", "Manage proposed code fixes from AI agents.");

        cmd.Subcommands.Add(BuildProposalCreate(services));
        cmd.Subcommands.Add(BuildProposalList(services));
        cmd.Subcommands.Add(BuildProposalDiff(services));
        cmd.Subcommands.Add(BuildProposalApprove(services));
        cmd.Subcommands.Add(BuildProposalApproveAll(services));
        cmd.Subcommands.Add(BuildProposalApply(services));
        cmd.Subcommands.Add(BuildProposalApplyAll(services));
        cmd.Subcommands.Add(BuildProposalReject(services));
        cmd.Subcommands.Add(BuildProposalDelete(services));
        AddProposalActions(cmd, services);

        return cmd;
    }

    private static Command BuildProposalCreate(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadIdOpt = new Option<int>("--thread-id")
        {
            Description = "The remote thread ID this proposal responds to",
            Required = true,
        };
        var branchOpt = new Option<string>("--branch")
        {
            Description = "Name of the fix branch holding the changes",
            Required = true,
        };
        var descriptionOpt = new Option<string?>("--description")
        {
            Description = "Description of what the fix does",
        };
        var descriptionStdin = new Option<bool>("--description-stdin")
        {
            Description = "Read description from stdin",
        };
        var filesOpt = new Option<string?>("--files")
        {
            Description = "Comma-separated list of changed file paths",
        };
        var author = new Option<string?>("--author")
        {
            Description = "Author type: 'user' or 'ai' (default: ai)",
        };
        var authorName = new Option<string?>("--author-name")
        {
            Description = "Display name for the agent that created this proposal",
        };
        var replyDraftId = new Option<string?>("--reply-draft-id")
        {
            Description = "UUID of a linked reply draft to auto-approve on proposal approval",
        };

        var cmd = new Command("create", "Register a proposed code fix. The AI agent should have already committed changes to the fix branch.")
        {
            prUrl, threadIdOpt, branchOpt, descriptionOpt, descriptionStdin,
            filesOpt, author, authorName, replyDraftId
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var useStdin = parseResult.GetValue(descriptionStdin);

            var desc = parseResult.GetValue(descriptionOpt);
            if (useStdin)
            {
                desc = CliOutput.Input.ReadToEnd().TrimEnd();
            }

            if (string.IsNullOrWhiteSpace(desc))
                return CliOutput.WriteUsageError("Provide --description or --description-stdin");

            var authorStr = parseResult.GetValue(author);
            DraftAuthor? draftAuthor = authorStr?.ToLowerInvariant() switch
            {
                "ai" => DraftAuthor.Ai,
                "user" => DraftAuthor.User,
                null => null,
                _ => DraftAuthor.Ai,
            };

            var filesStr = parseResult.GetValue(filesOpt);
            var filesList = filesStr?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            try
            {
                var sessionId = ResolveSessionId(services, url);
                var (id, proposal) = services.ProposalService.CreateProposal(sessionId, new CreateProposalRequest
                {
                    ThreadId = parseResult.GetValue(threadIdOpt),
                    BranchName = parseResult.GetValue(branchOpt)!,
                    Description = desc!,
                    FilesChanged = filesList,
                    Author = draftAuthor,
                    AuthorName = parseResult.GetValue(authorName),
                    ReplyDraftId = parseResult.GetValue(replyDraftId),
                });

                CliOutput.WriteJson(new { id, proposal });
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildProposalList(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("list", "List all proposals and their statuses.")
        {
            prUrl
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var proposals = services.ProposalService.GetProposals(sessionId);
                var counts = services.ProposalService.GetProposalCounts(sessionId);

                CliOutput.WriteJson(new
                {
                    counts,
                    proposals = proposals.Select(kvp => new
                    {
                        id = kvp.Key,
                        proposal = kvp.Value,
                    }),
                });
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildProposalDiff(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var proposalId = new Option<string>("--proposal-id")
        {
            Description = "The proposal UUID to get the diff for",
            Required = true,
        };

        var cmd = new Command("diff", "View the code diff for a proposed fix.")
        {
            prUrl, proposalId
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(proposalId)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var diff = await services.ProposalService.GetProposalDiffAsync(sessionId, id, ct);
                var proposal = services.ProposalService.GetProposal(sessionId, id);

                CliOutput.WriteJson(new
                {
                    proposal_id = id,
                    tip_commit = proposal?.Proposal.TipCommit,
                    description = proposal?.Proposal.Description,
                    branch = proposal?.Proposal.BranchName,
                    status = proposal?.Proposal.Status.ToString(),
                    diff,
                });
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (FixWorktreeServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildProposalApprove(ServiceFactory services)
    {
        var tip = new Option<string?>("--tip");
        var prUrl = PrUrlOption();
        var proposalId = new Option<string>("--proposal-id")
        {
            Description = "The proposal UUID to approve",
            Required = true,
        };

        var cmd = new Command("approve", "Approve a proposed fix (draft -> approved). Linked reply drafts are auto-approved.")
        {
            prUrl, proposalId, tip
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(proposalId)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var proposal = services.ProposalService.ApproveProposal(sessionId, id, parseResult.GetValue(tip));
                CliOutput.WriteJson(new { id, proposal });
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildProposalApproveAll(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("approve-all", "Approve all draft proposals at once. Linked reply drafts are auto-approved.")
        {
            prUrl
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var count = services.ProposalService.ApproveAllProposals(sessionId);
                CliOutput.WriteJson(new { approved = count });
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildProposalApplyAll(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var pushOpt = new Option<bool>("--push")
        {
            Description = "Push the changes to the remote after applying all proposals",
        };

        var cmd = new Command("apply-all", "Cherry-pick all approved proposals onto the isolated integration branch.")
        {
            prUrl, pushOpt
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var push = parseResult.GetValue(pushOpt);
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var result = await services.ProposalService.ApplyAllProposalsAsync(sessionId, push, ct);
                CliOutput.WriteJson(new
                {
                    applied = result.Applied.Count,
                    failed = result.Failed.Count,
                    applied_ids = result.Applied,
                    failures = result.Failed,
                    pushed = push && result.Applied.Count > 0 && result.Failed.Count == 0,
                });
                return result.Failed.Count == 0 ? 0 : 1;
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
        });

        return cmd;
    }

    private static Command BuildProposalApply(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var proposalId = new Option<string>("--proposal-id")
        {
            Description = "The proposal UUID to apply",
            Required = true,
        };
        var pushOpt = new Option<bool>("--push")
        {
            Description = "Push the changes to the remote after applying",
        };

        var cmd = new Command("apply", "Cherry-pick the pinned proposal onto the isolated integration branch.")
        {
            prUrl, proposalId, pushOpt
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(proposalId)!;
            var push = parseResult.GetValue(pushOpt);
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var proposal = await services.ProposalService.ApplyProposalAsync(sessionId, id, push, ct);
                CliOutput.WriteJson(new
                {
                    id,
                    proposal,
                    applied = true,
                    pushed = push,
                });
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildProposalReject(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var proposalId = new Option<string>("--proposal-id")
        {
            Description = "The proposal UUID to reject",
            Required = true,
        };

        var cmd = new Command("reject", "Reject a proposed fix (draft -> rejected).")
        {
            prUrl, proposalId
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(proposalId)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                var proposal = services.ProposalService.RejectProposal(sessionId, id);
                CliOutput.WriteJson(new { id, proposal });
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildProposalDelete(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var proposalId = new Option<string>("--proposal-id")
        {
            Description = "The proposal UUID to delete",
            Required = true,
        };

        var cmd = new Command("delete", "Delete a proposed fix (only draft or rejected proposals).")
        {
            prUrl, proposalId
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var id = parseResult.GetValue(proposalId)!;
            try
            {
                var sessionId = ResolveSessionId(services, url);
                services.ProposalService.DeleteProposal(sessionId, id);
                CliOutput.WriteJson(new { deleted = true, id });
            }
            catch (ProposalServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // =========================================================================
    // identity command — manage the persisted local-user identity used for
    // reply classification.
    // =========================================================================

    private static Command BuildIdentity(ServiceFactory services)
    {
        var cmd = new Command("identity", "Manage the persisted local-user identity used to classify incoming replies.");
        cmd.Subcommands.Add(BuildIdentityShow(services));
        cmd.Subcommands.Add(BuildIdentityRefresh(services));
        return cmd;
    }

    private static Command BuildIdentityShow(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("show", "Show the current locally-resolved user identity for this PR's session. No auth required.")
        {
            prUrl
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var result = services.ReviewService.GetSession(url);
                if (result == null)
                    return CliOutput.WriteError("No session found for this PR.");
                CliOutput.WriteJson(new
                {
                    local_identity = result.Session.LocalIdentity,
                });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildIdentityRefresh(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var cmd = new Command("refresh", "Re-resolve the local-user identity from the provider and persist it. Auth required.")
        {
            prUrl
        };

        cmd.SetAction(async (parseResult, ct) =>
        {
            var url = parseResult.GetValue(prUrl)!;
            try
            {
                var identity = await services.ReviewService.RefreshIdentityAsync(url, ct);
                CliOutput.WriteJson(new { refreshed = true, local_identity = identity });
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (Exception ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    // =========================================================================
    // replies / ack — read & acknowledge new replies computed by the
    // reply-classifier on the most recent sync.
    // =========================================================================

    private static Command BuildReplies(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var scope = new Option<string?>("--scope")
        {
            Description = "Filter scope: to_ai, to_me (default), to_others, all, self_echo",
        };
        var threadIdOpt = new Option<int?>("--thread-id")
        {
            Description = "Optional: limit to a single thread id",
        };

        var cmd = new Command("replies", "Show new/edited replies since the previous sync, classified by recipient. No auth required.")
        {
            prUrl, scope, threadIdOpt
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var scopeStr = parseResult.GetValue(scope);
            var tid = parseResult.GetValue(threadIdOpt);

            try
            {
                var result = services.ReviewService.GetNewReplies(url, scopeStr ?? "to_me", tid);
                CliOutput.WriteJson(result);
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }

    private static Command BuildAck(ServiceFactory services)
    {
        var prUrl = PrUrlOption();
        var threadIdOpt = new Option<int>("--thread-id")
        {
            Description = "Thread id to advance the ack watermark on",
            Required = true,
        };
        var through = new Option<int?>("--through")
        {
            Description = "Highest comment id to mark as acknowledged on this thread. " +
                          "If omitted, defaults to the highest comment id currently visible on the thread.",
        };
        var ackedBy = new Option<string?>("--by")
        {
            Description = "Who is acknowledging: 'human' (default) or 'ai'",
        };

        var cmd = new Command("ack", "Acknowledge replies on a thread (advances the per-thread watermark). No auth required.")
        {
            prUrl, threadIdOpt, through, ackedBy
        };

        cmd.SetAction(parseResult =>
        {
            var url = parseResult.GetValue(prUrl)!;
            var tid = parseResult.GetValue(threadIdOpt);
            var throughId = parseResult.GetValue(through);
            var by = parseResult.GetValue(ackedBy) ?? "human";

            try
            {
                if (!throughId.HasValue)
                {
                    // Default to the highest currently-known comment id on the thread.
                    var threads = services.ReviewService.GetThreads(url) ?? [];
                    var thread = threads.FirstOrDefault(t => t.Id == tid);
                    if (thread == null || thread.Comments.Count == 0)
                        return CliOutput.WriteError($"Thread {tid} not found or has no comments. Pass --through explicitly.");
                    throughId = thread.Comments.Max(c => c.Id);
                }

                var sessionId = ResolveSessionId(services, url);
                var changed = services.SessionService.AcknowledgeReplies(
                    sessionId,
                    new[] { (tid, throughId.Value) },
                    by);
                CliOutput.WriteJson(new
                {
                    acknowledged = changed,
                    thread_id = tid,
                    through_comment_id = throughId.Value,
                    acked_by = by,
                });
            }
            catch (SessionServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            catch (ReviewServiceException ex)
            {
                return CliOutput.WriteError(ex.Message);
            }
            return 0;
        });

        return cmd;
    }
}
