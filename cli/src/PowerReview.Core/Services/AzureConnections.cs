using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Services;

public sealed class AzureConnections(PowerReviewConfig config, AuthResolver auth, HttpMessageHandler? handler = null)
{
    public AzureProfile Resolve(string organization)
    {
        var profile = config.Providers.AzDo.Profiles.FirstOrDefault(p =>
            p.Organization.Equals(organization, StringComparison.OrdinalIgnoreCase) ||
            p.Collection.Equals(organization.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        if (profile != null) return profile;
        if (organization.Contains('/') || string.IsNullOrWhiteSpace(organization))
            throw new ReviewServiceException("Set providers.azdo.profiles[].organization to the exact HTTPS collection URL before connecting to Azure DevOps Server.");
        return new AzureProfile { Organization = organization };
    }

    public Task<string> AuthenticateAsync(string organization, CancellationToken ct)
    {
        var profile = Resolve(organization);
        if (profile.Organization.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && profile.Auth == null)
            throw new ReviewServiceException("Specify auth for the Azure DevOps Server profile (method: pat, pat_env_var). ");
        return (profile.Auth == null ? auth : new AuthResolver(new AuthConfig { AzDo = profile.Auth }))
            .GetAuthHeaderAsync(ProviderType.AzDo, ct);
    }

    public AzDoProvider Connect(string org, string project, string repo, string header)
    {
        var profile = Resolve(org);
        return new AzDoProvider(org, project, repo, header, profile.ApiVersion ?? config.Providers.AzDo.ApiVersion, profile.Collection, handler);
    }
}
