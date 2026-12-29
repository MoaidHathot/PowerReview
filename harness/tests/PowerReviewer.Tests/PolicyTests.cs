using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

/// <summary>What agents may run here, and whether a review that was interrupted before an update still continues after it.</summary>
public sealed class PolicyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private static readonly string[] Mine = ["my-dotnet", "script.csx"];
    public void Dispose() => Directory.Delete(_dir, true);

    private static ExperimentSettings? Offered(ReviewerProfile profile, bool allow = true, params string[] test) =>
        ReviewPolicy.Compose(profile, new() { TestCommand = [.. test] }, ServiceTimeouts.Default, allowChecks: allow).Experiments;
    private static string[] Names(ExperimentSettings? experiments) => [.. (experiments?.ScratchRecipes ?? []).Keys];
    private static ReviewerProfile Configured(string runner, params string[] names) =>
        new(Experiments: new(Runner: runner, ScratchRecipes: names.ToDictionary(name => name, _ => Mine)));

    [Fact]
    public void AgentsGetTheLanguagesInstalledHereUnlessSomebodySaysNo()
    {
        string[] installed = [.. ReviewPolicy.Languages.Keys];
        Assert.Contains("csharp", installed); // These tests run on the SDK that offers it.
        Assert.Equal(installed, Names(Offered(new())));
        Assert.Equal(installed.Intersect(["powershell", "python"]), Names(Offered(new(CheckLanguages: ["python", "powershell"]))));
        Assert.Null(Offered(new(CheckLanguages: [])));
        Assert.Null(Offered(new(CsharpExperiments: false)));
        Assert.Null(Offered(new(), allow: false));
        Assert.Null(Offered(new(Budget: new(MaxExperiments: 0))));
        // The user's own test command isn't a program an agent wrote.
        var tests = Offered(new(), allow: false, "dotnet", "test")!;
        Assert.Equal("test", Assert.Single(tests.Recipes!).Key);
        Assert.Empty(Names(tests));
    }

    [Fact]
    public void WhatTheUserConfiguredStaysAsConfigured()
    {
        var local = Offered(Configured("local", "csharp", "fsharp"))!;
        Assert.Same(Mine, local.ScratchRecipes!["csharp"]);
        Assert.Equal(["csharp", "fsharp", .. ReviewPolicy.Languages.Keys.Where(name => name != "csharp")], Names(local));
        // A container brings its own tools. Nothing of this computer is offered in its place.
        Assert.Equal(["fsharp"], Names(Offered(Configured("docker", "fsharp"))));
        // "No C#" never meant "no Python" to somebody who configured Python. A review without checks means both.
        Assert.Equal(["python"], Names(Offered(Configured("local", "csharp", "python") with { CsharpExperiments = false })));
        Assert.Null(Offered(Configured("local", "csharp", "python", "fsharp"), allow: false));
    }

    [Fact]
    public void AMisspeltLanguageIsReported()
    {
        var file = Path.Combine(_dir, "powerreviewer.json");
        File.WriteAllText(file, """{"profiles":{"default":{"check_languages":["powershell","c#"]}}}""");
        Assert.Contains("'c#'", Assert.Throws<ArgumentException>(() => ReviewerConfig.Load(file)).Message);
        File.WriteAllText(file, """{"profiles":{"default":{"check_languages":["powershell"]}}}""");
        Assert.Equal(["powershell"], ReviewerConfig.Load(file).Profiles!["default"].CheckLanguages!);
    }

    [Fact]
    public void AnInterruptedReviewContinuesWithExactlyWhatItWasOffered()
    {
        static ReviewerProfile With(params string[] names) => new(Experiments: names.Length == 0 ? null : new(Runner: "local", ScratchRecipes: names.ToDictionary(
            name => name.Split('/')[0], name => ReviewPolicy.LanguageNames.ContainsKey(name.Split('/')[0]) ? ReviewPolicy.CommandsFor(name.Split('/')[0]).ElementAt(name.EndsWith("/2") ? 1 : 0) : Mine)));
        static ReviewerProfile? Resume(ReviewerProfile now, ReviewerProfile then) => ReviewerHost.MatchForResume(now,
            new("run", DateTimeOffset.UtcNow, new(new("pr", "https://example.org/1")), "PowerReviewer/default", ReviewerHost.ConfigurationId(then)));
        var all = With("csharp", "powershell", "python", "javascript");
        // Until 0.12 only C#, or nothing without an SDK. Since then whatever was installed that day.
        foreach (var then in new[] { all, With("csharp"), With(), With("powershell", "javascript") })
            Assert.Equal(ReviewerHost.ConfigurationId(then), ReviewerHost.ConfigurationId(Resume(all, then)!));
        // Python was removed since then, and PowerShell 7 replaced the one that comes with Windows.
        Assert.Equal(all.Experiments!.ScratchRecipes!.Keys, Resume(With("csharp", "powershell", "javascript"), all)!.Experiments!.ScratchRecipes!.Keys);
        if (OperatingSystem.IsWindows()) Assert.Equal("powershell", Resume(all, With("csharp", "powershell/2"))!.Experiments!.ScratchRecipes!["powershell"][0]);
        // The user's own recipes are a decision. They have to be the same, as does "nothing runs here".
        Assert.NotNull(Resume(With("mine", "csharp", "powershell"), With("mine", "csharp")));
        Assert.Null(Resume(With("mine", "csharp"), With("csharp")));
        Assert.Null(Resume(With("csharp"), With("mine", "csharp")));
        Assert.Null(Resume(With(), With("csharp")));
    }

    [Fact]
    public void WhatAgentsAreAskedToReturnIsStillTheSame()
    {
        // Finished steps are found by their exact question, and this is part of it. When it changes, every interrupted
        // review starts over. Only do that on purpose.
        string[] shapes = [ReviewJson.Schema<ReviewPlan>(), ReviewJson.Schema<Inspection>(), ReviewJson.Schema<Verification>(), ReviewJson.Schema<Links>(),
            ReviewJson.Schema<FollowUpChecks>(), ReviewJson.Schema<ThreadChecks>(), ReviewJson.Schema<CitationRepairs>(), ReviewJson.Schema<Prose>(), ReviewJson.Schema<Fidelity>(), ReviewJson.Schema<AnswerUntil013>()];
        Assert.Equal("b660105e6d3f5291b6ac63c51269789a77258db2c85f9db10feaf0ff4782c85d", ReviewJson.Hash(shapes));
    }
    // Conversations aren't resumed, so their format can change. It was part of this hash until 0.13, and stands in here for what it was then.
    private sealed record AnswerUntil013(string Text, string[] Evidence, string? ProposedBody = null, Citation[]? Citations = null, ReviewExhibit[]? Exhibits = null, string[]? DelegateTo = null);
}
