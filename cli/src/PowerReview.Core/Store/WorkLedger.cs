using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReview.Core.Store;

public sealed partial class DiscoveryStore
{
    private static string WorkKey(WorkIdentity identity)
    {
        foreach (var part in new[] { identity.Scope, identity.Resource, identity.Revision, identity.Key, identity.EventKey ?? "-" })
            if (string.IsNullOrWhiteSpace(part) || part.Length > 512 || part.Any(char.IsControl))
                throw new ArgumentException("Expected nonempty work identifiers of at most 512 characters.");
        return DiscoveryState.Hash(identity);
    }

    private static WorkStatus PublicState(WorkStatus row, DateTimeOffset now)
    {
        var status = row.State switch
        {
            "acquired" when row.Until <= now => "expired",
            "deferred" when row.Until <= now => "available",
            _ => row.State,
        };
        return row with { State = status, LeaseId = null };
    }

    public WorkStatus GetWork(WorkIdentity identity, DateTimeOffset? clock = null)
    {
        using var db = Open();
        var row = Read<WorkStatus>(db, null, "SELECT payload FROM work_units WHERE id=$key", WorkKey(identity));
        return row == null ? new(identity, "available", 0) : PublicState(row, clock ?? DateTimeOffset.UtcNow);
    }

    public WorkStatus[] ListWork(string resource, string scope)
    {
        using var db = Open();
        using var cmd = Command(db, null, "SELECT payload FROM work_units WHERE resource=$resource AND scope=$scope ORDER BY id",
            ("resource", resource), ("scope", scope));
        using var reader = cmd.ExecuteReader();
        var rows = new List<WorkStatus>();
        var now = DateTimeOffset.UtcNow;
        while (reader.Read()) rows.Add(PublicState(JsonSerializer.Deserialize<WorkStatus>(reader.GetString(0))!, now));
        return rows.ToArray();
    }

    public WorkAttempt[] WorkHistory(WorkIdentity identity)
    {
        using var db = Open();
        using var cmd = Command(db, null, "SELECT payload FROM work_history WHERE work_id=$id ORDER BY seq", ("id", WorkKey(identity)));
        using var rows = cmd.ExecuteReader();
        var output = new List<WorkAttempt>();
        while (rows.Read()) output.Add(JsonSerializer.Deserialize<WorkAttempt>(rows.GetString(0))!);
        return output.ToArray();
    }

    public WorkStatus UpdateWork(WorkIdentity identity, string action, string owner, string? leaseId = null,
        int minutes = 60, int retryMinutes = 0, JsonElement? result = null, DateTimeOffset? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (retryMinutes is < 0 or > 1440 || retryMinutes != 0 && action != "release") throw new ArgumentException("Invalid retry delay.");
        if (result.HasValue && (action != "complete" || result.Value.GetRawText().Length > 262144))
            throw new ArgumentException("Only completion accepts a JSON receipt (maximum 256 Ki characters).");
        var key = WorkKey(identity);
        using var db = Open();
        using var tx = db.BeginTransaction();
        var now = clock ?? DateTimeOffset.UtcNow;
        var prior = Read<WorkStatus>(db, tx, "SELECT payload FROM work_units WHERE id=$key", key);
        WorkStatus next;
        if (action == "acquire")
        {
            if (prior?.Receipt != null) return PublicState(prior, now) with { State = "already_completed" };
            if (prior?.Until > now) return PublicState(prior, now) with { State = prior.State == "deferred" ? "deferred" : "already_claimed" };
            next = new(identity, "acquired", (prior?.Attempt ?? 0) + 1, owner, Expiry(now, minutes), Guid.NewGuid().ToString("N"));
        }
        else
        {
            if (prior?.State != "acquired" || prior.Until <= now || prior.Owner != owner || leaseId == null || prior.LeaseId != leaseId)
                throw new ReviewServiceException("This work lease is missing, expired or owned by another attempt.");
            next = action switch
            {
                "heartbeat" => prior with { Until = Expiry(now, minutes) },
                "release" => new(identity, retryMinutes == 0 ? "released" : "deferred", prior.Attempt, owner,
                    retryMinutes == 0 ? null : Expiry(now, retryMinutes)),
                "complete" => new(identity, "completed", prior.Attempt, owner, Receipt: new(identity, prior.Attempt, owner, now, result?.Clone())),
                _ => throw new ArgumentException("Invalid work action."),
            };
        }
        using var save = Command(db, tx, """
            INSERT OR REPLACE INTO work_units(id,resource,scope,payload) VALUES($id,$resource,$scope,$payload);
            INSERT INTO work_history(work_id,payload) VALUES($id,$event);
            """, ("id", key), ("resource", identity.Resource), ("scope", identity.Scope), ("payload", JsonSerializer.Serialize(next)),
            ("event", JsonSerializer.Serialize(new WorkAttempt(next.Attempt, owner, action, now, next.Until))));
        save.ExecuteNonQuery();
        tx.Commit();
        return next;
    }
}
