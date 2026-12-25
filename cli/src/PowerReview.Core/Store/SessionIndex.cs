using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerReview.Core.Models;

namespace PowerReview.Core.Store;

public sealed partial class SessionStore
{
    // Only materialize fields needed for selection, listing and conditional
    // reads. Session JSON remains authoritative, including after a crash between
    // an atomic replacement and the next reconciliation.
    private sealed record PrHeader(int Id, string Title, string Url, PullRequestStatus Status, PersonIdentity? Author,
        string? CreatedAt, Reviewer[]? Reviewers, bool IsDraft);
    private sealed record ThreadHeader(ReplyDeltas? Unread, string? SyncedAt);
    private sealed record OperationHeader(DraftStatus Status);
    private sealed record FixHeader(string? Path);
    private sealed record Header(string Id, ProviderInfo Provider, PrHeader PullRequest, GitInfo? Git, FixHeader? FixWorktree,
        Dictionary<string, OperationHeader>? DraftOperations, string CreatedAt, string UpdatedAt, long Revision,
        ThreadHeader? Threads, LocalIdentity? LocalIdentity, IterationMeta? Iteration, VoteValue? Vote);
    internal sealed record Projection(SessionSummary Summary, long Revision, string? Repo, string? Worktree, string? Fix, string Stamp);

    private readonly Lock _indexLock = new();
    private readonly Dictionary<string, Projection> _rows = new(StringComparer.Ordinal);
    private bool _initialized;
    private bool _dirty;
    private string IndexFile => Path.Combine(_sessionsDir, ".index", "summaries.db");

    internal sealed record VersionHeader(long Revision, string UpdatedAt);

    // Newly written snapshots put both fields first. Never depend on JSON
    // ordering in imported/legacy files: fall back to the streaming projection.
    internal VersionHeader? VersionOf(string id)
    {
        var result = ReadWithRetry<VersionHeader>(GetSessionPath(id), stream =>
        {
            Span<byte> prefix = stackalloc byte[256];
            int size = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
            if (size == 0 || prefix[0] != '{') return null;
            var reader = new Utf8JsonReader(prefix[..size], isFinalBlock: false, state: default);
            if (reader.Read() && reader.TokenType == JsonTokenType.StartObject &&
                reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("revision") &&
                reader.Read() && reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var revision) &&
                reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("updated_at") &&
                reader.Read() && reader.TokenType == JsonTokenType.String)
                return new(revision, reader.GetString()!);
            return null;
        });
        if (result != null) return result;
        return Project(id) is { } row ? new(row.Revision, row.Summary.UpdatedAt) : null;
    }

    // Rows indexed by an older release lack newer fields. Read those sessions again.
    private static bool Current(Projection row) =>
        row.Summary.PrCreatedAt != null && row.Summary.IsDraft != null && row.Summary.Revision == row.Revision;

    private static Projection? Project(string path, Projection? previous) => ReadWithRetry<Projection>(path, stream =>
    {
        // Stamp and projection refer to the SAME file handle, even if another
        // client replaces the path between these two operations.
        var stamp = SessionFileStamp.Read(stream);
        if (previous?.Stamp == stamp && Current(previous)) return previous;
        var h = JsonSerializer.Deserialize<Header>(stream, JsonOptions);
        if (h?.PullRequest is not { } pr || h.Provider == null || h.Id != Path.GetFileNameWithoutExtension(path)) return null;
        var summary = new SessionSummary
        {
            Id = h.Id, PrId = pr.Id, PrTitle = pr.Title, PrUrl = pr.Url, PrStatus = pr.Status, IsDraft = pr.IsDraft,
            Author = pr.Author?.Name ?? "", AuthorId = pr.Author?.Id, Iteration = h.Iteration?.Id, Source = h.Iteration?.SourceCommit,
            SyncedAt = h.Threads?.SyncedAt, Revision = h.Revision,
            PrCreatedAt = pr.CreatedAt ?? "", Reviewers = pr.Reviewers ?? [], MyId = h.LocalIdentity?.Id,
            MyVote = h.Vote.HasValue ? (int)h.Vote : pr.Reviewers?.FirstOrDefault(r => r.Id != null && r.Id == h.LocalIdentity?.Id)?.Vote,
            Mine = h.LocalIdentity?.Id is { Length: > 0 } me && string.Equals(me, pr.Author?.Id, StringComparison.OrdinalIgnoreCase),
            Unread = (h.Threads?.Unread?.ReplyToHuman.Count ?? 0) + (h.Threads?.Unread?.ReplyToAi.Count ?? 0),
            ProviderType = h.Provider.Type, Organization = h.Provider.Organization,
            Project = h.Provider.Project, Repository = h.Provider.Repository,
            DraftCount = h.DraftOperations?.Values.Count(o => o.Status != DraftStatus.Submitted) ?? 0,
            CreatedAt = h.CreatedAt, UpdatedAt = h.UpdatedAt,
        };
        return new(summary, h.Revision, h.Git?.RepoPath, h.Git?.WorktreePath, h.FixWorktree?.Path, stamp);
    });

    // A single-ID lookup never opens SQLite or scans unrelated files.
    internal Projection? Project(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))) return null;
        lock (_indexLock)
        {
            var prior = _rows.GetValueOrDefault(id);
            var row = Project(GetSessionPath(id), prior);
            _dirty |= !ReferenceEquals(prior, row);
            if (row != null) _rows[id] = row;
            else _rows.Remove(id);
            return row;
        }
    }

    internal Projection[] Projections()
    {
        if (!Directory.Exists(_sessionsDir)) return [];
        lock (_indexLock)
        {
            if (!_initialized) ReadIndex();
            var changed = _dirty || !_initialized || !File.Exists(IndexFile);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (path, stamp) in SessionFileStamp.Enumerate(_sessionsDir))
            {
                try
                {
                    var id = Path.GetFileNameWithoutExtension(path);
                    var prior = _rows.GetValueOrDefault(id);
                    var row = stamp != null && prior?.Stamp == stamp && Current(prior)
                        ? prior : Project(path, prior);
                    if (row == null) continue;
                    seen.Add(id);
                    _rows[id] = row;
                    changed |= !ReferenceEquals(row, prior);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Ignore unreadable sessions, including previously indexed rows.
                }
            }
            foreach (var missing in _rows.Keys.Where(k => !seen.Contains(k)).ToArray())
            {
                _rows.Remove(missing);
                changed = true;
            }
            if (changed) WriteIndex();
            return _rows.Values.ToArray();
        }
    }

    private SqliteConnection OpenIndex()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IndexFile)!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = IndexFile, Pooling = false, DefaultTimeout = 1 }.ToString());
        try
        {
            db.Open();
            using var create = db.CreateCommand();
            create.CommandText = "CREATE TABLE IF NOT EXISTS summaries_v1(id TEXT PRIMARY KEY, projection TEXT NOT NULL)";
            create.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private void ReadIndex()
    {
        if (!File.Exists(IndexFile)) return;
        try
        {
            using var db = OpenIndex();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id, projection FROM summaries_v1";
            using var rows = cmd.ExecuteReader();
            while (rows.Read())
            {
                var id = rows.GetString(0);
                var row = JsonSerializer.Deserialize<Projection>(rows.GetString(1));
                if (row?.Summary?.Id == id) _rows.TryAdd(id, row);
            }
            _initialized = true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26) // corrupt or not a database
        {
            try { File.Delete(IndexFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or JsonException) { }
    }

    private void WriteIndex()
    {
        try
        {
            using var db = OpenIndex();
            using var tx = db.BeginTransaction();
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM summaries_v1";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "INSERT INTO summaries_v1 VALUES ($id, $projection)";
            var id = cmd.Parameters.Add("$id", SqliteType.Text);
            var content = cmd.Parameters.Add("$projection", SqliteType.Text);
            foreach (var row in _rows.Values)
            {
                id.Value = row.Summary.Id;
                content.Value = JsonSerializer.Serialize(row);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            _initialized = true;
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Read-only directories, busy databases and interrupted builds are
            // harmless. Never make a successful JSON mutation depend on SQLite.
        }
    }
}
