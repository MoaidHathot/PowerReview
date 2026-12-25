using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Harness.PullRequests;

public sealed record ExperimentSettings(Dictionary<string, string[]>? Recipes = null, string? Runner = null, string? Image = null,
    int Seconds = 120, string[]? Roles = null, string? ShareScope = null, bool Private = false,
    Dictionary<string, string[]>? ScratchRecipes = null)
{
    // Retain the original image-only configuration. Container failure never falls back to the host.
    internal string Backend => Runner ?? (Image == null ? "local" : "docker");
}

/// <summary>Agents select user-defined recipes. Command, arguments, runtime,
/// permissions and working directory never come from the model or the PR.</summary>
public sealed class ExperimentRunner(PullRequestModule? module, PowerReviewConfig config, ExperimentSettings settings,
    string? tempDirectory = null, ServiceTimeouts? timeouts = null)
    : IExperimentRunner, IContextProvider
{
    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct)
    {
        var recipes = module == null ? null : settings.Recipes;
        if (recipes is not { Count: > 0 } && settings.ScratchRecipes is not { Count: > 0 })
            return Task.FromResult<IReadOnlyList<ReviewTool>>([]);
        if (recipes != null && settings.ScratchRecipes?.Keys.Any(recipes.ContainsKey) == true)
            throw new ArgumentException("Scratch and repository recipes must have different names.");
        async Task<ToolResult> Execute(string assignment, JsonElement input, CancellationToken token)
        {
            var plan = ReviewJson.Read<ExperimentDefinition>(input.GetRawText());
            var result = await RunTrackedAsync(subject, plan, runId, assignment, token);
            string kind = settings.ScratchRecipes?.ContainsKey(plan.Recipe) == true ? "scratch:" : "experiment:";
            return new(kind + plan.Recipe, ReviewJson.Write(result), subject.Version, settings.Private);
        }
        return Task.FromResult<IReadOnlyList<ReviewTool>>([new("experiment",
            "Test a specific hypothesis only if it can change your conclusion. Input: " + ReviewJson.Schema<ExperimentDefinition>() +
            ". For edits give path, content and optional replace (exact unique text to replace; omit for NEW files). " +
            "Scratch recipes run once in an EMPTY directory; supply all new files such as Program.cs via edits. No base. " +
            ReviewJson.Write(settings.ScratchRecipes) + ". Repository recipes run pinned source, optionally base and an edited variant: " +
            ReviewJson.Write(recipes),
            (input, token) => Execute("experiment", input, token), Experiment: true,
            Roles: settings.Roles ?? ["investigator", "verifier", "whole", "ask", "followup"], ExecuteForAssignment: Execute)]);
    }

    public async Task<ExperimentResult> RunTrackedAsync(Subject subject, ExperimentDefinition plan, string runId,
        string assignment, CancellationToken ct, bool fresh = false)
    {
        using var lease = module == null ? null : new PowerReviewArtifactStore(config, tempDirectory)
            .Create(subject, runId, "experiment", assignment);
        var result = fresh ? await RunAsync(subject, plan, ct) : await SharedAsync(runId, subject, plan, ct);
        if (lease == null) return result;
        result = result with { ArtifactId = lease.Id };
        await File.WriteAllTextAsync(Path.Combine(lease.Directory, "results.json"), ReviewJson.Write(result), ct);
        if (config.Artifacts.PreserveExperimentSources)
        {
            await File.WriteAllTextAsync(Path.Combine(lease.Directory, "experiment.json"), ReviewJson.Write(plan), ct);
            foreach (var edit in plan.Edits ?? [])
            {
                var path = Playground.LocalPath(Path.Combine(lease.Directory, "sources"), edit.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, edit.Content, ct);
            }
        }
        lease.Retain();
        return result;
    }

    private async Task<ExperimentResult> SharedAsync(string runId, Subject subject, ExperimentDefinition plan, CancellationToken ct)
    {
        if (settings.ShareScope == null || module == null) return await RunAsync(subject, plan, ct);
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
        var command = settings.ScratchRecipes?.GetValueOrDefault(experiment.Recipe);
        bool scratch = command != null;
        command ??= settings.Recipes?.GetValueOrDefault(experiment.Recipe);
        if (command is not { Length: > 0 } || string.IsNullOrWhiteSpace(command[0]) ||
            string.IsNullOrWhiteSpace(experiment.Hypothesis) || settings.Seconds is < 1 or > 3600 ||
            experiment.Edits?.Any(e => e == null) == true || experiment.Edits?.Sum(e => (long)e.Content.Length + (e.Replace?.Length ?? 0)) > 100000)
            throw new ArgumentException("Unknown recipe or invalid experiment.");
        if (scratch && experiment.CompareBase) throw new ArgumentException("Scratch experiments have no base version.");
        var root = scratch ? null : module?.Repository(subject) ?? throw new InvalidOperationException("Repository recipes need local Git objects.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.Seconds));
        var observations = new List<Measurement>();
        async Task Measure(string variant, string revision, TrialEdit[]? edits = null)
        {
            var parent = tempDirectory ?? config.Artifacts.Directory;
            string dir = scratch ? await Playground.CreateScratchAsync(edits, deadline.Token, parent)
                : await Playground.CreateAsync(root!, revision, edits, deadline.Token, parent);
            try { observations.Add(await ExecuteAsync(command, dir, variant, revision, deadline.Token)); }
            finally { Directory.Delete(dir, recursive: true); }
        }
        if (scratch) await Measure("scratch", ReviewJson.Hash(experiment.Edits), experiment.Edits);
        else
        {
            if (experiment.CompareBase) await Measure("base", subject.Metadata["base"]);
            await Measure("source", subject.Metadata["source"]);
            if (experiment.Edits is { Length: > 0 }) await Measure("variant", subject.Metadata["source"], experiment.Edits);
        }
        var environment = settings.Backend is "docker" or "podman" ? $"{settings.Backend}:{settings.Image}" : $"{Environment.OSVersion}, .NET host {Environment.Version}";
        return new(experiment.Hypothesis, environment, observations.ToArray());
    }

    private async Task<Measurement> ExecuteAsync(string[] command, string dir, string variant, string revision, CancellationToken ct)
    {
        var start = new ProcessStartInfo
        {
            WorkingDirectory = dir, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        string? container = null;
        if (settings.Backend is "docker" or "podman" && settings.Image is { Length: > 0 } image && !image.StartsWith('-'))
        {
            start.FileName = settings.Backend;
            container = "powerreviewer-" + Guid.NewGuid().ToString("N");
            foreach (var arg in new[] { "run", "--rm", "--name", container, "--pull=never", "--network=none", "--cap-drop=ALL",
                "--security-opt=no-new-privileges", "--memory=2g", "--pids-limit=256", "--cpus=2", "--read-only", "--tmpfs", "/tmp:rw,size=512m",
                "-e", "HOME=/tmp", "-e", "DOTNET_CLI_HOME=/tmp", "-v", dir + ":/work", "-w", "/work",
                "--entrypoint", command[0], image }.Concat(command.Skip(1)))
                start.ArgumentList.Add(arg);
        }
        else if (settings.Backend is "local" or "trusted-local")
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
            start.Environment["UseSharedCompilation"] = "false";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            start.Environment["DOTNET_NOLOGO"] = "1";
            // In a new home, .NET's first run also adds a tools folder to the user's registered
            // PATH and can create a developer certificate. Both would outlive the trial.
            start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false";
            start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        }
        else throw new InvalidOperationException("Choose local, or configure docker/podman with an image.");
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
                using var cleanup = Process.Start(new ProcessStartInfo(settings.Backend)
                    { ArgumentList = { "rm", "-f", container }, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
                var grace = TimeSpan.FromSeconds((timeouts ?? ServiceTimeouts.Default).CleanupSeconds);
                if (cleanup != null && !cleanup.WaitForExit(grace)) Playground.Kill(cleanup);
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
