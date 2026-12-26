using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PowerReview.Harness;

public sealed record TrialEdit(string Path, string Content, string? Replace = null);
public sealed record ExperimentDefinition(string Recipe, string Hypothesis, TrialEdit[]? Edits = null, bool CompareBase = false);
/// <param name="Problem">Why the program never answered: packages, build, syntax, start or time. An exit code alone looks like a result.</param>
public sealed record Measurement(string Variant, string Version, int ExitCode, long ElapsedMs, string Output,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Problem = null)
{
    /// <summary>Reads the same from the output, also for trials recorded before this was noted.</summary>
    public static string? ProblemOf(int exitCode, string output)
    {
        if (exitCode == 0) return null;
        // Windows' own codes for a program it couldn't load or initialize.
        if (unchecked((uint)exitCode) is 0xC0000135 or 0xC0000142) return "start";
        // PowerShell breaks its messages into lines anywhere. Version 7 also draws a bar in front of each.
        var text = Regex.Replace(output, @"[\s|]+", " ");
        bool Says(params string[] words) => words.Any(word => text.Contains(word, StringComparison.Ordinal));
        if (Says("error NU1", "ModuleNotFoundError:", "ERR_MODULE_NOT_FOUND", "no valid module file was found in any module directory")) return "packages";
        if (Says("The build failed. Fix the build errors and run again.")) return "build";
        // Python and Node report the same error for text a running program reads. Then it can be the very thing it tests.
        bool running = Says("Traceback (most recent call last)") || Regex.IsMatch(text, @"\bat (?:[^()]*\()?(?!node:)[^\s()]+:\d+:\d+");
        return Says("ParserError:") || Says("SyntaxError:", "IndentationError:", "TabError:") && !running ? "syntax" : null;
    }
}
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
