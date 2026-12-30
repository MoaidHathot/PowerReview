using System.Text.Json;
using PowerReview.Harness.PullRequests;

namespace PowerReviewer.Tests;

/// <summary>Rewording keeps what the author meant, and whatever a model likes to break.</summary>
public sealed class RewriterTests
{
    internal sealed class Model(params string[] replies) : IAgentRuntime
    {
        public readonly List<AgentAssignment> Asked = [];
        public Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
        {
            Asked.Add(assignment);
            var reply = replies[Math.Min(Asked.Count, replies.Length) - 1];
            return Task.FromResult(new AgentResponse(reply.StartsWith('{') || reply.StartsWith('`') ? reply : ReviewJson.Write(new Rewording(reply))));
        }
        public JsonElement Input => ReviewJson.Read<JsonElement>(Asked[^1].Input);
    }
    internal static readonly ReviewerProfile Profile = new(Agents: new() { ["default"] = new(Model: "deep-thinker", Effort: "xhigh", Tools: ["source_read"]) });
    private static Task<Reworded> Reword(Model model, string text, string style = "voice", string? instruction = null, string? effort = null) =>
        new Rewriter(Profile, model).RewordAsync(text, style, instruction, new { file = "Checkout.cs" }, effort: effort);

    [Fact]
    public async Task TheModelNeverSeesWhatItCouldBreak()
    {
        const string text = "@<11111111-1122-3344-5566-778899001122> can we itterate once? See https://example.org/a_b(c).\n\n```csharp\nvar x = Load();\n```\nIt calls `Load` twise.";
        var model = new Model("⟦1⟧ can we iterate once? See ⟦2⟧.\n\n⟦3⟧\nIt calls `Load` twice.");
        var result = await Reword(model, text);
        Assert.Equal(text.Replace("itterate", "iterate").Replace("twise", "twice"), result.Text);
        Assert.Empty(result.Notes);
        var asked = Assert.Single(model.Asked);
        Assert.DoesNotContain("11111111", asked.Input);
        Assert.DoesNotContain("example.org", asked.Input);
        Assert.DoesNotContain("var x", asked.Input);
        Assert.Equal(["a person's name", "a link", "a block of code, 3 lines"], model.Input.GetProperty("marks").EnumerateArray().Select(m => m.Required("stands_for")));
        Assert.Equal("Checkout.cs", model.Input.GetProperty("context").Required("file"));
        // It answers from the text alone, and doesn't think about a sentence as long as about a review.
        Assert.Empty(asked.Tools);
        Assert.Equal(("deep-thinker", null), (asked.Settings.Model, asked.Settings.Effort));
    }

    [Fact]
    public async Task AnAttachedFileStaysAttached()
    {
        const string text = "Look at this pls ![shot](attachment:0123456789abcdef/shot.png)";
        var model = new Model("Look at this, please: ![shot](⟦1⟧)");
        Assert.Equal("Look at this, please: ![shot](attachment:0123456789abcdef/shot.png)", (await Reword(model, text)).Text);
        Assert.DoesNotContain("0123456789abcdef", Assert.Single(model.Asked).Input);
    }

    [Fact]
    public async Task ALostNameOrLinkIsAskedForAgain()
    {
        var model = new Model("Can we stop here?", "⟦1⟧ can we stop here?");
        Assert.Equal("@<abc> can we stop here?", (await Reword(model, "@<abc> can we stop heer?")).Text);
        Assert.Contains("missing", model.Asked[1].Instructions);
        // If it stays away, the author gets to know.
        var stubborn = await Reword(new Model("Can we stop here?"), "@<abc> can we stop heer?");
        Assert.Equal("Can we stop here?", stubborn.Text);
        Assert.Contains(stubborn.Notes, n => n.Contains("missing"));
        Assert.Contains((await Reword(new Model("Why is it called twice?"), "Why is `Load` called twise?")).Notes, n => n.Contains("`Load`"));
        // Leaving something out can be the point of a shorter text. Inventing never is.
        Assert.Empty((await Reword(new Model("Stop here?"), "@<abc> can we stop heer?", "shorter")).Notes);
        Assert.Contains((await Reword(new Model("Use `LoadAll`?"), "Can we load all of them at once?", "shorter")).Notes, n => n.Contains("`LoadAll`"));
        await Assert.ThrowsAsync<AgentOutputException>(() => Reword(new Model("⟦7⟧ hello"), "hello"));
    }

    [Theory]
    [InlineData("could this fail?", "This will fail.", "question")]
    [InlineData("maybe we should cache this", "We should cache this.", "more certain")]
    [InlineData("this is not safe", "This is safe.", "not")]
    [InlineData("it takes 250 ms", "It takes 520 ms.", "number")]
    public async Task AChangedMeaningAsksForASecondLook(string before, string after, string note) =>
        Assert.Contains((await Reword(new Model(after), before)).Notes, n => n.Contains(note, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("nit: maybe we shoud cache this?", "nit: maybe we should cache this?")]
    [InlineData("I dont think 3 retries are enough", "I don't think 3 retries are enough.")]
    public async Task AFaithfulTextNeedsNoNote(string before, string after) => Assert.Empty((await Reword(new Model(after), before)).Notes);

    private static Task<string> Continue(Model model, string text, string code = "cache.GetAsync(key)") => new Rewriter(Profile, model).ContinueAsync(text, new { code });
    private static string Next(string text, bool newWord = true) => ReviewJson.Write(new Continuation(text, newWord));

    [Theory]
    [InlineData("Could we", "cache this?", true, " cache this?")]
    [InlineData("Could we ", " cache this?", true, "cache this?")]
    [InlineData("Could we cach", "e this?", false, "e this?")]
    [InlineData("Could we cach", "cache this?", false, "e this?")] // Started the word again
    [InlineData("Could we", "Could we cache this?", true, " cache this?")] // Started everything again
    [InlineData("it is in", "inside the loop", true, " inside the loop")] // Only looks like the same word
    [InlineData("This is fine", ", but slow.", true, ", but slow.")]
    [InlineData("We call `cache.GetAsync`", "twice.", true, " twice.")]
    [InlineData("We call `", "cache.GetAsync` twice.", true, "cache.GetAsync` twice.")]
    [InlineData("Why (", "and when?)", true, "and when?)")]
    [InlineData("Can't tell", "", true, "")]
    public async Task ASentenceGoesOnWhereItStopped(string text, string reply, bool newWord, string expected) =>
        Assert.Equal(expected, await Continue(new Model(Next(reply, newWord)), text));

    [Fact]
    public async Task AContinuationIsLeftOutRatherThanWrong()
    {
        // Code nobody mentioned, code that isn't closed, links, people, several lines and essays.
        foreach (var odd in new[] { "with `LoadAll`.", "with `cache", "see https://example.org.", "and ask @<abc>.", "and\nmore.", "⟦4⟧ too.", string.Concat(Enumerable.Repeat("very ", 60)) })
            Assert.Equal("", await Continue(new Model(Next(odd)), "We could do this"));
        Assert.Equal(" with `cache.GetAsync`.", await Continue(new Model(Next("with `cache.GetAsync`.")), "We could do this"));
        Assert.Equal("", await Continue(new Model("{\"oops\":1}"), "We could"));
        var model = new Model(Next("agrees."));
        Assert.Equal("", await Continue(model, "  "));
        Assert.Empty(model.Asked);
        Assert.Equal(" agrees.", await Continue(model, "See https://example.org/secret and @<11111111-1122-3344-5566-778899001122>"));
        Assert.DoesNotContain("example.org", model.Asked[0].Input);
        Assert.DoesNotContain("11111111", model.Asked[0].Input);
        Assert.Empty(model.Asked[0].Tools);
    }

    [Fact]
    public async Task ASignTheAuthorTypedStays() =>
        Assert.Equal("See ⟦9⟧ there.", (await Reword(new Model("See ⟦1⟧ there."), "See ⟦9⟧ their.")).Text);

    [Fact]
    public async Task ItTakesWhatModelsReallyReturn()
    {
        Assert.Equal(" Fine.\n", (await Reword(new Model("```json\n{\"text\":\"Fine.\"}\n```"), " fine.\n")).Text);
        var unsure = new Model("{\"wording\":1}", "Fine.");
        Assert.Equal("Fine.", (await Reword(unsure, "fine.")).Text);
        Assert.Equal(2, unsure.Asked.Count);
        await Assert.ThrowsAsync<AgentOutputException>(() => Reword(new Model("{\"wording\":1}"), "fine."));
        await Assert.ThrowsAsync<ArgumentException>(() => Reword(new Model("x"), "  "));
        await Assert.ThrowsAsync<ArgumentException>(() => Reword(new Model("x"), "fine", "custom"));
        await Assert.ThrowsAsync<ArgumentException>(() => Reword(new Model("x"), "fine", "shout"));
        var asked = new Model("Bonjour");
        Assert.Equal("low", (await Reword(asked, "hello", "custom", "in French", effort: "low")).Effort);
        Assert.Equal("in French", asked.Input.Required("instruction"));
    }
}
