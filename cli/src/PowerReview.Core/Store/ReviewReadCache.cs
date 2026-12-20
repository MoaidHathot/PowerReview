using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Services;

namespace PowerReview.Core.Store;

public enum ReadFreshness { CachedOnly, PreferCached, Refresh, ForceRefresh }

public sealed record ReadOptions(ReadFreshness Freshness = ReadFreshness.Refresh, int MaxAgeSeconds = 30)
{
    public static ReadOptions Parse(string? mode, int? age = null) => new(mode switch
    {
        "cached" or "cached-only" => ReadFreshness.CachedOnly,
        "prefer-cached" => ReadFreshness.PreferCached,
        null or "refresh" => ReadFreshness.Refresh,
        "force" or "force-refresh" => ReadFreshness.ForceRefresh,
        _ => throw new ArgumentException("Use cached, prefer-cached, refresh or force-refresh."),
    }, age is < 0 ? throw new ArgumentException("Maximum age must be nonnegative.") : age ?? 30);
}

/// <summary>Only for reproducible reads. Values are serialized so callers cannot mutate each other's observations.</summary>
internal sealed class ReviewReadCache
{
    private readonly ReviewCacheConfig _options;
    private readonly string _root;
    private readonly TimeProvider _clock;
    private readonly Lock _memoryLock = new();
    private readonly Dictionary<string, Entry> _memory = [];
    private readonly SemaphoreSlim[] _stripes = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();
    private long _size;
    private sealed record Entry(long At, byte[] Payload, object? TextValue = null, long TextBytes = 0)
    {
        public long Size => TextBytes + Payload.Length;
    }

    public ReviewReadCache(PowerReviewConfig config, TimeProvider? clock = null)
    {
        _options = config.Cache;
        if (_options.MemoryLimitMb < 0 || _options.DiskLimitMb < 0 || _options.RetentionDays is < 1 or > 3650 || string.IsNullOrWhiteSpace(_options.Scope))
            throw new ArgumentException("Expected nonnegative cache limits, a scope and retention_days in 1..3650.");
        _clock = clock ?? TimeProvider.System;
        _root = Path.Combine(ConfigLoader.GetDataDir(config), "cache", DiscoveryState.Hash(_options.Scope));
    }

    private bool Disk => _options.SharedAcrossProcesses && _options.DiskLimitMb > 0;
    private long Now => _clock.GetUtcNow().UtcTicks;
    private long Earliest => Now - TimeSpan.FromDays(_options.RetentionDays).Ticks;
    private static bool StorageError(Exception ex) => ex is SqliteException or IOException or UnauthorizedAccessException;

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(_root);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(_root, "reads.db"), Pooling = false, DefaultTimeout = 2 }.ToString());
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS entries(k TEXT PRIMARY KEY, at INTEGER NOT NULL, payload BLOB NOT NULL);
                CREATE INDEX IF NOT EXISTS by_age ON entries(at);
                """;
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private Entry? Load(string key, long after, bool immutable)
    {
        if (immutable || !Disk)
        {
            lock (_memoryLock)
                if (_memory.TryGetValue(key, out var hit) && hit.At >= after && hit.At <= Now) return hit;
        }
        if (!Disk) return null;
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT at,payload FROM entries WHERE k=$k AND at BETWEEN $start AND $end AND length(payload)<=$max";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$start", after);
            cmd.Parameters.AddWithValue("$end", Now);
            cmd.Parameters.AddWithValue("$max", _options.DiskLimitMb * 1048576L);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            var row = new Entry(reader.GetInt64(0), (byte[])reader[1]);
            return row;
        }
        catch (Exception ex) when (StorageError(ex)) { return null; }
    }

    private void Remember(string key, Entry entry, object value)
    {
        var limit = _options.MemoryLimitMb * 1048576L;
        // Keep only one representation at L1. Text is immutable; mutable
        // discussion graphs and line lists always get a private deserialization.
        var text = value switch { string str => str, GitObjectReader.Blob { Text: { } blob, Window: null } => blob, _ => null };
        if (text != null) entry = new(entry.At, [], value, 2L * text.Length + 64);
        if (entry.Size > limit) return;
        lock (_memoryLock)
        {
            if (_memory.Remove(key, out var old)) _size -= old.Size;
            while (_memory.Count >= 1024 || _size + entry.Size > limit)
            {
                var victim = _memory.MinBy(x => x.Value.At);
                _size -= victim.Value.Size;
                _memory.Remove(victim.Key);
            }
            _memory.Add(key, entry);
            _size += entry.Size;
        }
    }

    private void Store(string key, Entry entry, bool immutable, object value)
    {
        if (immutable || !Disk) Remember(key, entry, value);
        var limit = _options.DiskLimitMb * 1048576L;
        if (!Disk || entry.Payload.Length > limit) return;
        try
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM entries WHERE at<$start;
                INSERT OR REPLACE INTO entries VALUES($k,$at,$payload);
                DELETE FROM entries WHERE k IN (
                    SELECT k FROM (SELECT k, sum(length(payload)) OVER (ORDER BY at DESC, rowid DESC) AS bytes FROM entries)
                    WHERE bytes>$limit);
                """;
            cmd.Parameters.AddWithValue("$start", Earliest);
            cmd.Parameters.AddWithValue("$at", entry.At);
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$payload", entry.Payload);
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        catch (Exception ex) when (StorageError(ex)) { /* best-effort acceleration */ }
    }

    // A process exit releases the OS lock. No SQLite transaction spans Git or network I/O.
    private async Task<FileStream?> ReserveAsync(string key, CancellationToken ct)
    {
        if (!Disk) return null;
        var path = Path.Combine(_root, key + ".lock");
        try
        {
            Directory.CreateDirectory(_root);
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
                catch (IOException) when (attempt < 600 && File.Exists(path)) { await Task.Delay(25, ct); }
            }
        }
        catch (Exception ex) when (StorageError(ex)) { return null; }
    }

    internal async Task<T> ReadAsync<T>(object identity, Func<CancellationToken, Task<T>> fetch, CancellationToken ct,
        ReadOptions? options = null, Func<T, bool>? cacheable = null) where T : class
    {
        ct.ThrowIfCancellationRequested();
        var immutable = options == null;
        var mode = options?.Freshness ?? ReadFreshness.PreferCached;
        if (!_options.Enabled || (!Disk && _options.MemoryLimitMb == 0))
            return mode == ReadFreshness.CachedOnly ? throw new ReviewServiceException("No cached value.") : await fetch(ct);
        var key = DiscoveryState.Hash(new { version = 1, type = typeof(T).FullName, identity });
        var after = mode switch
        {
            ReadFreshness.Refresh => Now,
            ReadFreshness.PreferCached when !immutable => Math.Max(Earliest, Now - TimeSpan.FromSeconds(options!.MaxAgeSeconds).Ticks),
            _ => Earliest,
        };
        T? Lookup()
        {
            if (mode == ReadFreshness.ForceRefresh || Load(key, after, immutable) is not { } entry) return null;
            if (entry.TextValue is T text) return text;
            try
            {
                var value = JsonSerializer.Deserialize<T>(entry.Payload);
                if (value != null && immutable && Disk)
                {
                    lock (_memoryLock)
                        if (!_memory.TryGetValue(key, out var hit) || hit.At < entry.At) Remember(key, entry, value);
                }
                return value;
            }
            catch (JsonException) { return null; }
        }
        if (Lookup() is { } hit) return hit;
        if (mode == ReadFreshness.CachedOnly) throw new ReviewServiceException("No cached value.");
        var gate = _stripes[(uint)key.GetHashCode() % _stripes.Length];
        await gate.WaitAsync(ct);
        try
        {
            using var file = await ReserveAsync(key, ct);
            if (Lookup() is { } filled) return filled;
            var value = await fetch(ct);
            ct.ThrowIfCancellationRequested();
            if (cacheable?.Invoke(value) != false) Store(key, new(Now, JsonSerializer.SerializeToUtf8Bytes(value)), immutable, value);
            return value;
        }
        finally { gate.Release(); }
    }
}
