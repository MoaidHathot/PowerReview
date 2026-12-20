using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Store;

public sealed partial class SessionStore
{
    // Read the small changed projection from a single open authoritative file.
    // Avoid materializing files, threads, proposals and every unrelated draft.
    internal SessionUpdate? ReadPatch(string id, long previous, string? timestamp) =>
        ReadWithRetry<SessionUpdate>(GetSessionPath(id), stream =>
        {
            using var document = JsonDocument.Parse(stream);
            var row = document.RootElement;
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("last_change", out var marker) ||
                marker.Deserialize<SessionEdit>(JsonOptions) is not { } edit || edit.PreviousRevision != previous ||
                (timestamp != null && timestamp != edit.PreviousUpdatedAt) || edit.HistoryStart < 0 || edit.DraftIds == null ||
                !row.TryGetProperty("version", out var version) || version.GetInt32() != ReviewSession.CurrentVersion ||
                !row.TryGetProperty("id", out var resource) || resource.GetString() != id ||
                (row.TryGetProperty("workspace", out var workspace) ? workspace.GetString() : "default") != Workspace ||
                !row.TryGetProperty("revision", out var revision) || revision.GetInt64() != previous + 1 ||
                !row.TryGetProperty("updated_at", out var updated) || updated.GetString() is not string at ||
                !row.TryGetProperty("history", out var history) || history.GetArrayLength() < edit.HistoryStart ||
                !row.TryGetProperty("draft_operations", out var drafts) ||
                !row.TryGetProperty("metadata", out var rawMetadata) || rawMetadata.Deserialize<ReviewMetadata>(JsonOptions) is not { } metadata)
                return null;

            var upsert = new Dictionary<string, DraftOperation>();
            foreach (var key in edit.DraftIds)
                if (drafts.TryGetProperty(key, out var draft) && draft.Deserialize<DraftOperation>(JsonOptions) is { } op)
                    upsert[key] = op;
            var changes = new SessionChanges(upsert, edit.DraftIds.Where(k => !upsert.ContainsKey(k)).ToArray(),
                history.EnumerateArray().Skip(edit.HistoryStart).Select(e => e.Deserialize<ReviewEvent>(JsonOptions)!).ToArray(),
                metadata, edit, edit.ReviewChanged ? row.GetProperty("review").Deserialize<ReviewState>(JsonOptions) : null,
                edit.ArchiveChanged ? row.GetProperty("deleted_drafts").Deserialize<Dictionary<string, DraftOperation>>(JsonOptions) : null,
                row.TryGetProperty("client_operations", out var receipts) ? receipts.Deserialize<Dictionary<string, OperationReceipt>>(JsonOptions) : null);
            return new SessionUpdate(id, previous, revision.GetInt64(), at, Changes: changes, Workspace: Workspace);
        });
}
