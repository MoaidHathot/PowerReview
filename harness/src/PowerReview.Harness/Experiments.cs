namespace PowerReview.Harness;

public sealed record TrialEdit(string Path, string Content, string? Replace = null);
public sealed record ExperimentDefinition(string Recipe, string Hypothesis, TrialEdit[]? Edits = null, bool CompareBase = false);
public sealed record Measurement(string Variant, string Version, int ExitCode, long ElapsedMs, string Output);
public sealed record ExperimentResult(string Hypothesis, string Environment, Measurement[] Measurements, string? ArtifactId = null);

/// <summary>A host owns retained material. Dispose without Retain for aborted writes.</summary>
public interface IReviewArtifactStore
{
    IReviewArtifact Create(Subject subject, string runId, string kind, string? assignment = null, bool editable = false);
}

public interface IReviewArtifact : IDisposable
{
    string Id { get; }
    string Directory { get; }
    void Retain();
}

public interface IExperimentRunner
{
    Task<ExperimentResult> RunAsync(Subject subject, ExperimentDefinition experiment, CancellationToken ct);
}

/// <summary>Only the unique child belongs to the caller. Never use the shared parent as a disposable workspace.</summary>
public static class ReviewScratch
{
    public static DirectoryInfo Create(string? parent = null)
    {
        if (parent == null) return Directory.CreateTempSubdirectory("powerreviewer-");
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        var path = Path.Combine(Path.GetFullPath(parent), $"powerreviewer-{Guid.NewGuid():N}");
        return OperatingSystem.IsWindows() ? Directory.CreateDirectory(path) : Directory.CreateDirectory(path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
