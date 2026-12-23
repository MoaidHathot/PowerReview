using System.Text.Json;
using static PowerReview.Core.Providers.AzureDevOps.AzDoApiModels;

namespace PowerReview.Core.Providers.AzureDevOps;

public sealed partial class AzDoProvider
{
    private static string? Property(ThreadResponse t, string name) =>
        t.Properties.ValueKind == JsonValueKind.Object && t.Properties.TryGetProperty(name, out var p) &&
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty("$value", out var v) ? v.ToString() : null;

    private static string? IdentityKind(IdentityRef? identity) => identity?.Descriptor?.Split('.')[0].ToLowerInvariant() switch
    {
        "s2s" or "aadsp" or "svc" or "msi" => "automation",
        "aad" or "msa" or "ad" when identity?.IsContainer != true => "person",
        "vssgp" or "aadgp" => "group",
        _ => null
    };

    private static string? CommentKind(ThreadResponse thread, CommentResponse comment)
    {
        var kind = IdentityKind(comment.Author);
        if (kind == "automation" && comment.ParentCommentId == 0 &&
            Property(thread,"GitOpsUserAgent") != null && Property(thread,"LLMModel") != null) return "external_ai";
        return kind;
    }

    // Required is a vote constraint, not evidence of how the reviewer got here.
    // Some events only name one of several additions. Never infer the others.
    private static string ReviewerOrigin(List<ThreadResponse> rows, string reviewer)
    {
        static bool Same(string? id, string other) => string.Equals(id,other,StringComparison.OrdinalIgnoreCase) ||
            Guid.TryParse(id, out var a) && Guid.TryParse(other,out var b) && a == b;
        foreach (var row in rows.Where(t => Property(t,"CodeReviewThreadType") == "ReviewersUpdate")
                     .OrderByDescending(t=>t.PublishedDate).ThenByDescending(t=>t.Id))
        {
            string? Value(string key) => Property(row,"CodeReviewReviewersUpdated" + key);
            IdentityRef? Identity(string key) => Value(key+"Identity") is { } reference ? row.Identities?.GetValueOrDefault(reference) : null;
            bool Mine(string key) => Same(Identity(key)?.Id ?? Value(key+"TfId"), reviewer);
            if (Mine("Removed") || Mine("Declined")) return "unknown";
            if (!Mine("Added")) continue;
            if (Value("NumAdded") is not (null or "1")) return "unknown";
            return IdentityKind(Identity("By")) switch
            {
                "person" => "manual",
                "automation" => "automatic",
                _ => "unknown"
            };
        }
        return "unknown";
    }
}
