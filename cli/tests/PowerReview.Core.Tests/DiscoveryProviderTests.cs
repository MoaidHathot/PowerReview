using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Tests;

public class DiscoveryProviderTests
{
    [Fact]
    public async Task LatestDecisionComesFromTimestampedSystemEventsNotReviewerOrThreadOrder()
    {
        var client = new AzDoProvider("org", "project", "repo", "Bearer fixture", handler: new FakeHttp(_ => """
            {"value":[
              {"id":2,"publishedDate":"2026-12-22T14:00:00Z","properties":{"CodeReviewThreadType":{"$value":"VoteUpdate"},"CodeReviewVoteResult":{"$value":"-5"},"CodeReviewVotedByIdentity":{"$value":"2"}},"identities":{"1":{"id":"other","displayName":"Someone"},"2":{"id":"me","displayName":"Reviewer"}},"comments":[{"commentType":"system"}]},
              {"id":1,"publishedDate":"2026-12-21T14:00:00Z","properties":{"CodeReviewThreadType":{"$value":"VoteUpdate"},"CodeReviewVoteResult":{"$value":10}},"identities":{"1":{"id":"other","displayName":"Someone"}},"comments":[{"commentType":3}]},
              {"id":3,"comments":[{"id":1,"commentType":"text","content":"Still waiting"}]}
            ]}
            """));
        var result = await client.ReadDiscussionAsync(42, null, null, default);
        Assert.Equal(3, Assert.Single(result.Threads).Id);
        Assert.Equal("me", result.LatestVote?.Id);
        Assert.Equal(-5, result.LatestVote?.Vote);
    }

    [Fact]
    public async Task ShortPagesAreNotTerminalAndOffsetCountsRawRows()
    {
        var offsets = new List<int>();
        var client = new AzDoProvider("org", "project", "repo", "Bearer fixture", handler: new FakeHttp(request =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var offset = int.Parse(query["$skip"] ?? "0");
            offsets.Add(offset);
            return JsonSerializer.Serialize(new { value = Enumerable.Range(1, 211).Skip(offset).Take(73).Select(pullRequestId => new { pullRequestId }) });
        }));
        var result = await client.ActiveAsync("project", default);
        Assert.Equal(211, result.Count);
        Assert.Equal([0, 73, 146, 211], offsets);
    }

    [Fact]
    public async Task RepeatedOffsetPageFailsRatherThanLooping()
    {
        var client = new AzDoProvider("org", "project", "repo", "Bearer fixture", handler: new FakeHttp(_ => """{"value":[{"pullRequestId":1}]}"""));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.ActiveAsync("project", default));
    }

    [Fact]
    public async Task ContinuationWinsOverSkipAndDuplicateIdsAreMerged()
    {
        var client = new AzDoProvider("org", "project", "repo", "Bearer fixture", handler: new Pages());
        var result = await client.ActiveAsync("project", default);
        Assert.Equal([1, 2], result.Select(p => p.PullRequestId));
    }

    private sealed class Pages : HttpMessageHandler
    {
        private int _calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var first = _calls++ == 0;
            if (!first) Assert.Contains("continuationToken=a%2Bb", request.RequestUri!.Query);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { value = Enumerable.Range(1, _calls).Select(pullRequestId => new { pullRequestId }) }),
            };
            if (first) response.Headers.Add("x-ms-continuationtoken", "a+b");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task ReviewerAttributionUsesExplicitEventParticipantsAndOnlyLabelsTheAssistantRoot()
    {
        var client = new AzDoProvider("org", "project", "repo", "Bearer fixture", handler:new FakeHttp(_=>"""
            {"value":[
             {"id":8,"properties":{"CodeReviewThreadType":{"$value":"ReviewersUpdate"},"CodeReviewReviewersUpdatedAddedIdentity":{"$value":"1"},
              "CodeReviewReviewersUpdatedByIdentity":{"$value":"2"},"CodeReviewReviewersUpdatedNumAdded":{"$value":1}},
              "identities":{"1":{"id":"alice"},"2":{"descriptor":"aad.user"}}},
             {"id":9,"properties":{"CodeReviewThreadType":{"$value":"ReviewersUpdate"},"CodeReviewReviewersUpdatedAddedIdentity":{"$value":"1"},
              "CodeReviewReviewersUpdatedByIdentity":{"$value":"2"}},"identities":{"1":{"id":"bob"},"2":{"descriptor":"aadsp.policy"}}},
             {"id":10,"properties":{"CodeReviewThreadType":{"$value":"ReviewersUpdate"},"CodeReviewReviewersUpdatedAddedIdentity":{"$value":"1"},
              "CodeReviewReviewersUpdatedByIdentity":{"$value":"2"},"CodeReviewReviewersUpdatedNumAdded":{"$value":4}},"identities":{"1":{"id":"lee"},"2":{"descriptor":"aad.user"}}},
             {"id":11,"properties":{"GitOpsUserAgent":{"$value":"agent"},"LLMModel":{"$value":"model"}},
              "comments":[{"id":1,"author":{"descriptor":"s2s.bot"},"content":"PR Assistant"},{"id":2,"parentCommentId":1,"author":{"descriptor":"aad.person"},"content":"Thanks"}]}]}
            """));
        var seen = await client.ReadDiscussionAsync(42,null,null,default,"Alice");
        Assert.Equal("manual",seen.ReviewerOrigin);
        Assert.Equal("automatic",(await client.ReadDiscussionAsync(42,null,null,default,"bob")).ReviewerOrigin);
        Assert.Equal("unknown",(await client.ReadDiscussionAsync(42,null,null,default,"lee")).ReviewerOrigin);
        Assert.Equal("unknown",(await client.ReadDiscussionAsync(42,null,null,default,"absent")).ReviewerOrigin);
        Assert.Equal(["external_ai","person"],Assert.Single(seen.Threads).Comments.Select(c=>c.Author.Kind));
    }

    [Fact]
    public async Task DefaultComparisonRequestsBothTrackingEndpointsAndNormalizesFullLines()
    {
        var client = new AzDoProvider("org", "p", "repo", "Bearer fixture", handler: new FakeHttp(request =>
        {
            var q = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            Assert.Equal("17", q["$iteration"]);
            Assert.Equal("17", q["$baseIteration"]);
            return """
                {"value":[{"id":5,"comments":[{"id":1,"content":"note"}],
                 "threadContext":{"filePath":"/notes.md","rightFileStart":{"line":40,"offset":1},"rightFileEnd":{"line":40,"offset":2147483647}},
                 "pullRequestThreadContext":{"iterationContext":{"firstComparingIteration":10,"secondComparingIteration":10},
                     "trackingCriteria":{"firstComparingIteration":17,"secondComparingIteration":17,"origRightFileStart":{"line":23,"offset":1}}}}]}
                """;
        }));
        var thread = Assert.Single(await client.GetTrackedThreadsAsync(42,17,null));
        Assert.Equal(40, thread.LineStart);
        Assert.Null(thread.ColEnd);
        Assert.Equal(23, thread.Tracking!.OriginalRight!.Start);
    }

    [Fact]
    public async Task SuccessfulResponsesCanPauseBackgroundReadsWithoutLosingTheResponse()
    {
        var gate = new AzureTraffic();
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Add("X-RateLimit-Delay", "2.125");
        gate.Observe(response);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://dev.azure.com/example/one/_apis/git/pullrequests");
        using (AzureTraffic.DiscoveryScope())
            await Assert.ThrowsAsync<HttpRequestException>(() => gate.BeforeAsync(request, default));
        Assert.Equal(0, gate.Read().Requests);
        await gate.BeforeAsync(request, default);
        Assert.Equal(1, gate.Read().Searches);
        Assert.True(gate.Read().PausedUntil > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task TrackedThreadsRetainBothOriginalAndMappedCoordinates()
    {
        var client = new AzDoProvider("org", "p", "repo", "Bearer fixture", handler: new FakeHttp(request =>
        {
            var q = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            Assert.Equal("3", q["$iteration"]);
            Assert.Equal("2", q["$baseIteration"]);
            return """
                {"value":[{"id":5,"comments":[{"id":1,"content":"note"}],
                 "threadContext":{"filePath":"/now.cs","rightFileStart":{"line":11,"offset":4}},
                 "pullRequestThreadContext":{"changeTrackingId":44,"iterationContext":{"firstComparingIteration":1,"secondComparingIteration":1},
                    "trackingCriteria":{"firstComparingIteration":2,"secondComparingIteration":3,"origFilePath":"/was.cs","origRightFileStart":{"line":7,"offset":4}}}}]}
                """;
        }));
        var thread = Assert.Single(await client.GetTrackedThreadsAsync(42, 3, 2));
        Assert.Equal("now.cs", thread.FilePath);
        Assert.Equal(11, thread.LineStart);
        Assert.Equal(44, thread.Tracking!.ChangeTrackingId);
        Assert.Equal("was.cs", thread.Tracking.OriginalRight?.File);
        Assert.Equal(7, thread.Tracking.OriginalRight?.Start);
    }

    [Fact]
    public async Task CommentTypesContentEditsAndIdentityBoundMentions()
    {
        var client = new AzDoProvider("org", "project", "repo", "Bearer fixture", handler: new FakeHttp(_ => """
            {"value":[
              {"id":2,"comments":[{"id":1,"commentType":2,"content":"code"}]},
              {"id":3,"comments":[{"id":1,"commentType":3,"content":"system"}]},
              {"id":4,"identities":{"4":{"id":"me"}},"comments":[
                {"id":1,"commentType":"system"},
                {"id":2,"commentType":"text","content":"@&lt;4&gt; and <a data-vss-mention='version:2.0,other'>name</a>",
                 "lastContentUpdatedDate":"original","lastUpdatedDate":"like"},
                {"id":3,"content":"@Same Name","publishedDate":"published"}]}]}
            """));
        var threads = await client.GetThreadsAsync(1);
        Assert.Equal([2, 4], threads.Select(t => t.Id));
        Assert.Equal(2, threads[1].Comments.Count);
        Assert.Equal("original", threads[1].Comments[0].UpdatedAt);
        Assert.Equal(["me", "other"], threads[1].Comments[0].MentionedIds!);
        Assert.Null(threads[1].Comments[1].MentionedIds);
        Assert.Equal("published", threads[1].Comments[1].UpdatedAt);
    }
}
