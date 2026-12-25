using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PowerReview.Core.Models;

namespace PowerReview.Core.Providers.AzureDevOps;

/// <summary>
/// Azure DevOps REST API provider for pull request operations.
/// </summary>
public sealed partial class AzDoProvider : IProvider
{
    private readonly HttpClient _http;
    private readonly string _org;
    private readonly string _project;
    private readonly string _repo;
    private readonly string _baseUrl;
    private readonly string _apiVersion;
    private readonly string _collection;
    private readonly string _projectUrl;

    public ProviderType ProviderType => ProviderType.AzDo;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public AzDoProvider(string org, string project, string repo, string authHeader, string apiVersion = "7.1",
        string? collection = null, HttpMessageHandler? handler = null)
    {
        _org = org;
        _project = project;
        _repo = repo;
        _apiVersion = apiVersion;

        var encodedOrg = Uri.EscapeDataString(org);
        var encodedProject = Uri.EscapeDataString(project);
        var encodedRepo = Uri.EscapeDataString(repo);
        _collection = collection?.TrimEnd('/') ?? $"https://dev.azure.com/{encodedOrg}";
        _projectUrl = $"{_collection}/{encodedProject}";
        _baseUrl = $"{_projectUrl}/_apis/git/repositories/{encodedRepo}";

        _http = AzureHttp.Create(authHeader, _collection, handler);
    }

    private string BuildUrl(string path, Dictionary<string, string>? queryParams = null)
    {
        var url = $"{_baseUrl}{path}";
        var separator = url.Contains('?') ? "&" : "?";
        url += $"{separator}api-version={_apiVersion}";

        if (queryParams != null)
        {
            foreach (var (key, value) in queryParams)
            {
                url += $"&{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}";
            }
        }

        return url;
    }

    private async Task<T> GetAsync<T>(string path, Dictionary<string, string>? queryParams = null, CancellationToken ct = default)
    {
        var url = BuildUrl(path, queryParams);
        var response = await _http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct))!;
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken ct = default)
    {
        var url = BuildUrl(path);
        var content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        var response = await _http.PostAsync(url, content, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct))!;
    }

    private async Task<T> PatchAsync<T>(string path, object body, CancellationToken ct = default)
    {
        var url = BuildUrl(path);
        var content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        var response = await _http.PatchAsync(url, content, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct))!;
    }

    private async Task<T> PutAsync<T>(string path, object body, CancellationToken ct = default)
    {
        var url = BuildUrl(path);
        var content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        var response = await _http.PutAsync(url, content, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct))!;
    }

    private async Task DeleteRequestAsync(string path, CancellationToken ct = default)
    {
        var url = BuildUrl(path);
        var response = await _http.DeleteAsync(url, ct);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Make a GET request to an org-level URL (not scoped to repository).
    /// Used for wit/workitems and connectionData endpoints.
    /// </summary>
    private async Task<T> GetOrgLevelAsync<T>(string fullPath, CancellationToken ct = default)
    {
        var url = $"{_collection}{fullPath}";
        var response = await _http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct))!;
    }

    // =========================================================================
    // Get Pull Request
    // =========================================================================

    public async Task<PullRequest> GetPullRequestAsync(int prId, CancellationToken ct = default)
    {
        var data = await GetAsync<AzDoApiModels.PullRequestResponse>($"/pullrequests/{prId}", ct: ct);
        var pr = MapPullRequest(data);

        // Fetch linked work items (non-critical, separate API call)
        try
        {
            var workItemRefs = await GetAsync<AzDoApiModels.ListResponse<AzDoApiModels.WorkItemRefResponse>>(
                $"/pullrequests/{prId}/workitems", ct: ct);

            if (workItemRefs.Value is { Count: > 0 })
            {
                var ids = workItemRefs.Value
                    .Where(r => r.Id != null)
                    .Select(r => r.Id!)
                    .ToList();

                if (ids.Count > 0)
                {
                    // Fetch work item details (titles) from the wit API
                    // This uses the org-level API, not the repo-level one
                    try
                    {
                        var idsParam = string.Join(",", ids);
                        var witResponse = await GetOrgLevelAsync<AzDoApiModels.ListResponse<AzDoApiModels.WorkItemDetailResponse>>(
                            $"/_apis/wit/workitems?ids={idsParam}&fields=System.Title,System.WorkItemType,System.State,System.Tags,System.AreaPath,System.IterationPath&api-version={_apiVersion}", ct);

                        pr.WorkItems = witResponse.Value?.Select(wi => new WorkItem
                        {
                            Id = wi.Id,
                            Title = wi.Fields?.Title ?? "",
                            Url = wi.Links?.Html?.Href ?? $"{_projectUrl}/_workitems/edit/{wi.Id}",
                            Type = wi.Fields?.WorkItemType ?? "",
                            State = wi.Fields?.State ?? "",
                            Tags = ParseTags(wi.Fields?.Tags),
                            AreaPath = wi.Fields?.AreaPath ?? "",
                            IterationPath = wi.Fields?.IterationPath ?? "",
                        }).ToList() ?? [];
                    }
                    catch when (!ct.IsCancellationRequested)
                    {
                        // Fall back to IDs only if title fetch fails
                        pr.WorkItems = ids.Select(id => new WorkItem
                        {
                            Id = int.TryParse(id, out var parsed) ? parsed : 0,
                            Title = "",
                            Url = $"{_projectUrl}/_workitems/edit/{id}",
                        }).Where(w => w.Id > 0).ToList();
                    }
                }
            }
        }
        catch when (!ct.IsCancellationRequested)
        {
            // Work item fetch is non-critical; leave as empty list
        }

        return pr;
    }

    private static PullRequest MapPullRequest(AzDoApiModels.PullRequestResponse data)
    {
        return new PullRequest
        {
            Id = data.PullRequestId,
            RepositoryId = data.Repository?.Id,
            ProjectId = data.Repository?.Project?.Id,
            ForkUrl = data.ForkSource?.Repository?.RemoteUrl,
            Title = data.Title ?? "",
            Description = data.Description ?? "",
            Author = new PersonIdentity
            {
                Name = data.CreatedBy?.DisplayName ?? "Unknown",
                Id = data.CreatedBy?.Id,
                UniqueName = data.CreatedBy?.UniqueName,
            },
            SourceBranch = StripRefsHeads(data.SourceRefName ?? ""),
            TargetBranch = StripRefsHeads(data.TargetRefName ?? ""),
            Status = ParsePrStatus(data.Status),
            Url = data.Url ?? "",
            CreatedAt = data.CreationDate ?? "",
            ClosedAt = data.ClosedDate,
            IsDraft = data.IsDraft,
            MergeStatus = ParseMergeStatus(data.MergeStatus),
            Reviewers = data.Reviewers?.Select(r => new Reviewer
            {
                Name = r.DisplayName ?? "",
                Id = r.Id,
                UniqueName = r.UniqueName,
                Vote = r.Vote == 0 ? null : r.Vote,
                IsRequired = r.IsRequired,
                IsContainer = r.IsContainer,
                HasDeclined = r.HasDeclined,
            }).ToList() ?? [],
            Labels = data.Labels?.Select(l => l.Name ?? "").Where(n => !string.IsNullOrEmpty(n)).ToList() ?? [],
            WorkItems = [], // Work items require separate API call; not included in PR response
            ProviderType = ProviderType.AzDo,
        };
    }

    private static List<string> ParseTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
            return [];

        return tags.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .ToList();
    }

    // =========================================================================
    // Get Changed Files
    // =========================================================================

    public async Task<(List<ChangedFile> Files, IterationMeta Iteration)> GetChangedFilesAsync(int prId, CancellationToken ct = default)
    {
        // Step 1: Get iterations to find the latest
        var iterations = await GetAsync<AzDoApiModels.ListResponse<AzDoApiModels.IterationResponse>>(
            $"/pullrequests/{prId}/iterations", ct: ct);

        if (iterations.Value == null || iterations.Value.Count == 0)
            return ([], new IterationMeta());

        var lastIteration = iterations.Value.MaxBy(i => i.Id)!;
        var iterMeta = new IterationMeta
        {
            Id = lastIteration.Id,
            CommonCommit = lastIteration.CommonRefCommit?.CommitId,
            SourceCommit = lastIteration.SourceRefCommit?.CommitId,
            TargetCommit = lastIteration.TargetRefCommit?.CommitId,
        };

        return (await GetIterationChangesAsync(prId, lastIteration.Id, 0, ct), iterMeta);
    }

    public async Task<List<ChangedFile>> GetIterationChangesAsync(int prId, int iteration, int compareTo, CancellationToken ct)
    {
        var files = new List<ChangedFile>();
        int skip = 0, top = 1000;
        while (true)
        {
            var changes = await GetAsync<AzDoApiModels.IterationChangesResponse>(
                $"/pullrequests/{prId}/iterations/{iteration}/changes",
                new() { ["$skip"] = skip.ToString(), ["$top"] = top.ToString(), ["$compareTo"] = compareTo.ToString() }, ct);
            foreach (var entry in changes.ChangeEntries ?? [])
            {
                // Skip folders
                if (entry.Item?.GitObjectType == "tree")
                    continue;

                var path = StripLeadingSlash(entry.Item?.Path ?? "");
                if (path.Length == 0) continue;
                var originalPath = StripLeadingSlash(entry.Item?.OriginalPath ?? entry.OriginalPath ?? "");

                files.Add(new ChangedFile
                {
                    Path = path,
                    ObjectId = entry.Item?.ObjectId,
                    OriginalObjectId = entry.Item?.OriginalObjectId,
                    ChangeTrackingId = entry.ChangeTrackingId,
                    ChangeType = MapChangeType(entry.ChangeType),
                    OriginalPath = string.IsNullOrEmpty(originalPath) ? null : originalPath,
                });
            }
            if (changes.NextSkip == 0) return files;
            if (changes.NextSkip <= skip || changes.NextTop < 0)
                throw new InvalidDataException("Azure DevOps returned an invalid continuation for iteration changes.");
            skip = changes.NextSkip;
            if (changes.NextTop > 0) top = changes.NextTop;
        }
    }

    // =========================================================================
    // Get Threads
    // =========================================================================

    public async Task<List<CommentThread>> GetThreadsAsync(int prId, CancellationToken ct = default)
        => await GetTrackedThreadsAsync(prId, null, null, ct);

    public async Task<List<CommentThread>> GetTrackedThreadsAsync(int prId, int? iteration, int? basis, CancellationToken ct = default)
        => (await ReadDiscussionAsync(prId, iteration, basis, ct)).Threads;

    internal async Task<(List<CommentThread> Threads, VoteUpdate? LatestVote, string? ReviewerOrigin)> ReadDiscussionAsync(int prId, int? iteration, int? basis, CancellationToken ct, string? reviewer = null)
    {
        var query = new Dictionary<string, string>();
        // Azure only projects older threads reliably with both ends supplied.
        // Equal iterations mean the common ancestor versus that iteration.
        if (iteration.HasValue)
        {
            query["$iteration"] = iteration.Value.ToString();
            basis ??= iteration;
        }
        if (basis.HasValue) query["$baseIteration"] = basis.Value.ToString();
        var data = await GetAsync<AzDoApiModels.ListResponse<AzDoApiModels.ThreadResponse>>(
            $"/pullrequests/{prId}/threads", query, ct);

        var all = (data.Value ?? throw new InvalidDataException("Invalid Azure DevOps thread response."))
            .Where(t => !t.IsDeleted).ToList();
        // Azure exposes current votes on reviewers, but their ordering does not
        // reflect vote time. Only label a vote latest when a system event exists.
        VoteUpdate? latest = null;
        foreach (var t in all.Where(t => t.Properties.ValueKind == JsonValueKind.Object))
        {
            string? FieldValue(string key) => t.Properties.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Object &&
                p.TryGetProperty("$value", out var value) ? value.ToString() : null;
            if (FieldValue("CodeReviewThreadType") != "VoteUpdate" || !int.TryParse(FieldValue("CodeReviewVoteResult"), out int vote) ||
                !Enum.IsDefined((VoteValue)vote) || !DateTimeOffset.TryParse(t.PublishedDate, out var at) ||
                latest != null && DateTimeOffset.Parse(latest.At) >= at) continue;
            var key = FieldValue("CodeReviewVotedByIdentity");
            var by = key != null ? t.Identities?.GetValueOrDefault(key) : null;
            by ??= t.Identities?.Count == 1 ? t.Identities.Values.First() : t.Comments?.FirstOrDefault()?.Author;
            if (by?.DisplayName is { Length: > 0 } name) latest = new(by.Id, name, vote, at.ToString("O"));
        }
        return (all.Select(MapThread).Where(t => t.Comments.Count > 0).ToList(), latest,
            reviewer == null ? null : ReviewerOrigin(all, reviewer));
    }

    [GeneratedRegex("""@<([^<>\s]+)>|\bdata-vss-mention\s*=\s*["'](?:version:[\d.]+,)?([^"']+)["']""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern();

    private static string[]? MentionIds(string? text, Dictionary<string, AzDoApiModels.IdentityRef>? identities)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in MentionPattern().Matches(System.Net.WebUtility.HtmlDecode(text)))
        {
            var id = (match.Groups[1].Success ? match.Groups[1] : match.Groups[2]).Value.Trim();
            ids.Add(identities?.GetValueOrDefault(id)?.Id ?? id);
        }
        return ids.Count == 0 ? null : ids.ToArray();
    }

    private static CommentThread MapThread(AzDoApiModels.ThreadResponse raw)
    {
        var thread = new CommentThread
        {
            Id = raw.Id,
            Status = ParseThreadStatus(raw.Status),
            IsDeleted = raw.IsDeleted,
            PublishedAt = raw.PublishedDate,
            UpdatedAt = raw.LastUpdatedDate,
            Identities = raw.Identities?.Where(p => !string.IsNullOrWhiteSpace(p.Value?.Id))
                .ToDictionary(p => p.Key, p => new PersonIdentity { Id = p.Value.Id, Name = p.Value.DisplayName ?? "", UniqueName = p.Value.UniqueName }),
        };

        // Thread context (file location)
        if (raw.ThreadContext != null)
        {
            thread.FilePath = StripLeadingSlash(raw.ThreadContext.FilePath ?? "");

            if (raw.ThreadContext.RightFileStart != null)
            {
                thread.LineStart = raw.ThreadContext.RightFileStart.Line;
                thread.ColStart = raw.ThreadContext.RightFileStart.Offset > 1
                    ? raw.ThreadContext.RightFileStart.Offset : null;
            }
            if (raw.ThreadContext.RightFileEnd != null)
            {
                thread.LineEnd = raw.ThreadContext.RightFileEnd.Line;
                thread.ColEnd = raw.ThreadContext.RightFileEnd.Offset is > 1 and < int.MaxValue
                    ? raw.ThreadContext.RightFileEnd.Offset : null;
            }
            if (raw.ThreadContext.LeftFileStart != null)
                thread.LeftLineStart = raw.ThreadContext.LeftFileStart.Line;
            if (raw.ThreadContext.LeftFileEnd != null)
                thread.LeftLineEnd = raw.ThreadContext.LeftFileEnd.Line;
            thread.LeftColStart = raw.ThreadContext.LeftFileStart?.Offset;
            thread.LeftColEnd = raw.ThreadContext.LeftFileEnd?.Offset is > 1 and < int.MaxValue ? raw.ThreadContext.LeftFileEnd.Offset : null;
        }

        if (raw.PullRequestThreadContext is { } context)
        {
            var original = context.IterationContext;
            var tracked = context.TrackingCriteria;
            var path = tracked?.OrigFilePath?.TrimStart('/');
            ReviewAnchor? Anchor(string side, AzDoApiModels.FilePosition? a, AzDoApiModels.FilePosition? b) => a == null ? null :
                new(path ?? thread.FilePath, side, a.Line, b?.Line ?? a.Line, a.Offset, b?.Offset, null,
                    original?.SecondComparingIteration, original?.FirstComparingIteration, "original");
            thread.Tracking = new(context.ChangeTrackingId, original?.FirstComparingIteration, original?.SecondComparingIteration,
                tracked?.FirstComparingIteration, tracked?.SecondComparingIteration, path,
                Anchor("left", tracked?.OrigLeftFileStart, tracked?.OrigLeftFileEnd),
                Anchor("right", tracked?.OrigRightFileStart, tracked?.OrigRightFileEnd));
        }

        // Comments
        if (raw.Comments != null)
        {
            // CommentType.CodeChange = 2; System = 3. A thread can also contain human replies.
            thread.Comments = raw.Comments.Where(c => c.CommentType?.ToString()?.ToLowerInvariant() is not ("3" or "system"))
                .Select(c => new Comment
                {
                    Id = c.Id,
                    ThreadId = raw.Id,
                    Author = new PersonIdentity
                    {
                        Kind = CommentKind(raw,c),
                        Name = c.Author?.DisplayName ?? "",
                        Id = c.Author?.Id,
                        UniqueName = c.Author?.UniqueName,
                    },
                    ParentCommentId = c.ParentCommentId == 0 ? null : c.ParentCommentId,
                    Body = c.Content ?? "",
                    CreatedAt = c.PublishedDate ?? "",
                    UpdatedAt = c.LastContentUpdatedDate ?? c.LastUpdatedDate ?? c.PublishedDate ?? "",
                    MentionedIds = MentionIds(c.Content, raw.Identities),
                    Likes = (c.UsersLiked ?? []).Select(u => new PersonIdentity { Id = u.Id, Name = u.DisplayName ?? "" }).ToList(),
                    IsDeleted = c.IsDeleted,
                }).ToList();
        }

        return thread;
    }

    // =========================================================================
    // Create Thread
    // =========================================================================

    public async Task<CommentThread> CreateThreadAsync(int prId, CreateThreadRequest request, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["comments"] = new[] { new { parentCommentId = 0, content = request.Body, commentType = 1 } },
            ["status"] = ThreadStatusToApi(request.Status),
        };

        if (!string.IsNullOrEmpty(request.FilePath))
        {
            var filePath = request.FilePath.StartsWith('/') ? request.FilePath : $"/{request.FilePath}";
            if (request.LineStart.HasValue)
            {
                var side = request.Side == "left" ? "left" : "right";
                body["threadContext"] = new Dictionary<string, object>
                {
                    ["filePath"] = filePath,
                    [side + "FileStart"] = new { line = request.LineStart.Value, offset = request.ColStart ?? 1 },
                    [side + "FileEnd"] = new { line = request.LineEnd ?? request.LineStart.Value, offset = request.ColEnd ?? 1 },
                };
            }
            else
            {
                // File-level comment: attach to the file but no specific line position
                body["threadContext"] = new { filePath };
            }
            if (request.ChangeTrackingId is int tracking && request.IterationId is int iteration)
                body["pullRequestThreadContext"] = new
                {
                    changeTrackingId = tracking,
                    iterationContext = new { firstComparingIteration = request.BaseIteration ?? iteration, secondComparingIteration = iteration },
                };
        }

        var response = await PostAsync<AzDoApiModels.ThreadResponse>($"/pullrequests/{prId}/threads", body, ct);
        return MapThread(response);
    }

    // =========================================================================
    // Reply to Thread
    // =========================================================================

    public Task<Comment> ReplyToThreadAsync(int prId, int threadId, string body, CancellationToken ct = default)
        => PostReplyAsync(prId, threadId, null, body, ct);

    public Task<Comment> ReplyToCommentAsync(int prId, int threadId, int parentCommentId, string body, CancellationToken ct = default)
        => PostReplyAsync(prId, threadId, parentCommentId, body, ct);

    private async Task<Comment> PostReplyAsync(int prId, int threadId, int? parentCommentId, string body, CancellationToken ct)
    {
        var requestBody = new Dictionary<string, object> { ["content"] = body, ["commentType"] = 1 };
        if (parentCommentId is > 0) requestBody["parentCommentId"] = parentCommentId;
        var response = await PostAsync<AzDoApiModels.CommentResponse>(
            $"/pullrequests/{prId}/threads/{threadId}/comments", requestBody, ct);

        return new Comment
        {
            Id = response.Id,
            ThreadId = threadId,
            Author = new PersonIdentity
            {
                Name = response.Author?.DisplayName ?? "",
                Id = response.Author?.Id,
                UniqueName = response.Author?.UniqueName,
            },
            ParentCommentId = response.ParentCommentId == 0 ? null : response.ParentCommentId,
            Body = response.Content ?? "",
            CreatedAt = response.PublishedDate ?? "",
            UpdatedAt = response.LastContentUpdatedDate ?? response.LastUpdatedDate ?? response.PublishedDate ?? "",
            IsDeleted = response.IsDeleted,
        };
    }

    // =========================================================================
    // Update Comment
    // =========================================================================

    public async Task<Comment> UpdateCommentAsync(int prId, int threadId, int commentId, string body, CancellationToken ct = default)
    {
        var requestBody = new { content = body };
        var response = await PatchAsync<AzDoApiModels.CommentResponse>(
            $"/pullrequests/{prId}/threads/{threadId}/comments/{commentId}", requestBody, ct);

        return new Comment
        {
            Id = response.Id,
            ThreadId = threadId,
            Author = new PersonIdentity
            {
                Name = response.Author?.DisplayName ?? "",
                Id = response.Author?.Id,
                UniqueName = response.Author?.UniqueName,
            },
            Body = response.Content ?? "",
            CreatedAt = response.PublishedDate ?? "",
            UpdatedAt = response.LastContentUpdatedDate ?? response.LastUpdatedDate ?? response.PublishedDate ?? "",
            IsDeleted = response.IsDeleted,
        };
    }

    // =========================================================================
    // Delete Comment
    // =========================================================================

    public async Task DeleteCommentAsync(int prId, int threadId, int commentId, CancellationToken ct = default)
    {
        await DeleteRequestAsync($"/pullrequests/{prId}/threads/{threadId}/comments/{commentId}", ct);
    }

    public async Task SetCommentReactionAsync(int prId, int threadId, int commentId, CommentReaction reaction, CancellationToken ct = default)
    {
        if (reaction == CommentReaction.Unlike)
        {
            await DeleteRequestAsync($"/pullrequests/{prId}/threads/{threadId}/comments/{commentId}/likes", ct);
            return;
        }
        if (reaction != CommentReaction.Like)
            throw new NotSupportedException($"Unsupported comment reaction: {reaction}");

        using var response = await _http.PostAsync(BuildUrl($"/pullrequests/{prId}/threads/{threadId}/comments/{commentId}/likes"), null, ct);
        response.EnsureSuccessStatusCode();
    }

    // =========================================================================
    // Set Vote
    // =========================================================================

    public async Task SetVoteAsync(int prId, string reviewerId, int vote, CancellationToken ct = default)
    {
        var body = new { vote };
        await PutAsync<object>($"/pullrequests/{prId}/reviewers/{Uri.EscapeDataString(reviewerId)}", body, ct);
    }

    // =========================================================================
    // Get File Content
    // =========================================================================

    public Task<string> GetFileContentAsync(string filePath, string branch, CancellationToken ct = default)
        => GetBlobAsync(filePath, branch, 2_000_000, ct, "branch");

    internal async Task<byte[]> DownloadAtCommitAsync(string filePath, string commit, int limit, CancellationToken ct)
    {
        var url = BuildUrl("/items", new Dictionary<string, string>
        {
            ["path"] = "/" + filePath.TrimStart('/'), ["versionDescriptor.version"] = commit,
            ["versionDescriptor.versionType"] = "commit", ["download"] = "true", ["$format"] = "octetStream"
        });
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(limit, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    internal async Task<string> GetBlobAsync(string filePath, string branch, int maxChars, CancellationToken ct, string kind = "commit")
    {
        var path = filePath.StartsWith('/') ? filePath : $"/{filePath}";
        var url = BuildUrl("/items", new Dictionary<string, string>
        {
            ["path"] = path,
            ["versionDescriptor.version"] = branch,
            ["versionDescriptor.versionType"] = kind,
            ["$format"] = "json",
            ["includeContent"] = "true",
            ["includeContentMetadata"] = "true",
        });

        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(maxChars * 4L, ct);
        var item = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions, ct);
        if (Field(Field(item, "contentMetadata"), "isBinary").ValueKind == JsonValueKind.True) return "\0";
        var text = Text(item, "content");
        return text.Length <= maxChars ? text : throw new InvalidDataException("File exceeds max_diff_chars.");
    }

    // =========================================================================
    // Get Current Reviewer ID
    // =========================================================================

    public async Task<string> GetCurrentReviewerIdAsync(CancellationToken ct = default) =>
        (await GetCurrentUserIdentityAsync(ct)).Id;

    public async Task<LocalIdentity> GetCurrentUserIdentityAsync(CancellationToken ct = default)
    {
        // connectionData is a preview endpoint even when the Git APIs are stable.
        var data = await GetOrgLevelAsync<AzDoApiModels.ConnectionDataResponse>(
            $"/_apis/connectionData?api-version={Preview("1")}", ct);
        var user = data?.AuthenticatedUser
            ?? throw new InvalidOperationException("Could not determine current user from connection data.");

        if (string.IsNullOrEmpty(user.Id))
            throw new InvalidOperationException("Connection data did not include an authenticated user id.");

        return new LocalIdentity
        {
            Id = user.Id,
            DisplayName = !string.IsNullOrWhiteSpace(user.CustomDisplayName)
                ? user.CustomDisplayName
                : user.ProviderDisplayName,
            UniqueName = user.UniqueName ?? Field(Field(user.Properties, "Account"), "$value").ToString(),
            ResolvedAt = DateTime.UtcNow.ToString("o"),
        };
    }

    // =========================================================================
    // Update Thread Status
    // =========================================================================

    public async Task<CommentThread> UpdateThreadStatusAsync(int prId, int threadId, ThreadStatus status, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["status"] = ThreadStatusToApi(status),
        };

        var response = await PatchAsync<AzDoApiModels.ThreadResponse>(
            $"/pullrequests/{prId}/threads/{threadId}", body, ct);
        return MapThread(response);
    }

    // =========================================================================
    // Update Pull Request Description
    // =========================================================================

    public async Task UpdatePullRequestDescriptionAsync(int prId, string description, CancellationToken ct = default)
    {
        await PatchAsync<object>($"/pullrequests/{prId}", new { description }, ct);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static string StripRefsHeads(string refName)
    {
        const string prefix = "refs/heads/";
        return refName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? refName[prefix.Length..]
            : refName;
    }

    private static string StripLeadingSlash(string path)
    {
        return path.StartsWith('/') ? path[1..] : path;
    }

    private static PullRequestStatus ParsePrStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "completed" => PullRequestStatus.Completed,
        "abandoned" => PullRequestStatus.Abandoned,
        _ => PullRequestStatus.Active,
    };

    private static MergeStatus? ParseMergeStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "succeeded" => MergeStatus.Succeeded,
        "conflicts" => MergeStatus.Conflicts,
        "queued" => MergeStatus.Queued,
        "notset" => MergeStatus.NotSet,
        "failure" => MergeStatus.Failure,
        _ => null,
    };

    private static ThreadStatus ParseThreadStatus(object? status)
    {
        var s = status?.ToString()?.ToLowerInvariant();
        return s switch
        {
            "1" or "active" => ThreadStatus.Active,
            "2" or "fixed" => ThreadStatus.Fixed,
            "3" or "wontfix" => ThreadStatus.WontFix,
            "4" or "closed" => ThreadStatus.Closed,
            "5" or "bydesign" => ThreadStatus.ByDesign,
            "6" or "pending" => ThreadStatus.Pending,
            _ => ThreadStatus.Active,
        };
    }

    private static int ThreadStatusToApi(ThreadStatus status) => status switch
    {
        ThreadStatus.Active => 1,
        ThreadStatus.Fixed => 2,
        ThreadStatus.WontFix => 3,
        ThreadStatus.Closed => 4,
        ThreadStatus.ByDesign => 5,
        ThreadStatus.Pending => 6,
        _ => 1,
    };

    private static ChangeType MapChangeType(object? changeType)
    {
        var s = changeType?.ToString()?.ToLowerInvariant();
        if (s?.Contains("rename", StringComparison.Ordinal) == true) return ChangeType.Rename;
        return s switch
        {
            "add" or "1" => ChangeType.Add,
            "edit" or "2" => ChangeType.Edit,
            "delete" or "16" => ChangeType.Delete,
            "rename" or "8" => ChangeType.Rename,
            _ => ChangeType.Edit,
        };
    }
}
