namespace PowerReview.Harness;

/// <summary>Operational deadlines for the host, in seconds. These do not grant
/// tools or change the reviewer's model, role, input or call allowances.</summary>
public sealed record ServiceTimeouts(int ModelDiscoverySeconds = 25, int ConnectionCheckSeconds = 12,
    int McpSetupSeconds = 30, int McpCatalogSeconds = 40, int SignInSeconds = 180,
    int HttpSeconds = 100, int ExperimentSeconds = 120, int CleanupSeconds = 5)
{
    public static ServiceTimeouts Default { get; } = new();

    public void Validate()
    {
        if (ModelDiscoverySeconds is < 1 or > 86400 || ConnectionCheckSeconds is < 1 or > 86400 ||
            McpSetupSeconds is < 1 or > 86400 || McpCatalogSeconds is < 1 or > 86400 ||
            SignInSeconds is < 1 or > 86400 || HttpSeconds is < 1 or > 86400 || CleanupSeconds is < 1 or > 86400)
            throw new ArgumentException("Service timeouts must be between 1 and 86400 seconds.");
        if (ExperimentSeconds is < 1 or > 3600)
            throw new ArgumentException("Experiment timeout must be between 1 and 3600 seconds.");
    }
}
