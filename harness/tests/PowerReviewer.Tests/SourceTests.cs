using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Harness.PullRequests;
using PowerReview.Harness.Sources;

namespace PowerReviewer.Tests;

public sealed class SourceTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory().FullName;
    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
            foreach (string file in Directory.EnumerateFiles(_temp, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal); // Git objects are read-only on Windows.
        Directory.Delete(_temp, true);
    }

    [Fact]
    public async Task ScratchCSharpRunsOnceInConfiguredRootWithoutGitOrContainers()
    {
        var parent = Path.Combine(_temp, "nested", "scratch folder");
        var settings = new ExperimentSettings(ScratchRecipes: new() { ["snippet"] = ["dotnet", "run", "--file", "Program.cs"] });
        var runner = new ExperimentRunner(null, new(), settings, parent);
        var subject = new Subject("v1", "s1", "article", "", [], [], new());
        var plan = new ExperimentDefinition("snippet", "Can the program read the second generated file?", [
            new("Program.cs", """
                #:property PublishAot=false
                #:property NuGetAudit=false
                System.Console.WriteLine(System.IO.Directory.GetCurrentDirectory());
                System.Console.WriteLine(System.IO.File.ReadAllText("data/input.txt"));
                """),
            new("data/input.txt", "scratch evidence 42")]);
        var result = await runner.RunAsync(subject, plan, default);
        var measurement = Assert.Single(result.Measurements);
        Assert.True(measurement.ExitCode == 0, measurement.Output);
        Assert.Equal("scratch", measurement.Variant);
        Assert.Contains("scratch evidence 42", measurement.Output);
        Assert.Contains(parent, measurement.Output);
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        // .NET's first run in the trial's own home would add an entry here for good.
        Assert.DoesNotContain(_temp, Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "");
        await File.WriteAllTextAsync(Path.Combine(parent, "keep"), "unrelated");
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync(subject, plan with { Edits = [new("../keep", "changed")] }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync(subject, plan with { CompareBase = true }, default));
        Assert.Equal("unrelated", await File.ReadAllTextAsync(Path.Combine(parent, "keep")));
        Assert.Single(Directory.GetFileSystemEntries(parent));
    }

    [Fact]
    public async Task RealDotnetTrialMeasuresShortCircuitingWithoutPersistingThePatch()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temp, "fixture")).FullName;
        await GitOperations.RunAsync(["init", "-b", "main"], root);
        await File.WriteAllTextAsync(Path.Combine(root, "Orders.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
            <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
            <RestoreSources>$(MSBuildProjectDirectory)</RestoreSources><NuGetAudit>false</NuGetAudit>
            </PropertyGroup></Project>
            """);
        const string program = """
            using System.Linq;
            int calls = 0;
            bool IsActive(int id) { calls++; return id == 0; }
            bool result = Enumerable.Range(0, 10000).Count(IsActive) > 0;
            System.Console.WriteLine($"active={result}; calls={calls}!");
            """;
        await File.WriteAllTextAsync(Path.Combine(root, "Program.cs"), program);
        await GitOperations.RunAsync(["add", "."], root);
        var config = new PowerReviewConfig { DataDir = Path.Combine(_temp, "store") };
        using var module = new PullRequestModule(config);
        var session = (await module.Reviews.OpenLocalAsync(root, new("staged", null, null))).Session;
        var subject = await module.CaptureAsync(new("pr", session.PullRequest.Url), default);
        var runner = new ExperimentRunner(module, config, new(new()
        {
            ["run"] = ["dotnet", "run", "--disable-build-servers", "-c", "Release", "--project", "Orders.csproj"]
        }, "trusted-local"));
        var test = await runner.RunAsync(subject, new("run", "Does enumeration stop early?",
            [new("Program.cs", ".Any(IsActive)", ".Count(IsActive) > 0")]), default);
        Assert.All(test.Measurements, m => Assert.True(m.ExitCode == 0, m.Output));
        Assert.Contains("active=True; calls=10000!", test.Measurements[0].Output);
        Assert.Contains("active=True; calls=1!", test.Measurements[1].Output);
        Assert.Equal(program, await File.ReadAllTextAsync(Path.Combine(root, "Program.cs")));
    }

    [Fact]
    public async Task PinnedSearchAndTrialSeeTheIndexAndNeverTouchDirtyEditorBuffers()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temp, "project")).FullName;
        Task Git(params string[] args) => GitOperations.RunAsync(args, root);
        await Git("init", "-b", "main");
        Directory.CreateDirectory(Path.Combine(root, ".powerreview"));
        string rules = Path.Combine(root, ".powerreview", "review.md");
        await File.WriteAllTextAsync(rules, "Review wire format");
        string path = Path.Combine(root, "schema.txt");
        await File.WriteAllTextAsync(path, "seconds\n");
        await File.WriteAllTextAsync(Path.Combine(root, "unchanged.txt"), "retained contract\n");
        await Git("add", ".");
        await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.org", "commit", "-m", "base");
        await File.WriteAllTextAsync(path, "milliseconds\n");
        await Git("add", "schema.txt");
        await File.WriteAllTextAsync(path, "dirty editor");
        await File.WriteAllTextAsync(rules, "dirty instructions");
        var config = new PowerReviewConfig { DataDir = Path.Combine(_temp, "store") };
        using var module = new PullRequestModule(config);
        var session = (await module.Reviews.OpenLocalAsync(root, new("staged", null, null))).Session;
        var subject = await module.CaptureAsync(new("pr", session.PullRequest.Url), default);
        Assert.Contains("Review wire format", subject.Overview);
        Assert.DoesNotContain("dirty", subject.Overview);
        Assert.Contains("milliseconds", Assert.Single(subject.Parts).Text);
        var tools = await module.ToolsAsync("r", subject, default);
        var search = tools.Single(t => t.Name == "source_search");
        var match = await search.Execute(JsonSerializer.SerializeToElement(new { query = "retained" }), default);
        Assert.Contains("unchanged.txt", match.Content);
        Assert.DoesNotContain("dirty", (await search.Execute(JsonSerializer.SerializeToElement(new { query = "dirty" }), default)).Content);
        var runner = new ExperimentRunner(module, config, new(new() { ["read"] = ["git", "hash-object", "schema.txt"] }, "trusted-local"));
        var result = await runner.RunAsync(subject, new("read", "Are they different?", [new("schema.txt", "minutes", "milliseconds")], true), default);
        Assert.All(result.Measurements, r => Assert.Equal(0, r.ExitCode));
        Assert.Equal(3, result.Measurements.Select(m => m.Output).Distinct().Count());
        Assert.Equal("dirty editor", await File.ReadAllTextAsync(path));
        await Assert.ThrowsAsync<ArgumentException>(() => Playground.CreateAsync(root, subject.Metadata["source"],
            [new("../escape", "no")], default));
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync(subject, new("unknown", "test"), default));
    }

    private sealed class Feed(byte[] package) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            HttpContent content = request.RequestUri!.AbsolutePath switch
            {
                "/index.json" => new StringContent("""{"resources":[{"@type":"PackageBaseAddress/3.0.0","@id":"https://example.test/flat/"}]}"""),
                "/flat/sample/1.0.0/sample.1.0.0.nupkg" => new ByteArrayContent(package),
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task DownloadsExactPackageOnceReadsDocsAndDecompilesAnImplementation()
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            zip.CreateEntryFromFile(typeof(ReviewJson).Assembly.Location, "lib/net10.0/example.dll");
            using var docs = zip.CreateEntry("README.md").Open();
            docs.Write(Encoding.UTF8.GetBytes("Fixture docs."));
        }
        var feed = new Feed(bytes.ToArray());
        using var http = new HttpClient(feed);
        var provider = new NuGetSource(new(["Sample"], _temp, "https://example.test/index.json"), http);
        var docsResult = await provider.InspectAsync(JsonSerializer.SerializeToElement(new { package = "sample", version = "1.0", entry = "README.md" }), default);
        var code = await provider.InspectAsync(JsonSerializer.SerializeToElement(new { package = "Sample", version = "1.0.0", entry = "lib/net10.0/example.dll", type = "PowerReview.Harness.ReviewJson" }), default);
        Assert.Contains("Fixture docs", docsResult.Content);
        Assert.Contains("JsonSerializer", code.Content);
        Assert.Equal(docsResult.Version, code.Version);
        Assert.Equal(2, feed.Calls);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.InspectAsync(JsonSerializer.SerializeToElement(new { package = "unconfigured", version = "1.2.3" }), default));
    }
}
