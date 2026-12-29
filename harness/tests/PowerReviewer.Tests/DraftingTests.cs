using System.Text.Json;

namespace PowerReviewer.Tests;

/// <summary>What is written from a conversation is signed by a person. It says nothing they don't know, and nothing about how it came to be.</summary>
public sealed class DraftingTests
{
    private static readonly ConversationTurn[] Talk =
    [
        new("You", "Is a reservation released when the payment is declined?", To: "PowerReviewer", Mode: "investigate"),
        new("PowerReviewer", "**No.** `ReserveAsync` returns at line 18 and nobody calls `ReleaseAsync`. The stock stays on hold for 15 minutes.", Evidence: ["StockReservation.cs 10–25"],
            Consulted: [new("Tests", "Is there a test for it?", "None, see L12. A small test showed 4% of 1,200 orders affected.")]),
        new("You", "I tested the happy path. Fine by me.")
    ];
    private static readonly CommentPlace Place = new("src/StockReservation.cs", 16, 18, "        var paid = await payments.ChargeAsync(order.Total, ct);\r\n        if (!paid.Succeeded)\r\n            return Receipt.Declined(paid.Reason);");
    private static readonly Brief Basic = new("comment", Talk, Place: Place, Subject: "Keep stock aside");

    private static string Says(string text, params string[] notes) => ReviewJson.Write(new Composed(text, notes));
    private static Task<Reworded> Write(RewriterTests.Model model, Brief? brief = null) => new Rewriter(RewriterTests.Profile, model).ComposeAsync(brief ?? Basic);
    private static async Task<string[]> Notes(string text, Brief? brief = null) => (await Write(new(Says(text)), brief)).Notes;

    [Fact]
    public async Task TheModelKnowsWhatWasSaidAndWhereItGoes()
    {
        var model = new RewriterTests.Model(Says("A declined payment never calls `ReleaseAsync`. Can we release the hold there?", "Nobody ran this against the real gateway."));
        var result = await Write(model, Basic with { Samples = ["nit: maybe rename this?"], Known = ["A decline keeps the hold."], Instruction = "Mention the timeout", Suggest = true });
        Assert.Equal("A declined payment never calls `ReleaseAsync`. Can we release the hold there?", result.Text);
        Assert.Equal(["Nobody ran this against the real gateway."], result.Notes);
        var asked = Assert.Single(model.Asked);
        Assert.Empty(asked.Tools);
        Assert.Equal(("deep-thinker", null), (asked.Settings.Model, asked.Settings.Effort));
        // Without a marked part, the last answer is the point, not the last word.
        Assert.StartsWith("**No.**", model.Input.Required("point"));
        Assert.Equal(("16–18", "src/StockReservation.cs"), (model.Input.GetProperty("place").Required("lines"), model.Input.GetProperty("place").Required("file")));
        Assert.DoesNotContain('\r', model.Input.GetProperty("place").Required("code"));
        Assert.Equal("Tests", model.Input.GetProperty("conversation")[1].GetProperty("consulted")[0].Required("speaker"));
        Assert.Equal("nit: maybe rename this?", model.Input.GetProperty("samples")[0].GetString());
        Assert.Contains("one ```suggestion block", asked.Instructions);
        Assert.Contains("form that fits", asked.Instructions);
        Assert.Contains("“", ReviewJson.WriteReadable("“")); // Readable text, so quotes don't cost six characters each.
        model = new(Says("Fine."));
        await Write(model, Basic with { Approach = "question", Voice = "short", Evidence = false, Point = "Only the timeout" });
        Assert.Equal("Only the timeout", model.Input.Required("point"));
        Assert.Contains("Never use a ```suggestion block", model.Asked[0].Instructions);
        Assert.Contains("at most 30 words", model.Asked[0].Instructions);
        Assert.Contains("Leave out how it was found", model.Asked[0].Instructions);
        // When the code went on, the text is about the code as it is now, or about lines that are gone.
        await Write(model, Basic with { Place = Place with { Newer = true } });
        Assert.Contains("place has it as it is now", model.Asked[^1].Instructions);
        await Write(model, Basic with { Place = new("src/StockReservation.cs", Newer: true) });
        Assert.Contains("are different now", model.Asked[^1].Instructions);
    }

    [Theory]
    [InlineData("Shouldn't this call `ReleaseAsync` when the payment is declined? The hold stays for 15 minutes.")]
    [InlineData("There are 3 ways out of `ReserveAsync` and only one takes the stock. Line 17 is one of them, L12 another.")]
    [InlineData("4% of 1200 orders are affected. `await payments.ChargeAsync(...)` can also throw, and `null` is fine.")]
    [InlineData("In a small test the hold stayed. I tested the happy path, that one works.")]
    [InlineData("1. It stays on hold.\n2. Nobody releases it.")]
    public async Task WhatTheConversationSaysNeedsNoNote(string text)
    {
        var model = new RewriterTests.Model(Says(text));
        Assert.Empty((await Write(model)).Notes);
        Assert.Single(model.Asked);
    }

    [Theory]
    [InlineData("Call `ReleaseHolds` here.", "`ReleaseHolds`")]
    [InlineData("The hold stays for 25 minutes.", "25")]
    [InlineData("The hold stays for 18 minutes.", "18")]
    [InlineData("Line 77 keeps the hold.", "77")]
    [InlineData("See https://example.org/holds.", "https://example.org/holds")]
    [InlineData("As the agent found, the hold stays.", "the agent")]
    [InlineData("An AI noticed that the hold stays.", "AI")]
    [InlineData("Challenger thinks the hold stays.", "Challenger thinks")]
    [InlineData("I measured it: the hold stays.", "I measured")]
    public async Task WhatNobodySaidIsWrittenAgainAndThenNamed(string text, string named)
    {
        var talk = Basic with { Conversation = [.. Talk, new("Challenger", "It holds.")], Point = Talk[1].Text };
        var model = new RewriterTests.Model(Says(text), Says("The hold stays."));
        var result = await Write(model, talk);
        Assert.Equal("The hold stays.", result.Text);
        Assert.Empty(result.Notes);
        Assert.Contains(named, model.Asked[1].Instructions);
        // If the model insists, the author gets to know.
        Assert.Contains(await Notes(text, talk), n => n.Contains(named));
    }

    [Fact]
    public async Task TheBetterOfTwoVersionsWins()
    {
        Assert.Equal("Call `Foo` here.", (await Write(new(Says("Call `Foo` here."), Says("I measured `Bar` for 77 days.")))).Text);
        // An unusable second reply doesn't lose the first.
        Assert.Equal("Call `Foo` here.", (await Write(new(Says("Call `Foo` here."), "{\"oops\":1}"))).Text);
        var model = new RewriterTests.Model(Says(string.Join(' ', Enumerable.Repeat("word", 140))), Says("Release it?"));
        Assert.Equal("Release it?", (await Write(model)).Text);
        Assert.Contains("far too long: 140 words", model.Asked[1].Instructions);
        // Length is a matter of taste. It needs no warning.
        Assert.Empty(await Notes(string.Join(' ', Enumerable.Repeat("word", 140))));
    }

    [Fact]
    public async Task CodeAboutAgentsMayTalkAboutAgents()
    {
        var about = Basic with { Place = new("src/Agents/ConversationStore.cs", 3, 3, "var agent = AIClient.Create();") };
        Assert.Empty(await Notes("Doesn't the agent need a timeout? The AI and the conversation outlive it.", about));
        Assert.Empty(await Notes("Is the user agent set?", Basic with { Place = Place with { Before = "request.Headers.UserAgent" } }));
        Assert.NotEmpty(await Notes("As we discussed, the hold stays."));
        Assert.Empty(await Notes("As discussed above, the hold stays.", Basic with { Kind = "reply", Discussion = [new("Dana", "Why?")] }));
        // Somebody who did it may say so, and so may the discussion.
        Assert.Empty(await Notes("We tried this before.", Basic with { Discussion = [new("Dana", "We tried a queue once.")] }));
    }

    [Fact]
    public async Task ASuggestionReplacesExactlyTheseLines()
    {
        var suggest = Basic with { Suggest = true, Approach = "suggestion" };
        const string change = "if (!paid.Succeeded)\n{\n    await stock.ReleaseAsync(ct);\n}";
        // Models like to start code at the first column.
        var result = await Write(new(Says($"Release it:\n\n```suggestion\n{change}\n```")), suggest);
        Assert.Equal("Release it:\n\n```suggestion\n        if (!paid.Succeeded)\n        {\n            await stock.ReleaseAsync(ct);\n        }\n```", result.Text);
        Assert.Empty(result.Notes);
        var kept = $"```suggestion\n    {change.Replace("\n", "\n    ")}\n```";
        Assert.Equal(kept, (await Write(new(Says(kept)), suggest)).Text);
        // Where no lines would be replaced, it is only code.
        Assert.Equal($"```\n{change}\n```", (await Write(new(Says($"```suggestion\n{change}\n```")))).Text);
        Assert.Contains(await Notes($"```suggestion\n{Place.Code!.Replace("\r", "")}\n```", suggest), n => n.Contains("doesn't change anything"));
        Assert.Contains(await Notes($"```suggestion\n{change}\n```\nor\n```suggestion\nreturn;\n```", suggest), n => n.Contains("more than one"));
        // Names in new code can be new. Comments in it are code.
        var xml = "```suggestion\n        <!-- Kept -->\n        <NewThing/>\n```";
        Assert.Equal(xml, (await Write(new(Says(xml)), suggest)).Text);
    }

    [Theory]
    [InlineData("```markdown\nRelease it:\n\n```csharp\nRelease();\n```\n```", "Release it:\n\n```csharp\nRelease();\n```")]
    [InlineData("Release it:\n```csharp\nRelease();", "Release it:\n```csharp\nRelease();\n```")]
    [InlineData("@<11111111-1122-3344-5566-778899001122> release it<!-- by a model -->", "release it")]
    [InlineData("\r\nRelease it.\r\nNow.\r\n", "Release it.\nNow.")]
    public async Task HabitsOfModelsAreTidiedUp(string text, string expected) => Assert.Equal(expected, (await Write(new(Says(text)))).Text);

    [Fact]
    public async Task AConclusionIsForTheirEyesOnly()
    {
        var model = new RewriterTests.Model(Says("A declined payment keeps the hold for 15 minutes. The agent checked the code. Open: how often that happens.", "Never shown"));
        var result = await Write(model, new("conclusion", Talk, Samples: ["never needed"]));
        Assert.Empty(result.Notes);
        Assert.Contains("weeks later", model.Asked[0].Instructions);
        Assert.False(model.Input.GetProperty("samples").ValueKind == JsonValueKind.Array);
        Assert.Contains((await Write(new(Says("It takes 25 minutes.")), new("conclusion", Talk))).Notes, n => n.Contains("25"));
    }

    [Fact]
    public async Task WhatCannotBeWrittenIsRefused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Write(new("x"), new("comment", [Talk[0]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Write(new("x"), Basic with { Kind = "poem" }));
        await Assert.ThrowsAsync<ArgumentException>(() => Write(new("x"), Basic with { Approach = "shout" }));
        await Assert.ThrowsAsync<ArgumentException>(() => Write(new("x"), Basic with { Voice = "pirate" }));
        await Assert.ThrowsAsync<AgentOutputException>(() => Write(new("{\"oops\":1}")));
        await Assert.ThrowsAsync<AgentOutputException>(() => Write(new(Says("  "))));
        var unsure = new RewriterTests.Model("{\"oops\":1}", Says("Release it?"));
        Assert.Equal("Release it?", (await Write(unsure)).Text);
    }
}
