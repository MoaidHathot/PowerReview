using System.Collections.Concurrent;
using System.Text.Json;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

/// <summary>Agents that talk with the user and with each other.</summary>
public sealed class ConversationTests : IDisposable, IReviewModule, IAgentRuntime
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly ConcurrentQueue<AgentAssignment> _calls = new();
    private Func<AgentAssignment, CancellationToken, Task<Answer>> _say = (_, _) => Task.FromResult(new Answer("Fine.", []));
    public void Dispose() => Directory.Delete(_root, true);
    public string Name => "changes";
    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct) => Task.FromResult(new Subject("v1", "s1", "Checkout", "Reads the stock.",
        [new("p1", new("Checkout.cs", 1, 9, "right"), "var stock = Load();")], [], new() { ["kind"] = "pr" }));
    public async Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
    {
        _calls.Enqueue(assignment);
        return new(ReviewJson.Write(await _say(assignment, ct)));
    }

    private static readonly Participant Lead = new("ask", "PowerReviewer", "You know this review."), Performance = new("performance", "Performance", "You measure.", "What it costs"), Tests = new("tests", "Tests", "You test.", "What would catch it");
    private Task<ReviewReport> Ask(Dialogue? dialogue = null, int parallelism = 1, ConversationTurn[]? before = null, Budget? budget = null, IReviewModule? module = null, AgentImage[]? images = null, int retries = 1)
    {
        var agents = new[] { "default", "ask", "performance", "tests" }.ToDictionary(role => role, _ => new AgentSettings());
        var harness = new ReviewHarness(new(_root), new("reviewer", budget ?? new(Parallelism: parallelism), agents, "id", retries) { Images = images ?? [] }, [module ?? this], new VerifiedReview(),
            new Dictionary<string, IAgentRuntime> { ["copilot"] = this });
        var request = new ReviewRequest(new((module ?? this).Name, "target"), Question: "Is this fine?", Conversation: before, Dialogue: dialogue ?? new("investigate", Lead, [Performance, Tests]));
        return harness.Start(request).Completion.WaitAsync(TimeSpan.FromSeconds(20));
    }
    private static async Task<JsonElement> Consult(AgentAssignment lead, string agent, string task, CancellationToken ct = default) =>
        ReviewJson.Read<JsonElement>(await lead.Tools.Single(t => t.Name == "consult").Call(JsonSerializer.SerializeToElement(new { agent, task }), ct));
    private static JsonElement Input(AgentAssignment assignment) => ReviewJson.Read<JsonElement>(assignment.Input);

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task OnePlaceIsEnoughForAnAgentAndEverybodyItAsks(int places)
    {
        int busy = 0, most = 0;
        var both = new TaskCompletionSource();
        _say = async (a, ct) =>
        {
            if (a.Id == "ask")
            {
                var told = await Task.WhenAll(Consult(a, "performance", "What does it cost?", ct), Consult(a, "Tests", "Is it covered?", ct));
                // Its own place is its own again. Asking once more has to work just the same.
                var again = await Consult(a, "performance", "And twice?", ct);
                Assert.Equal(["Performance", "Tests"], told.Select(t => t.Required("agent")));
                return new($"{told[0].Required("text")} {told[1].Required("text")} {again.Required("text")}", []);
            }
            most = Math.Max(most, Interlocked.Increment(ref busy));
            if (places > 1 && busy == 2) both.TrySetResult();
            // With room for both they have to meet here.
            if (places > 1 && Input(a).GetProperty("assignment").Required("task") != "And twice?") await both.Task.WaitAsync(ct);
            else await Task.Delay(30, ct);
            Interlocked.Decrement(ref busy);
            return new($"[{a.Role}: {Input(a).GetProperty("assignment").Required("task")}]", []);
        };
        var answer = (await Ask(parallelism: places)).Answer!;
        Assert.Equal("[performance: What does it cost?] [tests: Is it covered?] [performance: And twice?]", answer.Text);
        Assert.Equal(places == 1 ? 1 : 2, most);
        Assert.Equal(["Performance", "Tests", "Performance"], answer.Team!.Select(t => t.Name));
        Assert.Equal(["ask", "performance", "tests"], answer.Contributors);
        var helper = _calls.First(c => c.Role == "performance");
        Assert.Contains("Your name is Performance. You measure.", helper.Instructions);
        Assert.Contains("PowerReviewer answers the user", helper.Instructions);
        Assert.DoesNotContain(helper.Tools, t => t.Name == "consult");
        Assert.DoesNotContain(_calls, c => c.Id == "synthesis");
    }

    [Fact]
    public async Task AColleagueThatFailsDoesNotTakeTheAnswerAlong()
    {
        _say = async (a, ct) =>
        {
            if (a.Id != "ask") throw new IOException("The line is dead.");
            var told = await Consult(a, "performance", "What does it cost?", ct);
            Assert.False(told.TryGetProperty("text", out _));
            await Assert.ThrowsAsync<ArgumentException>(() => Consult(a, "nobody", "Hello?", ct));
            return new("Without numbers: " + told.Required("problem"), []);
        };
        var answer = (await Ask()).Answer!;
        Assert.Equal("Without numbers: The line is dead.", answer.Text);
        Assert.Equal("The line is dead.", Assert.Single(answer.Team!).Problem);
    }

    [Fact]
    public async Task ACallThatWasCutShortStillCounts()
    {
        var waiting = new TaskCompletionSource();
        _say = async (a, ct) =>
        {
            if (a.Id == "synthesis") return new("Now with numbers.", []);
            if (a.Role == "performance") { await waiting.Task; return new("Two milliseconds.", []); }
            using var impatient = new CancellationTokenSource(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Consult(a, "performance", "What does it cost?", impatient.Token));
            waiting.SetResult();
            return new("I can't say.", [], AskUser: new("How many orders?"), Memory: ["It loads once."], Title: "Loading stock");
        };
        var answer = (await Ask()).Answer!;
        Assert.Equal("Now with numbers.", answer.Text);
        var synthesis = _calls.Single(c => c.Id == "synthesis");
        Assert.Contains("Two milliseconds.", synthesis.Input);
        Assert.Contains("I can't say.", synthesis.Input);
        Assert.Empty(synthesis.Tools);
        // What only the first answer had isn't lost.
        Assert.Equal(("How many orders?", "Loading stock"), (answer.Inquiry!.Question, answer.Title));
        Assert.Equal(["It loads once."], answer.Memory!);
    }

    [Fact]
    public async Task AnAgentThatStartsAgainWithoutToolsHearsItsColleaguesOnceMore()
    {
        _say = async (a, ct) =>
        {
            if (a.Id == "synthesis") return new("Both together.", []);
            if (a.Role == "performance") return new("Two milliseconds.", []);
            if (a.Tools.Length == 0) return new("Starting over.", []);
            await Consult(a, "performance", "What does it cost?", ct);
            throw new TimeoutException();
        };
        Assert.Equal("Both together.", (await Ask()).Answer!.Text);
        Assert.Contains("Two milliseconds.", _calls.Single(c => c.Id == "synthesis").Input);
    }

    [Fact]
    public async Task WhoHasNoToolNamesItsColleagues()
    {
        _say = (a, _) => Task.FromResult(a.Id == "ask" ? new Answer("Let me ask.", [], DelegateTo: ["tests", "unknown", "performance", "tests"]) : new($"{a.Id} by {a.Role}", []));
        var answer = (await Ask()).Answer!;
        Assert.Equal("synthesis by ask", answer.Text);
        Assert.Equal(["ask", "tests", "performance"], answer.Contributors);
        _calls.Clear();
        // Somebody who was asked for alone stays alone.
        answer = (await Ask(new("explore", Lead, []))).Answer!;
        Assert.Equal("Let me ask.", answer.Text);
        Assert.Null(answer.Team);
        Assert.DoesNotContain(Assert.Single(_calls).Tools, t => t.Name == "consult");
        Assert.Contains("Answer alone.", _calls.Single().Instructions);
    }

    [Fact]
    public async Task EverybodyRecognizesItsOwnWords()
    {
        ConversationTurn[] before = [new("You", "Start", To: "PowerReviewer", Mode: "explore"), new("PowerReviewer", "It loads once.", Model: "m1", Consulted: [new("Performance", "Cost?", "Two ms.")]),
            new("You", "בטוח? That's it → sure?", To: "Performance"), new("Performance", "Yes.")];
        _say = async (a, ct) => { if (a.Id == "ask") await Consult(a, "performance", "Again?", ct); return new("Fine.", []); };
        await Ask(before: before);
        Assert.DoesNotContain("\\u", _calls.First().Input);
        bool[] Own(string id) => [.. Input(_calls.Single(c => c.Id == id)).GetProperty("conversation").EnumerateArray().Select(t => t.TryGetProperty("you", out var you) && you.GetBoolean())];
        Assert.Equal([false, true, false, false], Own("ask"));
        Assert.Equal([false, false, false, true], Own("consult-1"));
        var turns = Input(_calls.Single(c => c.Id == "consult-1")).GetProperty("conversation");
        Assert.True(turns[1].GetProperty("consulted")[0].GetProperty("you").GetBoolean());
        Assert.Equal(("PowerReviewer", "explore"), (turns[0].Required("to"), turns[0].Required("mode")));
        Assert.Contains("PowerReviewer, one of the AI agents", _calls.Single(c => c.Id == "ask").Persona);
        Assert.Contains("challenged", (await Mode("challenge")).Instructions);
        Assert.DoesNotContain("challenged", (await Mode("explore")).Instructions);

        async Task<AgentAssignment> Mode(string mode) { _calls.Clear(); await Ask(new(mode, Lead, [Performance])); return _calls.First(); }
    }

    [Fact]
    public async Task OldTurnsMakeRoomForNewOnes()
    {
        var budget = new Budget(MaxInputChars: 30000);
        var before = Enumerable.Range(0, 60).SelectMany(n => new ConversationTurn[] { new("You", $"Question {n}: " + new string('q', 300)), new("PowerReviewer", $"Answer {n}: " + new string('a', 900)) }).ToArray();
        await Ask(new("investigate", Lead, [], Memory: ["Decided on Tuesday."]), before: before, budget: budget);
        var call = Assert.Single(_calls);
        Assert.InRange(call.Input.Length + call.Instructions.Length + call.OutputSchema.Length, 15000, budget.MaxInputChars);
        var turns = Input(call).GetProperty("conversation").EnumerateArray().Select(t => (t.Required("speaker"), t.Required("text"))).ToArray();
        Assert.StartsWith("Question 0:", turns[0].Item2);
        Assert.Equal("note", turns[1].Item1);
        Assert.StartsWith("Answer 59:", turns[^1].Item2);
        Assert.Contains($"{120 - (turns.Length - 2) - 1} turns are left out", turns[1].Item2);
        Assert.Equal("Decided on Tuesday.", Input(call).GetProperty("memory")[0].GetString());
        _calls.Clear();
        await Ask(before: before[..2], budget: budget);
        Assert.Equal(2, Input(_calls.First()).GetProperty("conversation").GetArrayLength());
    }

    [Fact]
    public async Task ANumberIsOnlyMeasuredIfSomebodyMeasuredIt()
    {
        string[] columns = ["Size", "ms"];
        string[][] rows = [["1", "2"], ["10", "19"]];
        _say = (_, _) => Task.FromResult(new Answer("See.", [], Exhibits: [new("Seen", FigureKind.Line, columns, rows, "p1", FigureBasis.Measured), new("Claimed", FigureKind.Line, columns, rows, "made-up", FigureBasis.Measured),
            new("Guessed", FigureKind.Scatter, columns, rows, Basis: FigureBasis.Estimated, Note: "Linear"), new("Old format", FigureKind.Bar, columns, rows, "p1"), new("Broken", FigureKind.Bar, columns, [["1"]]), new("One column", FigureKind.Line, ["Size"], [["1"]])]));
        var figures = (await Ask()).Answer!.Exhibits;
        Assert.Equal([("Seen", FigureBasis.Measured, "p1"), ("Claimed", null, null), ("Guessed", FigureBasis.Estimated, null), ("Old format", FigureBasis.Measured, "p1")],
            figures.Select(f => (f.Title, f.Basis, f.Evidence)));
    }

    [Fact]
    public async Task WhatStaysOfAnAnswerIsShortAndTidy()
    {
        _say = (_, _) => Task.FromResult(new Answer("Depends.", [], AskUser: new(" How many orders?\n", "", ["Few", " Few ", "", "Many", .. Enumerable.Range(0, 9).Select(n => $"More {n}")]),
            Memory: [.. Enumerable.Range(0, 20).Select(n => $"Point\n {n}"), " "], Title: "\"Loading the stock.\"\n"));
        var answer = (await Ask()).Answer!;
        Assert.Equal(("How many orders?", (string?)null, 6), (answer.Inquiry!.Question, answer.Inquiry.Why, answer.Inquiry.Options!.Length));
        Assert.Equal(12, answer.Memory!.Length);
        Assert.Equal(("Point 0", "Loading the stock"), (answer.Memory[0], answer.Title));
        _say = (_, _) => Task.FromResult(new Answer("Yes.", [], AskUser: new(" "), Title: ""));
        answer = (await Ask()).Answer!;
        Assert.Null(answer.Inquiry);
        Assert.Null(answer.Title);
        Assert.Null(answer.Memory);
    }

    [Fact]
    public async Task AConversationNeedsNoReview()
    {
        var long_ = new string('x', 40000);
        string rest = "";
        _say = async (a, ct) =>
        {
            rest = ReviewJson.Read<JsonElement>(await a.Tools.Single(t => t.Name == "context_read").Call(JsonSerializer.SerializeToElement(new { name = "spec.md (2)", offset = 39990 }), ct)).GetProperty("result").Required("content");
            return new("From the spec.", [], Citations: [new("attached:spec.md", "The spec", "Line 1"), new("attached:other.md", "Nowhere")]);
        };
        var answer = (await Ask(new("explore", new("generalist", "Generalist", "Anything."), []), module: new WithReferences(new ChatModule(), [], [new("spec.md", "", "One day."), new("spec.md", "", long_)]),
            images: [new("sketch.png", "image/png", "aGk=")])).Answer!;
        var call = Assert.Single(_calls);
        var input = Input(call);
        Assert.Equal(JsonValueKind.Null, input.GetProperty("brief").ValueKind);
        Assert.Equal([("spec.md", 0), ("spec.md (2)", 40000 - (96000 / 5 - 8))], input.GetProperty("materials").EnumerateArray().Select(m => (m.Required("name"), m.GetProperty("omitted_characters").GetInt32())));
        Assert.Contains("No pull request", call.Instructions);
        Assert.DoesNotContain("Changes are numbered", call.Instructions);
        Assert.Equal("sketch.png", Assert.Single(call.Images).Name);
        Assert.Equal(["attached:spec.md"], answer.Citations.Select(c => c.Evidence));
        Assert.Equal("xxxxxxxxxx", rest);
        Assert.Equal("spec.md (2)", Assert.Single(answer.AlsoRead!).Label);
    }

    [Fact]
    public void AnswersFromEarlierVersionsCanStillBeRead()
    {
        var answer = ReviewJson.Read<ConversationAnswer>("""{"text":"x","proposed_body":null,"citations":[],"exhibits":[{"title":"t","kind":"bar","columns":["a","b"],"rows":[["x","1"]],"evidence":"p1"}],"contributors":["ask"]}""");
        Assert.Equal((FigureKind.Bar, "p1", (FigureBasis?)null), (answer.Exhibits[0].Kind, answer.Exhibits[0].Evidence, answer.Exhibits[0].Basis));
        Assert.Equal("{\"speaker\":\"You\",\"text\":\"Hi\"}", ReviewJson.Write(new ConversationTurn("You", "Hi")));
        // Nothing about a conversation shows up where there is none.
        Assert.DoesNotContain("dialogue", ReviewJson.Write(new ReviewRequest(new("pr", "x"))));
    }

    [Fact]
    public void EverybodyIsInvitedWithoutChangingWhoReviews()
    {
        var mine = new ReviewerProfile(Agents: new() { ["default"] = new(Model: "m1"), ["architect"] = new(Model: "mine"), ["security"] = new() },
            Experiments: new(Runner: "local", Roles: ["ask"]));
        var invited = ConversationAgents.Invite(mine, ownChecks: false);
        Assert.Equal(("mine", "m1"), (invited.Agents!["architect"].Model, invited.Agents["challenger"].Model));
        Assert.Equal(["ask"], invited.Experiments!.Roles!);
        Assert.Contains("generalist", ConversationAgents.Invite(mine, ownChecks: true).Experiments!.Roles!);
        Assert.Equal(3, mine.Agents!.Count);
        var team = ConversationAgents.Team(invited, "generalist", review: false).Select(p => p.Name).ToArray();
        Assert.DoesNotContain("PowerReviewer", team);
        Assert.DoesNotContain("Generalist", team);
        Assert.Equal(("Researcher", "Security"), (team[0], team[^1]));
        Assert.Contains("PowerReviewer", ConversationAgents.Team(invited, "generalist", review: true).Select(p => p.Name));
        Assert.Equal(["ask", "generalist", "challenger"], new[] { ConversationAgents.Lead("investigate", true), ConversationAgents.Lead("explore", false), ConversationAgents.Lead("challenge", true) });
        // The specialists of a review are part of its identity. An interrupted one couldn't continue if a conversation added to them.
        Assert.Equal(["correctness", "performance", "compatibility", "tests", "editor"], ReviewPolicy.Specialists.Keys);
    }
}
