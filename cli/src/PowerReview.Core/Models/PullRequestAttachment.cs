namespace PowerReview.Core.Models;

/// <summary>A file attached to a pull request.</summary>
public sealed record PullRequestAttachment(string Name, string Url, string CreatedAt, string Author, string AuthorId);
