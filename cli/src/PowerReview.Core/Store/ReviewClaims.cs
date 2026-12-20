using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReview.Core.Store;

public sealed partial class DiscoveryStore
{
    private static string ReviewKey(string url, string commit, string profile)
    {
        var parsed = UrlParser.Parse(url) ?? throw new ArgumentException("Expected an opened review or discovered PR URL.");
        ArgumentException.ThrowIfNullOrWhiteSpace(commit);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        return DiscoveryState.Hash(new[] { parsed.ProviderType.ToString(), parsed.Organization.ToLowerInvariant(), parsed.Project.ToLowerInvariant(),
            parsed.Repository.ToLowerInvariant(), parsed.PrId.ToString(), commit.ToLowerInvariant(), profile });
    }

    private static T? Read<T>(SqliteConnection db, SqliteTransaction? tx, string sql, string key) where T : class
    {
        using var cmd = Command(db, tx, sql, ("key", key));
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json) : null;
    }

    private static DateTimeOffset Expiry(DateTimeOffset now, int minutes) => minutes is > 0 and <= 1440
        ? now.AddMinutes(minutes) : throw new ArgumentException("Lease duration must be 1..1440 minutes.");

    public ReviewReceipt? Evidence(string url, string commit, string profile)
    {
        if (!File.Exists(_file)) return null;
        using var db = Open();
        return Read<ReviewReceipt>(db, null, "SELECT receipt FROM receipts WHERE key=$key", ReviewKey(url, commit, profile));
    }

    public ReviewClaim Claim(string url, string commit, string profile, string owner, int minutes = 60,
        string? revisionToken = null, DateTimeOffset? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var now = clock ?? DateTimeOffset.UtcNow;
        using var db = Open();
        using var tx = db.BeginTransaction();
        var key = ReviewKey(url, commit, profile);
        var receipt = Read<ReviewReceipt>(db, tx, "SELECT receipt FROM receipts WHERE key=$key", key);
        if (receipt != null && (revisionToken == null || receipt.RevisionToken == revisionToken))
            throw new ReviewServiceException("This profile already completed the requested revision.");
        var active = Read<ReviewClaim>(db, tx, "SELECT claim FROM claims WHERE key=$key", key);
        if (active?.Until > now) throw new ReviewServiceException("This review revision is already claimed.");
        using var retry = Command(db, tx, "SELECT retry_at FROM retries WHERE key=$key", ("key", key));
        if (retry.ExecuteScalar() is string when && DateTimeOffset.Parse(when) > now)
            throw new ReviewServiceException("Retry deferred for this revision.");
        var claim = new ReviewClaim(url, commit, profile, owner, Guid.NewGuid().ToString("N"), Expiry(now, minutes), revisionToken);
        WriteClaim(db, tx, key, claim);
        RecordAttempt(db, tx, key, now);
        tx.Commit();
        return claim;
    }

    private static void RecordAttempt(SqliteConnection db, SqliteTransaction tx, string key, DateTimeOffset now)
    {
        using var save = Command(db, tx, "INSERT OR REPLACE INTO attempts(key,last_attempt) VALUES($key,$at)",
            ("key", key), ("at", now.ToString("O")));
        save.ExecuteNonQuery();
    }

    // Select and reserve in one transaction. A second dispatcher cannot race the
    // first or oversubscribe the profile. New work gets priority over expired runs.
    public List<ReviewClaim> ClaimBatch(IEnumerable<InboxItem> candidates, string profile, string owner, int limit = 3,
        int minutes = 60, DateTimeOffset? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (limit is < 1 or > 64) throw new ArgumentException("Use a batch limit of 1..64.");
        var now = clock ?? DateTimeOffset.UtcNow;
        var until = Expiry(now, minutes);
        using var db = Open();
        using var tx = db.BeginTransaction();
        var active = new HashSet<string>();
        using (var list = Command(db, tx, "SELECT key,claim FROM claims"))
        using (var reader = list.ExecuteReader())
            while (reader.Read())
            {
                var lease = JsonSerializer.Deserialize<ReviewClaim>(reader.GetString(1))!;
                if (lease.Profile == profile && lease.Until > now) active.Add(reader.GetString(0));
            }
        var due = new List<(string Key, InboxItem Item, string Last)>();
        foreach (var item in candidates.Where(i => !i.Stale && i.Availability == "ready" && i.State != "declined" &&
            i.Commit != null && !i.Reasons.Contains("mine") && i.Evidence.Any(e => e.Source != "session")))
        {
            var key = ReviewKey(item.Url, item.Commit!, profile);
            if (active.Contains(key)) continue;
            var receipt = Read<ReviewReceipt>(db, tx, "SELECT receipt FROM receipts WHERE key=$key", key);
            if (receipt != null && (receipt.RevisionToken == null || receipt.RevisionToken == item.Tokens?.RevisionToken)) continue;
            using var retry = Command(db, tx, "SELECT retry_at FROM retries WHERE key=$key", ("key", key));
            if (retry.ExecuteScalar() is string when && DateTimeOffset.Parse(when) > now) continue;
            using var last = Command(db, tx, "SELECT last_attempt FROM attempts WHERE key=$key", ("key", key));
            due.Add((key, item, last.ExecuteScalar() as string ?? ""));
        }
        var result = new List<ReviewClaim>();
        foreach (var candidate in due.OrderBy(x => x.Last).ThenByDescending(x => x.Item.Reasons.Contains("repository"))
            .ThenByDescending(x => x.Item.Id).DistinctBy(x => x.Key).Take(Math.Max(0, limit - active.Count)))
        {
            var item = candidate.Item;
            var claim = new ReviewClaim(item.Url, item.Commit!, profile, owner, Guid.NewGuid().ToString("N"), until, item.Tokens?.RevisionToken);
            WriteClaim(db, tx, candidate.Key, claim);
            RecordAttempt(db, tx, candidate.Key, now);
            result.Add(claim);
        }
        tx.Commit();
        return result;
    }

    private static void WriteClaim(SqliteConnection db, SqliteTransaction tx, string key, ReviewClaim value)
    {
        using var cmd = Command(db, tx, "INSERT OR REPLACE INTO claims(key,claim) VALUES($key,$payload)",
            ("key", key), ("payload", JsonSerializer.Serialize(value)));
        cmd.ExecuteNonQuery();
    }

    public object UpdateClaim(string action, string url, string commit, string profile, string owner, string leaseId,
        int minutes = 60, int retryMinutes = 0, ReviewAssessment[]? outputs = null, int filesReviewed = 0, int filesTotal = 0,
        DateTimeOffset? clock = null, string? revisionToken = null)
    {
        var now = clock ?? DateTimeOffset.UtcNow;
        var key = ReviewKey(url, commit, profile);
        using var db = Open();
        using var tx = db.BeginTransaction();
        var claim = Read<ReviewClaim>(db, tx, "SELECT claim FROM claims WHERE key=$key", key);
        if (claim == null || claim.LeaseId != leaseId || claim.Owner != owner || claim.Until <= now)
            throw new ReviewServiceException("The lease is missing, expired or owned by another run.");
        if (action == "heartbeat")
        {
            var renewed = claim with { Until = Expiry(now, minutes) };
            WriteClaim(db, tx, key, renewed);
            tx.Commit();
            return renewed;
        }
        if (action is not ("release" or "complete")) throw new ArgumentException("Unknown review operation.");
        object result = new { Released = true };
        if (action == "complete")
        {
            if (revisionToken != null && claim.RevisionToken != null && claim.RevisionToken != revisionToken)
                throw new ReviewServiceException("Discovery comparison changed. Refresh before completing this review.");
            if (outputs == null || outputs.Length == 0 || filesReviewed != filesTotal || filesTotal < 0 ||
                outputs.Any(o => string.IsNullOrWhiteSpace(o.Name) || string.IsNullOrWhiteSpace(o.Summary) || o.Status != "completed" || o.Findings < 0) ||
                outputs.Select(o => o.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputs.Length)
                throw new ArgumentException("Complete coverage and distinct, completed reviewer assessments with summaries are required.");
            var required = config.Discovery.ReviewProfiles.GetValueOrDefault(profile) ?? [];
            if (required.Except(outputs.Select(o => o.Name), StringComparer.OrdinalIgnoreCase).Any())
                throw new ArgumentException("Missing assessment for a reviewer required by the profile.");
            result = new ReviewReceipt(claim.Url, commit, profile, owner, now.ToString("O"), outputs, filesReviewed, filesTotal, claim.RevisionToken);
            using var save = Command(db, tx, "INSERT OR REPLACE INTO receipts(key,receipt) VALUES($key,$payload)",
                ("key", key), ("payload", JsonSerializer.Serialize(result)));
            save.ExecuteNonQuery();
        }
        else if (retryMinutes > 0)
        {
            using var retry = Command(db, tx, "INSERT OR REPLACE INTO retries(key,retry_at) VALUES($key,$at)",
                ("key", key), ("at", Expiry(now, retryMinutes).ToString("O")));
            retry.ExecuteNonQuery();
        }
        using var remove = Command(db, tx, "DELETE FROM claims WHERE key=$key", ("key", key));
        remove.ExecuteNonQuery();
        tx.Commit();
        return result;
    }
}
