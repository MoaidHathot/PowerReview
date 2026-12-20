using System.Text.Json.Serialization;

namespace PowerReview.Core.Models;

public sealed record ReviewOrigin(string? ClientId = null, string? ReviewerId = null, string? ExecutionId = null);

public record LocalReview(string Mode, string? Base, string? Head, bool IncludeUntracked = false);
public record ReviewPoint(int? Iteration, string? Commit, string? ObjectId, string At);
public record ReviewEvent(string At, string Kind, string? File = null, string? Commit = null,
    string? Actor = null, string? Id = null);

public record Finding(string Severity, string Category, double? Confidence = null, bool Blocking = false,
    [property: JsonPropertyName("suggested_fix_available")] bool SuggestedFixAvailable = false,
    [property: JsonPropertyName("follow_up")] string? FollowUp = null);

public record CheckItem(string Kind, string Name, string State, bool Required,
    string? Url = null, string? Detail = null, string? File = null, int? Line = null, int? Build = null);
public record CheckReport(string CheckedAt, string? Commit, List<CheckItem> Items, List<string> Warnings);
