using System.Text.RegularExpressions;

namespace PowerReview.Core.Services;

/// <summary>
/// Files a draft shows or links to before they are on the provider. The text has <c>[name](attachment:id/name)</c>,
/// the bytes stay with whoever wrote the draft, and both go out together when the draft is submitted.
/// </summary>
public static partial class DraftFiles
{
    [GeneratedRegex(@"\]\(attachment:([0-9a-f]{16})/([A-Za-z0-9._-]{1,120})\)")]
    private static partial Regex Reference();

    public static bool Any(string? body) => body != null && Reference().IsMatch(body);

    public static IReadOnlyList<(string Id, string Name)> In(string? body) =>
        body == null ? [] : [.. Reference().Matches(body).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).Distinct()];

    /// <summary>The text as others can read it.</summary>
    internal static string Resolve(string body, IReadOnlyDictionary<(string Id, string Name), string> addresses) =>
        Reference().Replace(body, m => $"]({addresses[(m.Groups[1].Value, m.Groups[2].Value)]})");

    /// <summary>
    /// The name a file gets on the pull request. Azure keeps one file per name, so two different screenshots
    /// called <c>image.png</c> need two names, and the same one sent again needs the same.
    /// </summary>
    internal static string RemoteName(string id, string name) =>
        $"{Path.GetFileNameWithoutExtension(name)}-{id[..8]}{Path.GetExtension(name)}";
}
