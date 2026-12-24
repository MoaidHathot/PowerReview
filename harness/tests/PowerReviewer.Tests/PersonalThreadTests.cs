using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;
using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

public sealed class PersonalThreadTests : IReviewPublisher, IReviewModule, IAgentRuntime, IServiceWaitSource, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private const string Url = "https://dev.azure.com/org/proj/_git/App/pullrequest/41";
    private readonly Location _where = new("Order.cs", 3, 3, "right");
    private Subject _subject = null!;
    private ReviewSession _session = null!;
    private PullRequestModule _publisher = null!;
    private bool _missing;
    private bool _repair;
    private int _repairs;
    private bool _large;
    private Action<TimeSpan>? _wait;
    public IDisposable ObserveWaits(Action<TimeSpan> credit)
    {
        _wait = credit;
        return new CancellationTokenSource();
    }
    public string Name => "pr";
    public void Dispose() { _publisher?.Dispose(); Directory.Delete(_root, true); }
    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct)
    {
        _wait?.Invoke(TimeSpan.FromSeconds(10));
        return Task.FromResult(_subject);
    }
    public Task<Discussions> DiscussionsAsync(Subject subject, CancellationToken ct) => Task.FromResult(new Discussions(
        _session.Revision, [], _session.Threads.Items.Select(t => new PersonalThread(t.Id, _where, 1, t.Status.ToString(),
            t.Status == ThreadStatus.Active, SessionService.DiscussionVersion(_session, t),
            [new(1,"Me",true,"Validate quantity.","",false),new(2,"Author",false,"Changed it.","",false)], false)).ToArray()));
    public Task<DeliveryReceipt> DeliverAsync(Subject subject, ReviewReport report, DeliveryMode mode, CancellationToken ct) =>
        _publisher.DeliverAsync(subject,report,mode,ct);

    public Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
    {
        if (_large && assignment.Role=="reconciler")
        {
            Assert.True(assignment.Input.Length < 96000);
            return Task.FromResult(new AgentResponse(ReviewJson.Write(new Links([]))));
        }
        if (_large && assignment.Role=="verifier")
            return Task.FromResult(new AgentResponse(ReviewJson.Write(new Verification(FindingState.Lead,"Uncertain",.5,["p1"]))));
        if (assignment.Role != "followup")
        {
            Assert.DoesNotContain("Validate quantity.",assignment.Input);
            var issues = _large && assignment.Role=="whole" ? Enumerable.Range(0,73).Select(i=>new Concern(
                "Guard " + i,"Negative",new string('x',1800) + i,"Failure","Check",Severity.High,"guard",_where,["p1"])).ToArray() : [];
            return Task.FromResult(new AgentResponse(ReviewJson.Write(new Inspection("Checked", ["p1"], issues))));
        }
        if (assignment.Id.StartsWith("citations:", StringComparison.Ordinal))
        {
            _repairs++;
            Assert.Empty(assignment.Tools);
            return Task.FromResult(new AgentResponse(ReviewJson.Write(new CitationRepairs(_repair ?
                [new CitationRepair(1,[new("p1", "Order.cs", "3", "right")])] : []))));
        }
        Assert.Contains("Changed it.", assignment.Input);
        using var doc = JsonDocument.Parse(assignment.Input);
        var answers = doc.RootElement.GetProperty("threads").EnumerateArray().Select(t =>
        {
            int id = t.GetProperty("thread_id").GetInt32();
            var (outcome, action) = id switch
            {
                1 => (FollowUpOutcome.Regressed, ThreadAction.Reopen),
                2 => (FollowUpOutcome.Addressed, ThreadAction.Resolve),
                3 => (FollowUpOutcome.Obsolete, ThreadAction.Close),
                4 => (FollowUpOutcome.Addressed, ThreadAction.Like),
                _ => (FollowUpOutcome.StillApplies, ThreadAction.Reply)
            };
            return new ThreadCheck(id, outcome, action, "Compared the updated guard.",.99,
                [_missing || _repair && id == 1 ? "other-snapshot" : "p1: Order.cs:3"], "Negative quantities still pass.");
        });
        return Task.FromResult(new AgentResponse(ReviewJson.Write(new ThreadChecks(answers.ToArray()))));
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(false,false,true)]
    [InlineData(false,true,false)]
    public async Task ManualFeedbackIsReassessedAndOnlySupportedDecisionsBecomeUnapprovedDrafts(bool missing, bool large, bool repair)
    {
        _missing = missing;
        _repair = repair;
        _large = large;
        var config = new PowerReviewConfig { DataDir = _root };
        var sessions = new SessionStore(config);
        _publisher = new PullRequestModule(config);
        var id = ReviewSession.ComputeId(ProviderType.AzDo,"org","proj","App",41);
        _session = new() { Id = id, LocalIdentity = new() { Id = "me" },
            Provider = new() { Type = ProviderType.AzDo, Organization = "org",Project = "proj",Repository = "App" },
            PullRequest = new() { Id = 41, Url = Url }, Files = [new() { Path = "Order.cs" }],
            Iteration = new() { Id = 2, SourceCommit = new string('a',40), TargetCommit = new string('b',40), CommonCommit = new string('b',40) } };
        foreach (var number in Enumerable.Range(1,5)) _session.Threads.Items.Add(new() { Id = number,
            Status = number==1 ? ThreadStatus.Fixed : ThreadStatus.Active, Comments = [
                new() { Id=1, Author = new() { Id = "me" }, Body = "Validate quantity." },
                new() { Id=2, Author = new() { Id = "other" }, Body = "Changed it." }] });
        sessions.Save(_session);
        var snapshot = await _publisher.Reviews.PrepareReviewSnapshotAsync(Url);
        _subject = new(snapshot.Comparison, snapshot.Id,"Order","",[new("p1",_where,"return quantity != 0;")],[],
            new(){["workspace"]="default",["resource"]=id,["source"]=snapshot.Iteration.SourceCommit!,["iteration"]="2"});
        var harness = new ReviewHarness(new(Path.Combine(_root,"runs")),new("test",new(MaxAgents:64, MaxTools:128),new(),"config"),[this],new VerifiedReview(),
            new Dictionary<string,IAgentRuntime>{{"copilot",this}},publisher:this);
        var report = await harness.Start(new(new("pr",Url),Delivery:DeliveryMode.Drafts)).Completion;
        Assert.Contains(harness.Open(report.RunId).Events(), e=>e.Kind=="service_wait");
        if (large)
        {
            Assert.Equal(73,report.Observations.Length);
            Assert.Contains(report.Limitations,l=>l.Contains("reserved for later stages"));
            Assert.DoesNotContain(report.Limitations,l=>l.StartsWith("reconcile:"));
            Assert.True(report.Usage!.AgentCalls <= 64);
        }
        Assert.Equal(5,report.ThreadReviews!.Length);
        var state = sessions.Load(id)!;
        Assert.Equal(ThreadStatus.Fixed,state.Threads.Items[0].Status);
        if (missing)
        {
            Assert.Equal(2,_repairs);
            Assert.All(report.ThreadReviews,t=>{
                Assert.Equal(FollowUpOutcome.NeedsHuman,t.Outcome);
                Assert.Equal("invalid_citation", t.EvidenceIssue);
                Assert.Equal(ThreadAction.None,t.Action);
            });
            Assert.Empty(state.DraftOperations);
            return;
        }
        Assert.Equal(repair ? 1 : 0,_repairs);
        Assert.All(report.ThreadReviews,t=>Assert.Equal(["p1"],t.Evidence));
        Assert.Equal(6,state.DraftOperations.Count);
        Assert.All(state.DraftOperations.Values, d=>{ Assert.Equal(DraftStatus.Draft,d.Status); Assert.True(d.IsAiAuthored); Assert.NotNull(d.DiscussionVersion); });
        Assert.Contains(state.DraftOperations.Values,d=>d.ThreadId==1 && d.ToThreadStatus==ThreadStatus.Active);
        Assert.Contains(state.DraftOperations.Values,d=>d.ThreadId==1 && d.ParentCommentId==2 && d.Body=="Negative quantities still pass.");
        Assert.Contains(state.DraftOperations.Values,d=>d.ThreadId==2 && d.ToThreadStatus==ThreadStatus.Fixed);
        Assert.Contains(state.DraftOperations.Values,d=>d.ThreadId==3 && d.ToThreadStatus==ThreadStatus.Closed);
        Assert.Contains(state.DraftOperations.Values,d=>d.ThreadId==4 && d.Reaction==CommentReaction.Like && d.CommentId==2);
        var original=state.DraftOperations.Values.First(d=>d.ThreadId==1);
        state.Threads.Items[0].Comments[1].Body="New reply";
        Assert.NotEqual(original.DiscussionVersion,SessionService.DiscussionVersion(state,state.Threads.Items[0]));
    }
}
