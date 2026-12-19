using System.Text.RegularExpressions;
using PowerReview.Core.Models;

namespace PowerReview.Core.Services;

/// <summary>
/// Parses pull request URLs into their component parts.
/// Supports Azure DevOps and GitHub URL formats.
/// </summary>
public static partial class UrlParser
{
    // Azure DevOps patterns:
    // 1. https://dev.azure.com/{org}/{project}/_git/{repo}/pullrequest/{id}
    // 2. https://{org}.visualstudio.com/{project}/_git/{repo}/pullrequest/{id}
    // 3. Lenient: dev.azure.com/{org}/{project}/_git/{repo}/pullrequest/{id} (no protocol)
    // 4. Legacy "collection" segment (e.g. DefaultCollection) between org/host and project:
    //    https://dev.azure.com/{org}/{collection}/{project}/_git/{repo}/pullrequest/{id}
    //    https://{org}.visualstudio.com/{collection}/{project}/_git/{repo}/pullrequest/{id}

    [GeneratedRegex(
        @"(?:https?://)?dev\.azure\.com/([^/]+)/(?:[^/]+/)?([^/]+)/_git/([^/]+)/pullrequest/(\d+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex AzDoDevPattern();

    [GeneratedRegex(
        @"(?:https?://)?([^.]+)\.visualstudio\.com/(?:[^/]+/)?([^/]+)/_git/([^/]+)/pullrequest/(\d+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex AzDoVsPattern();

    // GitHub pattern:
    // https://github.com/{owner}/{repo}/pull/{id}
    [GeneratedRegex(
        @"(?:https?://)?github\.com/([^/]+)/([^/]+)/pull/(\d+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex GitHubPattern();

    /// <summary>
    /// Parse a PR URL into its component parts.
    /// </summary>
    /// <param name="url">The full PR URL.</param>
    /// <returns>Parsed URL components, or null if the URL format is not recognized.</returns>
    public static ParsedUrl? Parse(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        // Strip query string and fragment
        var cleanUrl = url.Split('?', '#')[0];
        if (Regex.IsMatch(cleanUrl, "^local://[a-f0-9]{32}$"))
            return new ParsedUrl { ProviderType = ProviderType.Local, Organization = "local", Project = "git", Repository = cleanUrl[8..] };

        // Try Azure DevOps (dev.azure.com)
        var match = AzDoDevPattern().Match(cleanUrl);
        if (match.Success)
        {
            return new ParsedUrl
            {
                ProviderType = ProviderType.AzDo,
                Organization = Uri.UnescapeDataString(match.Groups[1].Value),
                Project = Uri.UnescapeDataString(match.Groups[2].Value),
                Repository = Uri.UnescapeDataString(match.Groups[3].Value),
                PrId = int.Parse(match.Groups[4].Value),
            };
        }

        // Try Azure DevOps (visualstudio.com)
        match = AzDoVsPattern().Match(cleanUrl);
        if (match.Success)
        {
            return new ParsedUrl
            {
                ProviderType = ProviderType.AzDo,
                Organization = Uri.UnescapeDataString(match.Groups[1].Value),
                Project = Uri.UnescapeDataString(match.Groups[2].Value),
                Repository = Uri.UnescapeDataString(match.Groups[3].Value),
                PrId = int.Parse(match.Groups[4].Value),
            };
        }

        // Try GitHub
        match = GitHubPattern().Match(cleanUrl);
        if (match.Success)
        {
            var owner = Uri.UnescapeDataString(match.Groups[1].Value);
            var repo = Uri.UnescapeDataString(match.Groups[2].Value);
            return new ParsedUrl
            {
                ProviderType = ProviderType.GitHub,
                Organization = owner,
                Project = repo,
                Repository = repo,
                PrId = int.Parse(match.Groups[3].Value),
            };
        }

        // A collection URI, including its virtual directory, is part of Server
        // identity. The connection resolver requires a configured profile before I/O.
        if (Uri.TryCreate(cleanUrl, UriKind.Absolute, out var server) && server.Scheme == "https" &&
            server.UserInfo == "" && !server.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase) &&
            !server.Host.EndsWith(".visualstudio.com", StringComparison.OrdinalIgnoreCase) && server.Host != "github.com")
        {
            var parts = server.AbsolutePath.Trim('/').Split('/');
            int git = Array.FindIndex(parts, x => x.Equals("_git", StringComparison.OrdinalIgnoreCase));
            if (git >= 1 && parts.Length >= git + 4 && parts[git + 2].Equals("pullrequest", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(parts[git + 3], out var id) && id > 0)
            {
                var collection = (server.GetLeftPart(UriPartial.Authority) + "/" + string.Join('/', parts.Take(git - 1))).TrimEnd('/');
                return new ParsedUrl
                {
                    ProviderType = ProviderType.AzDo,
                    Organization = collection,
                    Project = Uri.UnescapeDataString(parts[git - 1]),
                    Repository = Uri.UnescapeDataString(parts[git + 1]),
                    PrId = id
                };
            }
        }
        return null;
    }

    /// <summary>
    /// Detect the provider type from a URL without full parsing.
    /// </summary>
    public static ProviderType? DetectProvider(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        if (url.Contains("dev.azure.com", StringComparison.OrdinalIgnoreCase) ||
            url.Contains(".visualstudio.com", StringComparison.OrdinalIgnoreCase))
            return ProviderType.AzDo;

        if (url.Contains("github.com", StringComparison.OrdinalIgnoreCase))
            return ProviderType.GitHub;

        return Parse(url)?.ProviderType;
    }

    /// <summary>
    /// Build a git clone URL from the parsed PR URL components.
    /// </summary>
    /// <param name="parsed">The parsed PR URL.</param>
    /// <returns>The HTTPS clone URL for the repository.</returns>
    public static string BuildCloneUrl(ParsedUrl parsed)
    {
        return parsed.ProviderType switch
        {
            ProviderType.AzDo when parsed.Organization.StartsWith("https://") => $"{parsed.Organization}/{Uri.EscapeDataString(parsed.Project)}/_git/{Uri.EscapeDataString(parsed.Repository)}",
            ProviderType.AzDo => $"https://dev.azure.com/{parsed.Organization}/{parsed.Project}/_git/{parsed.Repository}",
            ProviderType.GitHub => $"https://github.com/{parsed.Organization}/{parsed.Repository}.git",
            _ => throw new ArgumentException($"Unsupported provider type: {parsed.ProviderType}"),
        };
    }
}
