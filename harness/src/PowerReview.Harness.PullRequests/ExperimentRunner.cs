using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Harness.PullRequests;

public sealed record ExperimentSettings(Dictionary<string, string[]> Recipes, string Runner = "docker", string? Image = null,
    int Seconds = 120, string[]? Roles = null, string? ShareScope = null, bool Private = false);

/// <summary>Agents select user-defined recipes. Command, arguments, runtime,
/// permissions and working directory never come from the model or the PR.</summary>
public sealed class ExperimentRunner(PullRequestModule module, PowerReviewConfig config, ExperimentSettings settings)
    : IExperimentRunner, IContextProvider
{
    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct)
    {
        var recipes = ReviewJson.Write(settings.Recipes);
        return Task.FromResult<IReadOnlyList<ReviewTool>>([new("experiment",
            "Test a specific hypothesis only if it can change your conclusion. Run pinned source and optionally base and " +
            "a variant (source with temporary edits) in separate environments. Input: " + ReviewJson.Schema<ExperimentDefinition>() +
            ". For edits give path, content and optional replace (exact unique text to replace; omit for NEW files). Recipes: " + recipes,
            async (input, token) =>
            {
                var plan = ReviewJson.Read<ExperimentDefinition>(input.GetRawText());
                var result = await SharedAsync(runId, subject, plan, token);
                return new("experiment:" + plan.Recipe, ReviewJson.Write(result), subject.Version, settings.Private);
            }, Experiment: true, Roles: settings.Roles ?? ["investigator", "verifier", "whole", "ask"])]);
    }

    private async Task<ExperimentResult> SharedAsync(string runId, Subject subject, ExperimentDefinition plan, CancellationToken ct)
    {
        if (settings.ShareScope == null) return await RunAsync(subject, plan, ct);
        var store = new DiscoveryStore(config);
        var key = ReviewJson.Hash(new { plan, settings, Environment.MachineName, Environment.Version });
        var identity = new WorkIdentity(subject.Metadata["resource"], settings.ShareScope, subject.Version, key);
        var work = store.UpdateWork(identity, "acquire", runId, minutes: Math.Clamp(settings.Seconds / 60 + 2, 2, 1440));
        if (work.Receipt?.Result is { } receipt) return ReviewJson.Read<ExperimentResult>(receipt.GetRawText());
        if (work.State != "acquired") throw new InvalidOperationException("Experiment already in progress.");
        try
        {
            var result = await RunAsync(subject, plan, ct);
            store.UpdateWork(identity, "complete", runId, work.LeaseId, result: JsonSerializer.SerializeToElement(result, ReviewJson.Options));
            return result;
        }
        catch
        {
            store.UpdateWork(identity, "release", runId, work.LeaseId);
            throw;
        }
    }

    public async Task<ExperimentResult> RunAsync(Subject subject, ExperimentDefinition experiment, CancellationToken ct)
    {
        if (!settings.Recipes.TryGetValue(experiment.Recipe, out var command) || command.Length == 0 ||
            string.IsNullOrWhiteSpace(experiment.Hypothesis) || settings.Seconds is < 1 or > 3600 ||
            experiment.Edits?.Sum(e => e.Content.Length + (e.Replace?.Length ?? 0)) > 100000)
            throw new ArgumentException("Unknown recipe or invalid experiment.");
        var root = module.Repository(subject) ?? throw new InvalidOperationException("An experiment needs local Git objects.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.Seconds));
        var observations = new List<Measurement>();
        async Task Measure(string variant, string revision, TrialEdit[]? edits = null)
        {
            string dir = await Playground.CreateAsync(root, revision, edits, deadline.Token);
            try { observations.Add(await ExecuteAsync(command, dir, variant, revision, deadline.Token)); }
            finally { Directory.Delete(dir, recursive: true); }
        }
        if (experiment.CompareBase) await Measure("base", subject.Metadata["base"]);
        await Measure("source", subject.Metadata["source"]);
        if (experiment.Edits is { Length: > 0 }) await Measure("variant", subject.Metadata["source"], experiment.Edits);
        return new(experiment.Hypothesis, settings.Image ?? $"{Environment.OSVersion}, .NET host {Environment.Version}", observations.ToArray());
    }

    private async Task<Measurement> ExecuteAsync(string[] command, string dir, string variant, string revision, CancellationToken ct)
    {
        var start = new ProcessStartInfo
        {
            WorkingDirectory = dir, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        string? container = null;
        if (settings.Runner is "docker" or "podman" && settings.Image is { Length: > 0 } image && !image.StartsWith('-'))
        {
            start.FileName = settings.Runner;
            container = "powerreviewer-" + Guid.NewGuid().ToString("N");
            foreach (var arg in new[] { "run", "--rm", "--name", container, "--pull=never", "--network=none", "--cap-drop=ALL",
                "--security-opt=no-new-privileges", "--memory=2g", "--pids-limit=256", "--cpus=2", "--read-only", "--tmpfs", "/tmp:rw,size=512m",
                "-e", "HOME=/tmp", "-e", "DOTNET_CLI_HOME=/tmp", "-v", dir + ":/work", "-w", "/work", image }.Concat(command))
                start.ArgumentList.Add(arg);
        }
        else if (settings.Runner == "trusted-local")
        {
            start.FileName = command[0];
            foreach (var arg in command.Skip(1)) start.ArgumentList.Add(arg);
            start.Environment.Clear();
            foreach (var key in new[] { "PATH", "SystemRoot", "DOTNET_ROOT", "LANG", "ProgramFiles", "ProgramFiles(x86)",
                "ProgramW6432", "ComSpec", "PATHEXT", "PROCESSOR_ARCHITECTURE" })
                if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
            // MSBuild/NuGet require platform discovery variables even on an isolated
            // restore. Redirect user state and build-server data to the trial.
            var home = Directory.CreateDirectory(Path.Combine(dir, ".trial-home")).FullName;
            foreach (var name in new[] { "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "DOTNET_CLI_HOME", "TMP", "TEMP", "TMPDIR" })
                start.Environment[name] = home;
            start.Environment["NUGET_PACKAGES"] = Path.Combine(home, "packages");
            start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            start.Environment["DOTNET_NOLOGO"] = "1";
        }
        else throw new InvalidOperationException("Configure a docker/podman image or explicitly select trusted-local.");
        ct.ThrowIfCancellationRequested();
        var elapsed = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new IOException("Recipe process failed to start.");
        process.StandardInput.Close();
        try
        {
            var stdout = TailAsync(process.StandardOutput, ct);
            var stderr = TailAsync(process.StandardError, ct);
            await process.WaitForExitAsync(ct);
            return new(variant, revision, process.ExitCode, elapsed.ElapsedMilliseconds, await stdout + "\n" + await stderr);
        }
        catch
        {
            Playground.Kill(process);
            await process.WaitForExitAsync();
            if (container != null)
            {
                using var cleanup = Process.Start(new ProcessStartInfo(settings.Runner)
                    { ArgumentList = { "rm", "-f", container }, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
                if (cleanup != null && !cleanup.WaitForExit(5000)) Playground.Kill(cleanup);
            }
            throw;
        }
    }

    private static async Task<string> TailAsync(StreamReader reader, CancellationToken ct)
    {
        var tail = new StringBuilder();
        var buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer, ct)) > 0)
        {
            tail.Append(buffer, 0, n);
            if (tail.Length > 2400) tail.Remove(0, tail.Length - 2400);
        }
        return tail.ToString();
    }
}
