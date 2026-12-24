using System.Text.Json;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

public sealed class ThreadEvidenceTests
{
    private const string FileName = "deploy/container-app/modules/application.bicep";
    private static readonly Location Thread = new(FileName, 63, 63, "right");
    private static readonly ReviewPart Part = new("p6", new(FileName, 98, 149, "right"), "105: dependsOn: [runtimeCosmosDataContributor]\n139: resource runtimeCosmosDataContributor");
    private static readonly Subject Subject = new("comparison", "snapshot", "Title", "", [Part], [], new() { ["source"] = "abc", ["base"] = "xyz" });

    [Fact]
    public void SeparateLocatorOrLegacyAnnotationResolvesTheSamePinnedPart()
    {
        var sources = new ThreadEvidence(Subject, [Part], []);
        var actual = sources.Check(Thread, [new($"p6: {FileName}:105,139-147")]);
        Assert.Null(actual.Issue);
        Assert.Equal(["p6"], actual.Ids);
        Assert.Equal(new("p6", FileName, "105,139-147", "right"), Assert.Single(actual.Citations));
        Assert.Equal(actual.Citations, sources.Check(Thread, [new("p6", FileName, "105,139-147", "right")]).Citations);
        Assert.Null(sources.Check(Thread, [new("p6")]).Issue);
        var structured = ReviewJson.Read<ThreadCheck>("""
            {"thread_id":7,"outcome":"addressed","action":"none","confidence":0.97,"reason":"Found it.",
             "citations":[{"id":"p6","file":"deploy/container-app/modules/application.bicep","lines":"105,139-147","side":"right"}]}
            """);
        Assert.Equal(actual.Citations,sources.Check(Thread,structured.References()).Citations);
    }

    [Theory]
    [InlineData("p6: unrelated.cs:105")]
    [InlineData("p6: deploy/container-app/modules/application.bicep:105,139-150")]
    [InlineData("p6: deploy/container-app/modules/application.bicep:110-100")]
    [InlineData("p6: L105, invalid")]
    [InlineData("p6: arbitrary prose")]
    [InlineData("p6x")]
    [InlineData("p600")]
    public void InvalidReferencesAreNotSalvagedByAValidPrefixOrAnotherCitation(string id)
    {
        var sources = new ThreadEvidence(Subject, [Part], []);
        Assert.NotNull(sources.Check(Thread, [new("p6"), new(id)]).Issue);
    }

    [Fact]
    public void AListReceiptOrAnUnrelatedReadDoesNotProveACodeFix()
    {
        var id = new string('a', 64);
        Evidence read = new(id, "part_list", JsonSerializer.SerializeToElement(new { }), new("parts", "list", "snapshot"), DateTimeOffset.UtcNow);
        CheckedCitations Check(Evidence item, string key) => new ThreadEvidence(Subject, [], [item]).Check(Thread, [new(key)]);
        Assert.Equal("not_source", Check(read, id).Issue);
        Assert.NotNull(Check(read, "p6").Issue);
        var source = read with { Tool = "source_read", Result = new("Another.cs", "{\"content\":\"code\",\"offset\":1}", "abc") };
        Assert.Equal("unrelated_source", Check(source, id).Issue);
        Assert.Equal("not_source", Check(source with { Result = source.Result with { Version = "old" } }, id).Issue);
        var fetched = read with
        {
            Tool = "part_read",
            Input = JsonSerializer.SerializeToElement(new { id = "p6" }),
            Result = new("p6", ReviewJson.Write(Part), "snapshot")
        };
        Assert.Null(Check(fetched, id).Issue);
        Assert.Null(Check(fetched, "p6").Issue);
        Assert.NotNull(Check(fetched with { Result = fetched.Result with { Version = "older" } }, "p6").Issue);
        Assert.NotNull(new ThreadEvidence(Subject, [Part with { Excluded = "omitted" }], []).Check(Thread, [new("p6")]).Issue);
        Assert.NotNull(new ThreadEvidence(Subject, [Part with { Location = Part.Location with { Aspect = "left" } }], []).Check(Thread, [new("p6")]).Issue);
    }

    [Fact]
    public void SavedAssessmentRecheckIsReadOnlyAndRequiresAnUnambiguousMatchingCheckpoint()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var run = new RunStore(dir.FullName).Create(new(new("pr", "https://example.test")), new("test", new(), new(), "config"));
            var step = new AgentResult<ThreadChecks>(new([new(7,FollowUpOutcome.Addressed,ThreadAction.None,
                "Explicit dependency added.",1,[$"p6: {FileName}:105,139-147"])]), [], false);
            var report = new ReviewReport(run.Header.Id, "test", Subject.Version, Subject.Snapshot, "needs_attention", "Summary",
                new("test", []), [], [], [], [], [], ThreadReviews: [new(7,"version","Fixed",Thread,4, "Request",
                    FollowUpOutcome.NeedsHuman,"Insufficient current evidence. Explicit dependency added.",1,[],ThreadAction.None,null,null)]);
            var path = Path.Combine(run.Path, "report.json");
            File.WriteAllText(path, ReviewJson.Write(report));
            File.WriteAllText(Path.Combine(run.Path, "subject.json"), ReviewJson.Write(Subject));
            var steps = Directory.CreateDirectory(Path.Combine(run.Path, "steps")).FullName;
            ThreadJudgment Check() => Assert.Single(VerifiedReview.RecheckSaved(run, run.Report).ThreadReviews!);
            Assert.Equal("checkpoint_missing", Check().EvidenceIssue);
            File.WriteAllText(Path.Combine(steps, "a.json"), ReviewJson.Write(step));
            var fixedLine = Check();
            Assert.True(fixedLine.Revalidated);
            Assert.Null(fixedLine.EvidenceIssue);
            Assert.Equal(FollowUpOutcome.Addressed, fixedLine.Outcome);
            Assert.Equal(ThreadAction.None, fixedLine.Action);
            Assert.Equal("105,139-147", Assert.Single(fixedLine.Citations!).Lines);
            File.WriteAllText(Path.Combine(steps, "b.json"), ReviewJson.Write(step));
            Assert.Equal(FollowUpOutcome.NeedsHuman, Check().Outcome);
            Assert.Equal(ReviewJson.Write(report), File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }
}
