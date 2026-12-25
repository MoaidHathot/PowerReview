using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;

namespace PowerReview.Core.Store;

/// <summary>
/// Persists and retrieves review sessions as JSON files on disk.
/// Thread-safe via file locking for concurrent access from multiple tools.
/// </summary>
public sealed partial class SessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _sessionsDir;
    private readonly PowerReviewConfig? _config;
    public string Workspace { get; } = "default";
    public ReviewOrigin Origin { get; } = new();

    /// <summary>
    /// Number of times a transient file-system error (a read racing a concurrent
    /// atomic replace, or a temp/rename collision) is retried before giving up.
    /// </summary>
    private const int TransientIoRetries = 5;

    private const int TransientIoDelayMs = 25;

    public SessionStore(PowerReviewConfig config)
    {
        _config = config;
        Workspace = config.Workspace;
        Origin = config.Origin;
        _sessionsDir = ConfigLoader.GetSessionsDir(config);
    }

    public SessionStore(string sessionsDir)
    {
        _sessionsDir = sessionsDir;
    }

    /// <summary>
    /// Get the full path to a session file.
    /// </summary>
    public string GetSessionPath(string sessionId)
    {
        ValidateId(sessionId);
        return Path.Combine(_sessionsDir, $"{sessionId}.json");
    }

    private static void ValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/') || id.Contains('\\') || id.Contains(':') || id is "." or "..")
            throw new ArgumentException("Expected a session ID, not a path.");
    }

    /// <summary>
    /// Save a session to disk with an atomic write.
    /// Updates the session's updated_at timestamp.
    ///
    /// Writers to the same session are serialized with a dedicated write-lock
    /// file (distinct from the public <see cref="AcquireLock"/>, so callers that
    /// already hold that lock don't deadlock). Serializing is required because on
    /// Windows two concurrent <c>File.Move(overwrite:true)</c> calls targeting the
    /// same destination throw <see cref="UnauthorizedAccessException"/>. The temp
    /// file name is also unique per write, and the rename is retried on transient
    /// sharing errors (a concurrent reader momentarily holding the destination).
    /// </summary>
    public void Save(ReviewSession session) => Save(session, null);

    internal void SaveDrafts(ReviewSession session, IEnumerable<string> ids, int events = 0, bool archive = false) =>
        Save(session, new(session.Revision, session.UpdatedAt, ids.ToArray(), session.History.Count - events, false, archive));

    internal void SaveProgress(ReviewSession session, int historyStart) =>
        Save(session, new(session.Revision, session.UpdatedAt, [], historyStart, true, false));

    private void Save(ReviewSession session, SessionEdit? edit)
    {
        if (session.Revision > 0 && session.Workspace != Workspace)
            throw new InvalidOperationException("Cannot save another workspace's session.");
        session.Workspace = Workspace;
        session.NormalizeDraftOperations();
        session.LastChange = edit;
        session.Revision++;
        session.UpdatedAt = DateTime.UtcNow.ToString("o");
        // Attribute only new events. A migration or later writer must not
        // claim authorship of events loaded from another process.
        for (var i = session.PriorEvents; i < session.History.Count; i++)
        {
            var e = session.History[i];
            var actor = e.ActorType ?? e.Actor?.ToLowerInvariant() switch
            {
                "ai" => "ai", "user" or "human" => "human", _ => null,
            };
            session.History[i] = e with { ActorType = actor, Origin = e.Origin ?? Origin, Workspace = Workspace, Revision = session.Revision };
        }
        session.PriorEvents = session.History.Count;
        session.Metadata = ReviewMetadata.FromSession(session);

        Directory.CreateDirectory(_sessionsDir);

        var path = GetSessionPath(session.Id);
        // Unique temp name: avoids collisions between concurrent writers that
        // would otherwise share "{path}.tmp".
        var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var stream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, session, JsonOptions);

            // Serialize the replace against other writers of the same session.
            using var writeLock = AcquireWriteLock(path);
            MoveWithRetry(tmpPath, path);
        }
        catch
        {
            // Cleanup temp file on failure
            try { File.Delete(tmpPath); } catch { /* best effort */ }
            throw;
        }
    }

    private static SessionFileLock AcquireWriteLock(string sessionPath)
        => SessionFileLock.Acquire(Path.ChangeExtension(sessionPath, ".wlock"), TimeSpan.FromSeconds(10));

    /// <summary>
    /// Load a session from disk by ID.
    ///
    /// Reads are resilient to a concurrent <see cref="Save"/> replacing the file:
    /// a transient sharing error or a partial/invalid JSON read (possible only in
    /// a narrow window on some platforms) is retried briefly before failing. A
    /// file that disappears between existence check and read is treated as
    /// "not found".
    /// </summary>
    /// <returns>The session, or null if not found.</returns>
    public ReviewSession? Load(string sessionId) => ReadWithRetry<ReviewSession>(GetSessionPath(sessionId), ReadSession);

    // Never cache the mutable session graph. Match a derived view against the
    // open snapshot, so a concurrent replacement cannot pair data with the
    // next writer's change stamp.
    internal T? ReadView<T>(string id, Func<string, T?> lookup, Func<string, ReviewSession, T> create) where T : class =>
        ReadWithRetry<T>(GetSessionPath(id), stream =>
        {
            var stamp = SessionFileStamp.Read(stream);
            return lookup(stamp) ?? (ReadSession(stream) is { } session ? create(stamp, session) : null);
        });

    private ReviewSession? ReadSession(FileStream stream)
    {
        var session = JsonSerializer.Deserialize<ReviewSession>(stream, JsonOptions);
        if (session == null)
            return null;

        if (session.Workspace != Workspace) throw new InvalidDataException("Session workspace does not match its store.");
        session.PriorEvents = session.History.Count;

        // Run migration if needed
        if (session.Version < ReviewSession.CurrentVersion)
        {
            session = SessionMigration.Migrate(session);
            // Persist on the next mutation. A read must not overwrite a concurrent edit.
        }
        else
        {
            session.Metadata = ReviewMetadata.FromSession(session);
        }

        return session;
    }

    /// <summary>
    /// Read and deserialize a session file, retrying transient I/O and parse
    /// failures that can occur when the file is concurrently replaced.
    /// </summary>
    private static T? ReadWithRetry<T>(string path, Func<FileStream, T?> read) where T : class
    {
        Exception? lastTransient = null;

        for (var attempt = 0; attempt <= TransientIoRetries; attempt++)
        {
            // A burst of Windows ReplaceFile calls can collide with every timed
            // retry. After a sharing/lock violation, take the writer's short-lived
            // replace lock for the snapshot. Uncontended reads stay lock-free.
            using var readLock = OperatingSystem.IsWindows() && lastTransient is IOException io && (io.HResult & 0xffff) is 32 or 33
                ? AcquireWriteLock(path) : null;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length == 0) return null;
                try
                {
                    return read(stream);
                }
                catch (JsonException)
                {
                    // Retain the legacy empty/whitespace file behavior without
                    // allocating a UTF-16 copy on successful reads.
                    stream.Position = 0;
                    using var reader = new StreamReader(stream);
                    int c;
                    while ((c = reader.Read()) != -1)
                        if (!char.IsWhiteSpace((char)c)) throw;
                    return null;
                }
            }
            catch (FileNotFoundException)
            {
                // Deleted between open attempts (TOCTOU) — treat as not found.
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Likely racing a concurrent atomic replace; back off and retry.
                lastTransient = ex;
                if (attempt < TransientIoRetries)
                    Thread.Sleep(TransientIoDelayMs);
            }
        }

        // Exhausted retries — surface the last transient error.
        throw lastTransient ?? new IOException($"Failed to read session file: {path}");
    }

    private static void MoveWithRetry(string sourcePath, string destPath)
    {
        Exception? last = null;
        for (var attempt = 0; attempt <= TransientIoRetries; attempt++)
        {
            try
            {
                ReplaceOrMove(sourcePath, destPath);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Destination momentarily held open by a concurrent reader, or a
                // transient sharing conflict. Wait briefly and try again.
                last = ex;
                if (attempt < TransientIoRetries)
                    Thread.Sleep(TransientIoDelayMs);
            }
        }

        throw last ?? new IOException($"Failed to move session file into place: {destPath}");
    }

    /// <summary>
    /// Atomically put <paramref name="sourcePath"/> in place at
    /// <paramref name="destPath"/>. When the destination already exists, use
    /// <see cref="File.Replace(string, string, string?)"/> which (via the Win32
    /// <c>ReplaceFile</c> API) can replace a file even while readers have it open
    /// — unlike <see cref="File.Move(string, string, bool)"/>, which fails with
    /// ACCESS_DENIED on Windows if the target is open. Falls back to a move when
    /// the destination doesn't exist yet.
    /// </summary>
    private static void ReplaceOrMove(string sourcePath, string destPath)
    {
        if (!File.Exists(destPath))
        {
            try
            {
                File.Move(sourcePath, destPath, overwrite: false);
                return;
            }
            catch (IOException) when (File.Exists(destPath))
            {
                // Another writer created it first; fall through to Replace.
            }
        }

        // ReplaceFile requires the destination to exist and replaces it in place,
        // tolerating readers that opened it with FILE_SHARE_DELETE.
        File.Replace(sourcePath, destPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
    }

    /// <summary>
    /// Delete a session file.
    /// </summary>
    /// <returns>True if the file was deleted, false if it didn't exist.</returns>
    public bool Delete(string sessionId)
    {
        var path = GetSessionPath(sessionId);
        if (!File.Exists(path))
            return false;

        File.Delete(path);
        if (_config?.Artifacts.CleanupOnDelete == true)
            new ReviewArtifacts(_config).Inspect(sessionId, clean: true);
        return true;
    }

    /// <summary>
    /// List all saved sessions with summary information.
    /// </summary>
    public List<SessionSummary> List()
    {
        var summaries = Projections().Select(row => row.Summary.Copy(Workspace)).ToList();
        summaries.Sort((a, b) => string.Compare(b.UpdatedAt, a.UpdatedAt, StringComparison.Ordinal));
        return summaries;
    }

    /// <summary>
    /// Delete all session files.
    /// </summary>
    /// <returns>Number of files deleted.</returns>
    public int Clean()
    {
        if (!Directory.Exists(_sessionsDir))
            return 0;

        var files = Directory.GetFiles(_sessionsDir, "*.json");
        int deleted = 0;
        foreach (var file in files)
        {
            try
            {
                var id = Path.GetFileNameWithoutExtension(file);
                using var gate = AcquireLock(id);
                if (Delete(id)) deleted++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* best effort */ }
        }
        lock (_indexLock)
        {
            _rows.Clear();
            _initialized = false;
            try { File.Delete(IndexFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return deleted;
    }

    /// <summary>
    /// Acquire a file lock on a session for concurrent access.
    /// Use with 'using' statement.
    /// </summary>
    public SessionFileLock AcquireLock(string sessionId, TimeSpan? timeout = null)
    {
        ValidateId(sessionId);
        return SessionFileLock.Acquire(
            Path.Combine(_sessionsDir, $"{sessionId}.lock"),
            timeout ?? TimeSpan.FromSeconds(5));
    }
}

/// <summary>
/// Summary of a session for listing purposes.
/// </summary>
public sealed class SessionSummary
{
    internal SessionSummary Copy(string workspace)
    {
        var copy = (SessionSummary)MemberwiseClone();
        copy.Workspace = workspace;
        return copy;
    }
    public string Workspace { get; set; } = "default";
    public string Id { get; set; } = "";
    public int PrId { get; set; }
    public string PrTitle { get; set; } = "";
    public string? Author { get; set; }
    public string? AuthorId { get; set; }
    public bool? IsDraft { get; set; }
    public int? Iteration { get; set; }
    public string? Source { get; set; }
    public string? SyncedAt { get; set; }
    public string? PrCreatedAt { get; set; }
    public string? MyId { get; set; }
    public int? MyVote { get; set; }
    public Reviewer[] Reviewers { get; set; } = [];
    public long Revision { get; set; }
    public bool Mine { get; set; }
    public int Unread { get; set; }
    public string PrUrl { get; set; } = "";
    public PullRequestStatus PrStatus { get; set; }
    public ProviderType ProviderType { get; set; }
    public string Organization { get; set; } = "";
    public string Project { get; set; } = "";
    public string Repository { get; set; } = "";
    public int DraftCount { get; set; }
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

/// <summary>
/// File-based lock for concurrent session access.
/// </summary>
public sealed class SessionFileLock : IDisposable
{
    private FileStream? _lockStream;
    private readonly string _lockPath;

    private SessionFileLock(string lockPath, FileStream lockStream)
    {
        _lockPath = lockPath;
        _lockStream = lockStream;
    }

    public static SessionFileLock Acquire(string lockPath, TimeSpan timeout)
    {
        var dir = Path.GetDirectoryName(lockPath);
        if (dir != null) Directory.CreateDirectory(dir);

        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                var stream = new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.DeleteOnClose);

                return new SessionFileLock(lockPath, stream);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && DateTime.UtcNow < deadline)
            {
                // Held by another process, or momentarily mid-delete (DeleteOnClose
                // can briefly surface as UnauthorizedAccess on Windows). Retry until
                // the deadline.
                Thread.Sleep(50);
            }
        }
    }

    public void Dispose()
    {
        if (_lockStream != null)
        {
            _lockStream.Dispose();
            _lockStream = null;
        }
    }
}
