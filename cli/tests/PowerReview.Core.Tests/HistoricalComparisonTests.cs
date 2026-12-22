using PowerReview.Core.Git;
using PowerReview.Core.Services;

namespace PowerReview.Core.Tests;

public sealed class HistoricalComparisonTests
{
    [Fact]
    public async Task MissingCompletedBranchCanStillBeReviewedAtItsPinnedSource()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var remote = root.CreateSubdirectory("remote").FullName;
            var reviewer = root.CreateSubdirectory("reviewer").FullName;
            Task<string> Git(string dir, params string[] args) => GitOperations.RunAsync(args, dir);
            await Git(remote, "init", "-b", "main");
            await Git(remote, "config", "user.name", "Fixture");
            await Git(remote, "config", "user.email", "fixture@example.test");
            await Git(remote, "commit", "--allow-empty", "-m", "base");
            var target = await Git(remote, "rev-parse", "HEAD");
            await Git(remote, "checkout", "-b", "old-pr");
            await Git(remote, "commit", "--allow-empty", "-m", "reviewed");
            var source = await Git(remote, "rev-parse", "HEAD");
            await Git(remote, "checkout", "main");
            await Git(remote, "branch", "-D", "old-pr");
            await Git(reviewer, "init", "-b", "local");
            await Git(reviewer, "remote", "add", "origin", remote);
            await ReviewService.EnsureCommitsAsync(reviewer, "old-pr", "main", null,
                new() { TargetCommit = target, SourceCommit = source }, default);
            Assert.Equal("commit", await Git(reviewer, "cat-file", "-t", source));
            Assert.Equal("local", await Git(reviewer, "symbolic-ref", "--short", "HEAD"));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
            root.Delete(true);
        }
    }
}
