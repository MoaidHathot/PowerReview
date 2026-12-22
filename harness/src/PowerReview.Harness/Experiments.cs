namespace PowerReview.Harness;

public sealed record TrialEdit(string Path, string Content, string? Replace = null);
public sealed record ExperimentDefinition(string Recipe, string Hypothesis, TrialEdit[]? Edits = null, bool CompareBase = false);
public sealed record Measurement(string Variant, string Version, int ExitCode, long ElapsedMs, string Output);
public sealed record ExperimentResult(string Hypothesis, string Environment, Measurement[] Measurements);

public interface IExperimentRunner
{
    Task<ExperimentResult> RunAsync(Subject subject, ExperimentDefinition experiment, CancellationToken ct);
}
