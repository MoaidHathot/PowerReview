using System.ComponentModel;
using ModelContextProtocol.Server;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Cli.Mcp;

[McpServerToolType]
public sealed class SnapshotTools
{
    [McpServerTool, Description("Pin factual review data in this workspace. Cached by default; optionally refresh discussions. Returns an immutable snapshot ID.")]
    public static Task<string> PrepareReviewSnapshot(ReviewService service, string prUrl, CancellationToken ct,
        string freshness = "cached", int? maxAge = null, string? expectedSource = null, string? expectedTarget = null) =>
        McpError.GuardAsync(() => service.PrepareReviewSnapshotAsync(prUrl, ReadOptions.Parse(freshness, maxAge), expectedSource, expectedTarget, ct), ToolHelpers.ToJson);

    [McpServerTool, Description("Read all pinned facts. Prefer paged snapshot reads when possible.")]
    public static string GetReviewSnapshot(ReviewService service, string prUrl, string snapshotId) =>
        McpError.Guard(() => service.GetReviewSnapshot(prUrl, snapshotId), ToolHelpers.ToJson);

    [McpServerTool, Description("List files of a pinned comparison.")]
    public static string GetSnapshotFiles(ReviewService service, string prUrl, string snapshotId, int offset = 0, int limit = 50) =>
        McpError.Guard(() => ResultPage<ChangedFile>.From(service.GetReviewSnapshot(prUrl, snapshotId).Files, offset, limit), ToolHelpers.ToJson);

    [McpServerTool, Description("Read pinned discussions without changing acknowledgement state.")]
    public static string GetSnapshotDiscussions(ReviewService service, string prUrl, string snapshotId, int offset = 0, int limit = 20) =>
        McpError.Guard(() => ResultPage<CommentThread>.From(service.GetReviewSnapshot(prUrl, snapshotId).Discussions, offset, limit), ToolHelpers.ToJson);

    [McpServerTool, Description("Read hunks for a pinned comparison.")]
    public static Task<string> GetSnapshotHunks(ReviewService service, string prUrl, string snapshotId, string filePath,
        CancellationToken ct, int offset = 0, int limit = 20) => McpError.GuardAsync(async () =>
        ResultPage<DiffHunk>.From(await service.GetSnapshotHunksAsync(prUrl, snapshotId, filePath, ct), offset, limit), ToolHelpers.ToJson);

    [McpServerTool, Description("Read selected lines from the pinned source. Offset starts at one.")]
    public static Task<string> GetSnapshotContext(ReviewService service, string prUrl, string snapshotId, string filePath,
        CancellationToken ct, int offset = 1, int limit = 50) => McpError.GuardAsync(() =>
        service.GetSnapshotContextAsync(prUrl, snapshotId, filePath, offset, limit, ct), ToolHelpers.ToJson);

    [McpServerTool, Description("Compare two immutable snapshots, including discussions on unchanged commits.")]
    public static string GetSnapshotChanges(ReviewService service, string prUrl, string from, string to) =>
        McpError.Guard(() => service.GetSnapshotChanges(prUrl, from, to), ToolHelpers.ToJson);

    [McpServerTool, Description("Check the physical position of a draft. Does not edit or approve it.")]
    public static Task<string> TrackDraftLocation(ReviewService service, string prUrl, string draftId, CancellationToken ct) =>
        McpError.GuardAsync(() => service.TrackDraftAsync(prUrl, draftId, ct), ToolHelpers.ToJson);

    [McpServerTool, Description("Compare a snapshot range with the current revision. No changes to the review.")]
    public static Task<string> TrackSnapshotLocation(ReviewService service, string prUrl, string snapshotId, string filePath,
        int line, CancellationToken ct, int? end = null, string side = "right") => McpError.GuardAsync(() =>
        service.TrackLocationAsync(prUrl, snapshotId, filePath, line, end, side, ct), ToolHelpers.ToJson);
}
