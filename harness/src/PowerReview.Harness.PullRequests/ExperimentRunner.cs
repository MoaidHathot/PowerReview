using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Harness.PullRequests;

public sealed record ExperimentSettings(Dictionary<string, string[]>? Recipes = null, string? Runner = null, string? Image = null,
    int Seconds = 120, string[]? Roles = null, string? ShareScope = null, bool Private = false,
    Dictionary<string, string[]>? ScratchRecipes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Protected = null)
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
            return new(kind + plan.Recipe, Record(result), subject.Version, settings.Private);
        }
        return Task.FromResult<IReadOnlyList<ReviewTool>>([new("experiment",
            "Test a specific hypothesis only if it can change your conclusion. Input: " + ReviewJson.Schema<ExperimentDefinition>() +
            ". For edits give path, content and optional replace (exact unique text to replace; omit for NEW files). " +
            "Scratch recipes run once in an EMPTY directory; supply all new files such as Program.cs via edits. No base. " +
            "Pick the language closest to what you test; the command names the file to supply. " + (settings.Backend is "docker" or "podman" || Guarded
                ? "They have no screen or clipboard and cannot change anything outside that directory. " : "Nothing holds them back, so never change anything outside that directory. ") +
            "A result with a problem (packages, build, syntax, start, time) never tested the hypothesis: fix the program or say so. " +
            ReviewJson.Write(settings.ScratchRecipes) + ". Repository recipes run pinned source, optionally base and an edited variant: " +
            ReviewJson.Write(recipes),
            (input, token) => Execute("experiment", input, token), Experiment: true,
            Roles: settings.Roles ?? ["investigator", "verifier", "whole", "ask", "followup"], ExecuteForAssignment: Execute)]);
    }

    // An agent wrote every line of a scratch program, so Windows keeps it from changing anything outside its folder.
    // Only an explicit "protected": false lifts that.
    private bool Guarded => settings.Protected != false && OperatingSystem.IsWindows();

    // A review keeps 20,000 characters of an observation. Shorten what was printed rather than cut the record in two.
    private static string Record(ExperimentResult result)
    {
        var text = ReviewJson.Write(result);
        for (int size = 4000; text.Length > 18000 && size > 100; size /= 2)
            text = ReviewJson.Write(result with { Measurements = result.Measurements.Select(m => m.Output.Length <= size ? m : m with
                { Output = m.Output[..(size / 4)] + "\n[…]\n" + m.Output[^(size * 3 / 4)..] }).ToArray() });
        return text;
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
            // Out of time already. What was measured until then still counts.
            if (observations.LastOrDefault()?.Problem == "time") return;
            var parent = tempDirectory ?? config.Artifacts.Directory;
            string dir = scratch ? await Playground.CreateScratchAsync(edits, deadline.Token, parent)
                : await Playground.CreateAsync(root!, revision, edits, deadline.Token, parent);
            try { observations.Add(await ExecuteAsync(command, dir, variant, revision, scratch, deadline.Token, ct)); }
            finally { await DeleteAsync(dir); }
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

    // A program that was just stopped can hold on to its files for a moment. If it takes longer, a folder left
    // in the temporary directory is better than losing what was measured.
    private static async Task DeleteAsync(string dir)
    {
        for (int attempt = 0; attempt < 30 && Directory.Exists(dir); attempt++)
        {
            try
            {
                // Git makes its files read-only, and Windows doesn't delete those. A link leads elsewhere, so leave what it points to alone.
                if (attempt > 0)
                    foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                        entry.Attributes &= ~FileAttributes.ReadOnly;
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }

    private async Task<Measurement> ExecuteAsync(string[] command, string dir, string variant, string revision, bool scratch,
        CancellationToken ct, CancellationToken caller)
    {
        var start = new ProcessStartInfo
        {
            WorkingDirectory = dir, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        string? container = null;
        bool guarded = scratch && Guarded;
        var grace = TimeSpan.FromSeconds((timeouts ?? ServiceTimeouts.Default).CleanupSeconds);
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
            foreach (var arg in WithoutNativeCompiler(command)) start.ArgumentList.Add(arg);
            Isolate(start, dir, signIn: !guarded);
        }
        else throw new InvalidOperationException("Choose local, or configure docker/podman with an image.");
        ct.ThrowIfCancellationRequested();
        var elapsed = Stopwatch.StartNew();
        using IDisposable program = OperatingSystem.IsWindows() && container == null ? new TrialProcess(start, guarded ? dir : null)
            : Process.Start(start) ?? throw new IOException("Recipe process failed to start.");
        int room = scratch ? 6000 : 2400;
        Excerpt output = new(room), error = new(room);
        Task reading, exit;
        if (OperatingSystem.IsWindows() && program is TrialProcess trial)
            (reading, exit) = (Task.WhenAll(output.ReadAsync(trial.Output), error.ReadAsync(trial.Error)), trial.Exit);
        else
        {
            var process = (Process)program;
            process.StandardInput.Close();
            (reading, exit) = (Task.WhenAll(output.ReadAsync(process.StandardOutput.BaseStream), error.ReadAsync(process.StandardError.BaseStream)), process.WaitForExitAsync(CancellationToken.None));
        }
        string Said() => output + "\n" + error;
        async Task FinishAsync(Task task)
        {
            try { await task.WaitAsync(grace); }
            catch (Exception e) when (e is TimeoutException or IOException) { }
        }
        try
        {
            await exit.WaitAsync(ct);
            int code;
            if (OperatingSystem.IsWindows() && program is TrialProcess ended) { code = ended.ExitCode; ended.Kill(); }
            else code = ((Process)program).ExitCode;
            // Something it started may keep the pipe open after it has ended. What it said itself has arrived by then.
            await FinishAsync(reading);
            return new(variant, revision, code, elapsed.ElapsedMilliseconds, Said(), scratch ? Measurement.ProblemOf(code, Said()) : null);
        }
        catch
        {
            if (OperatingSystem.IsWindows() && program is TrialProcess running) running.Kill();
            else Playground.Kill((Process)program);
            await FinishAsync(exit);
            if (container != null)
            {
                using var cleanup = Process.Start(new ProcessStartInfo(settings.Backend)
                    { ArgumentList = { "rm", "-f", container }, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
                if (cleanup != null && !cleanup.WaitForExit(grace)) Playground.Kill(cleanup);
            }
            if (caller.IsCancellationRequested || !ct.IsCancellationRequested) throw;
            // Still running when its time was up is an observation too, along with everything it printed.
            await FinishAsync(reading);
            return new(variant, revision, -1, elapsed.ElapsedMilliseconds, Said(), "time");
        }
    }

    // A single-file C# program is prepared for native compilation unless told otherwise. That needs a large
    // download, changes how the program behaves, and a trial never uses it.
    private static IEnumerable<string> WithoutNativeCompiler(string[] command)
    {
        int file = Array.IndexOf(command, "--file");
        bool applies = file > 0 && file + 1 < command.Length && command.Contains("run") &&
            Path.GetFileNameWithoutExtension(command[0]).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && !command.Any(a => a.Contains("PublishAot", StringComparison.OrdinalIgnoreCase));
        return applies ? [.. command[1..(file + 2)], "-p:PublishAot=false", .. command[(file + 2)..]] : command.Skip(1);
    }

    private static void Isolate(ProcessStartInfo start, string dir, bool signIn)
    {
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
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["UseSharedCompilation"] = "false";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        // In a new home, .NET's first run also adds a tools folder to the user's registered
        // PATH and can create a developer certificate. Both would outlive the trial.
        start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false";
        start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        start.Environment["NO_COLOR"] = "1";
        start.Environment["PYTHONUTF8"] = "1";
        UsePackageSources(start, home, signIn);
    }

    // The home is empty, but packages have to come from where the user's own builds get them: first from
    // this computer, then from their configured sources. nuget.org itself can be blocked or turned off.
    private static void UsePackageSources(ProcessStartInfo start, string home, bool signIn)
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installed = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(user, ".nuget", "packages");
        if (Directory.Exists(installed)) start.Environment["NUGET_FALLBACK_PACKAGES"] = installed;
        start.Environment["NuGetAudit"] = "false";
        // One source that is down or wants a login must not hide a package another one has.
        start.Environment["RestoreIgnoreFailedSources"] = "true";
        var plugins = Path.Combine(user, ".nuget", "plugins", "netcore");
        if (signIn && Directory.Exists(plugins))
            start.Environment["NUGET_NETCORE_PLUGIN_PATHS"] = string.Join(Path.PathSeparator, Directory.EnumerateDirectories(plugins)
                .Select(folder => Path.Combine(folder, Path.GetFileName(folder) + ".dll")).Where(File.Exists));
        string[] place = OperatingSystem.IsWindows() ? ["NuGet", "NuGet.Config"] : [".nuget", "NuGet", "NuGet.Config"];
        var settings = Path.Combine([OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : user, .. place]);
        if (!File.Exists(settings)) return;
        try
        {
            var copy = XDocument.Load(settings);
            foreach (var source in copy.Descendants("packageSources").Elements("add").Select(e => e.Attribute("value")).OfType<XAttribute>())
                if (!source.Value.Contains("://") && !source.Value.Contains('%') && !Path.IsPathFullyQualified(source.Value))
                    source.Value = Path.GetFullPath(source.Value, Path.GetDirectoryName(settings)!);
            var target = Path.Combine([home, .. place]);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            copy.Save(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException) { /* .NET's defaults apply. */ }
    }

    /// <summary>The first and last lines of what a program printed. The cause of a failure is usually in the first,
    /// the result in the last.</summary>
    private sealed class Excerpt(int room)
    {
        private readonly byte[] _head = new byte[room / 4], _tail = new byte[room - room / 4];
        private long _count;

        public async Task ReadAsync(Stream stream)
        {
            var buffer = new byte[8192];
            int n;
            while ((n = await stream.ReadAsync(buffer)) > 0)
                lock (_head)
                    for (int i = 0; i < n; i++, _count++)
                        if (_count < _head.Length) _head[_count] = buffer[i];
                        else _tail[(_count - _head.Length) % _tail.Length] = buffer[i];
        }

        public override string ToString()
        {
            lock (_head)
            {
                var head = _head[..(int)Math.Min(_count, _head.Length)];
                long rest = Math.Max(0, _count - _head.Length), lost = Math.Max(0, rest - _tail.Length);
                if (rest == 0) return Decode(head);
                var tail = new byte[rest - lost];
                for (int i = 0; i < tail.Length; i++) tail[i] = _tail[(lost + i) % _tail.Length];
                return lost == 0 ? Decode([.. head, .. tail]) : $"{Decode(head)}\n[… {lost} bytes left out …]\n{Decode(tail)}";
            }
        }

        // Most tools write UTF-8. Console programs on Windows still use the system's old code page.
        private static string Decode(byte[] bytes)
        {
            // A cut can fall in the middle of a character.
            int from = 0, to = bytes.Length;
            while (from < Math.Min(3, to) && (bytes[from] & 0xC0) == 0x80) from++;
            for (int back = 1; back <= Math.Min(3, to - from); back++)
                if (bytes[to - back] >= 0xC0) { if (back < (bytes[to - back] >= 0xF0 ? 4 : bytes[to - back] >= 0xE0 ? 3 : 2)) to -= back; break; }
            try { return new UTF8Encoding(false, true).GetString(bytes, from, to - from); }
            catch (DecoderFallbackException)
            {
                var old = OperatingSystem.IsWindows() ? CodePagesEncodingProvider.Instance.GetEncoding(TrialProcess.OemCodePage) : null;
                return (old ?? Encoding.UTF8).GetString(bytes);
            }
        }
    }
}
