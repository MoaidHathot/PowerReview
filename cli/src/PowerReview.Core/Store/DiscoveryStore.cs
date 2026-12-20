using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReview.Core.Store;

/// <summary>Independent of review sessions. A snapshot and its events commit together.</summary>
public sealed partial class DiscoveryStore(PowerReviewConfig config)
{
    private readonly string _file = Path.Combine(ConfigLoader.GetWorkspaceDir(config), "discovery", "inbox.db");
    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = _file, Pooling = false, DefaultTimeout = 10 }.ToString());
        try
        {
            connection.Open();
            using var initialize = connection.CreateCommand();
            initialize.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS projects (
                    channel TEXT, org TEXT COLLATE NOCASE, project TEXT COLLATE NOCASE, owner TEXT, version INTEGER, snapshot TEXT,
                    PRIMARY KEY(channel,org,project));
                CREATE TABLE IF NOT EXISTS events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, channel TEXT, org TEXT COLLATE NOCASE, project TEXT COLLATE NOCASE,
                    owner TEXT, url TEXT COLLATE NOCASE, event TEXT, acknowledged INTEGER DEFAULT 0);
                CREATE INDEX IF NOT EXISTS event_cursor ON events(channel,id);
                CREATE TABLE IF NOT EXISTS claims (key TEXT PRIMARY KEY, claim TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS receipts (key TEXT PRIMARY KEY, receipt TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS retries (key TEXT PRIMARY KEY, retry_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS attempts (key TEXT PRIMARY KEY, last_attempt TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS work_units(id TEXT PRIMARY KEY,resource TEXT,scope TEXT,payload TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS work_resource ON work_units(resource,scope);
                CREATE TABLE IF NOT EXISTS work_history(seq INTEGER PRIMARY KEY,work_id TEXT,payload TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS work_attempts ON work_history(work_id,seq);
                """;
            initialize.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue("$" + key, value ?? DBNull.Value);
        return cmd;
    }

    internal List<ProjectSnapshot> Load(string channel, string? org = null, string? project = null)
    {
        if (!File.Exists(_file)) return [];
        using var db = Open();
        using var cmd = Command(db, null, """
            SELECT snapshot FROM projects WHERE channel=$channel AND ($org IS NULL OR org=$org) AND ($project IS NULL OR project=$project)
            """, ("channel", channel), ("org", org), ("project", project));
        using var reader = cmd.ExecuteReader();
        var results = new List<ProjectSnapshot>();
        while (reader.Read()) results.Add(JsonSerializer.Deserialize<ProjectSnapshot>(reader.GetString(0))!);
        return results;
    }

    internal void Commit(string channel, ProjectSnapshot old, ProjectSnapshot next)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        next.Version = old.Version + 1;
        var byUrl = next.Items.Values.ToDictionary(i => i.Url);
        foreach (var evt in DiscoveryState.Changes(old, next))
        {
            using var append = Command(db, tx, """
                INSERT INTO events(channel,org,project,owner,url,event) VALUES($channel,$org,$project,$owner,$url,$event) RETURNING id
                """, ("channel", channel), ("org", next.Organization), ("project", next.Project), ("owner", next.Owner),
                ("url", evt.Url), ("event", JsonSerializer.Serialize(evt)));
            var id = (long)append.ExecuteScalar()!;
            if (evt.Type == "mentioned")
            {
                var mentions = byUrl[evt.Url].Mentions;
                var index = Array.FindIndex(mentions, m => m.ThreadId == evt.ThreadId && m.CommentId == evt.CommentId);
                mentions[index] = mentions[index] with { EventId = id };
            }
        }
        using var save = Command(db, tx, """
            INSERT INTO projects(channel,org,project,owner,version,snapshot) VALUES($channel,$org,$project,$owner,$version,$snapshot)
            ON CONFLICT(channel,org,project) DO UPDATE SET owner=$owner,version=$version,snapshot=$snapshot WHERE projects.version=$previous
            """, ("channel", channel), ("org", next.Organization), ("project", next.Project), ("owner", next.Owner),
            ("version", next.Version), ("previous", old.Version), ("snapshot", JsonSerializer.Serialize(next)));
        if (save.ExecuteNonQuery() == 0) throw new InvalidOperationException("A newer discovery snapshot has already been saved; refresh again.");
        tx.Commit();
    }

    public (long Cursor, List<DiscoveryEvent> Events) Events(long since, string channel = "default", string? org = null,
        string? project = null, bool unacknowledged = false, int limit = 500, string? url = null)
    {
        if (since < 0 || limit is < 1 or > 5000) throw new ArgumentException("Use a nonnegative cursor and a limit of 1..5000.");
        if (!File.Exists(_file)) return (since, []);
        using var db = Open();
        using var cmd = Command(db, null, """
            SELECT e.id,e.event,e.acknowledged FROM events e JOIN projects p USING(channel,org,project,owner)
            WHERE e.channel=$channel AND e.id>$since AND ($org IS NULL OR e.org=$org) AND ($project IS NULL OR e.project=$project)
            AND ($url IS NULL OR e.url=$url) AND ($unread=0 OR e.acknowledged=0) ORDER BY e.id LIMIT $limit
            """, ("channel", channel), ("since", since), ("org", org), ("project", project), ("url", url), ("unread", unacknowledged), ("limit", limit));
        using var reader = cmd.ExecuteReader();
        var events = new List<DiscoveryEvent>();
        while (reader.Read()) events.Add(JsonSerializer.Deserialize<DiscoveryEvent>(reader.GetString(1))! with
        { Id = reader.GetInt64(0), Acknowledged = reader.GetBoolean(2) });
        return (events.LastOrDefault()?.Id ?? since, events);
    }

    internal long Cursor(string channel)
    {
        if (!File.Exists(_file)) return 0;
        using var db = Open();
        using var cmd = Command(db, null, "SELECT COALESCE(MAX(id),0) FROM events WHERE channel=$channel", ("channel", channel));
        return (long)cmd.ExecuteScalar()!;
    }

    public bool Acknowledge(long id, string channel = "default")
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = Command(db, tx, "UPDATE events SET acknowledged=1 WHERE channel=$channel AND id=$id AND acknowledged=0 RETURNING event",
            ("channel", channel), ("id", id));
        if (cmd.ExecuteScalar() is not string json) return false;
        var evt = JsonSerializer.Deserialize<DiscoveryEvent>(json)!;
        if (evt.Type == "mentioned")
        {
            using var select = Command(db, tx, "SELECT p.snapshot FROM projects p JOIN events e USING(channel,org,project,owner) WHERE e.id=$id", ("id", id));
            if (select.ExecuteScalar() is string cached)
            {
                var snapshot = JsonSerializer.Deserialize<ProjectSnapshot>(cached)!;
                var item = snapshot.Items.Values.FirstOrDefault(i => i.Url == evt.Url);
                if (item != null)
                {
                    snapshot.Items[item.Id] = item with
                    {
                        Mentions = item.Mentions.Select(m => m.EventId == id
                        ? m with { Acknowledged = true } : m).ToArray()
                    };
                    snapshot.Version++;
                    using var update = Command(db, tx, "UPDATE projects SET snapshot=$snapshot,version=$version WHERE channel=$channel AND org=$org AND project=$project",
                        ("snapshot", JsonSerializer.Serialize(snapshot)), ("version", snapshot.Version), ("channel", channel), ("org", snapshot.Organization), ("project", snapshot.Project));
                    update.ExecuteNonQuery();
                }
            }
        }
        tx.Commit();
        return true;
    }
}
