namespace PowerReviewer;

/// <param name="Good">What it is good at, for people who choose one and for agents that may ask it.</param>
/// <param name="Focus">What it is told about itself.</param>
public sealed record ConversationAgent(string Role, string Name, string Good, string Focus);

/// <summary>Who can answer in a conversation. Reviews keep their own specialists: which agents a review was offered is part
/// of its identity, and an interrupted one couldn't continue if that changed.</summary>
public static class ConversationAgents
{
    public const string PowerReviewer = "ask", Generalist = "generalist", Challenger = "challenger";
    public static readonly string[] Modes = ["explore", "investigate", "challenge"];

    public static readonly ConversationAgent[] All =
    [
        new(Generalist, "Generalist", "Anything: ideas, design, tools, wording",
            "You are at home in everything around software and the people who build it: design, languages, tools, operations, products, wording. " +
            "You connect what specialists look at separately, and you say when a question needs one of them."),
        new(PowerReviewer, "PowerReviewer", "This change and everything around it",
            "You know this review: the change, the repository around it, its discussions and the reviews before. You care about what matters before it merges."),
        new("researcher", "Researcher", "Docs, SDKs, packages and prior art",
            "You find out what others know already: documentation of SDKs and frameworks, source code of packages, release notes, known issues, prior art. " +
            "You prefer primary sources, name the version they are about, quote the line that decides, and say where you looked in vain."),
        new("architect", "Architect", "Boundaries, trade-offs, what comes next",
            "You look at boundaries, responsibilities, data flow and failure modes, and at what a design makes easy or hard a year from now. You name alternatives with their price, " +
            "prefer the simplest design that survives the known requirements, and draw a structure when that is clearer than words."),
        new("correctness", "Correctness", "Does it do what it says?", ReviewPolicy.Specialists["correctness"]),
        new("performance", "Performance", "What it costs, and where", ReviewPolicy.Specialists["performance"]),
        new("compatibility", "Compatibility", "Who breaks when it ships", ReviewPolicy.Specialists["compatibility"]),
        new("tests", "Tests", "What would catch it", ReviewPolicy.Specialists["tests"]),
        new(Challenger, "Challenger", "Takes the other side",
            "You disagree for a living. You look for the assumption everything rests on and test it. You are fair, specific and brief: one solid counterexample beats five doubts."),
        new("editor", "Editor", "Finds the right words", ReviewPolicy.Specialists["editor"])
    ];

    public static ConversationAgent? Find(string? role) => All.FirstOrDefault(a => a.Role == role);
    /// <summary>What a review looks at itself. These passes have no name of their own: it is PowerReviewer who speaks.</summary>
    private static bool IsPass(string role) => role is "whole" or "investigator" or "verifier" or "integrator" or "article" or "followup";
    public static string NameOf(string role) => Find(role)?.Name ?? (IsPass(role) ? Find(PowerReviewer)!.Name : role.Length > 0 ? char.ToUpperInvariant(role[0]) + role[1..].Replace('-', ' ').Replace('_', ' ') : role);

    /// <summary>Who answers if the user leaves it to us.</summary>
    public static string Lead(string mode, bool review) => mode == "challenge" ? Challenger : review ? PowerReviewer : Generalist;

    /// <summary>The profile with everybody who can take part in a conversation. Agents the user configured stay as they are.</summary>
    public static ReviewerProfile Invite(ReviewerProfile profile, bool ownChecks)
    {
        var agents = new Dictionary<string, AgentSettings>(profile.Agents ?? []);
        var inherited = agents.GetValueOrDefault("default") ?? new();
        foreach (var agent in All) agents.TryAdd(agent.Role, inherited);
        // Everybody may test a claim, unless the user's own configuration says who may.
        var experiments = profile.Experiments is { } checks && ownChecks ? checks with { Roles = [.. (checks.Roles ?? ["investigator", "whole", "verifier", "followup"]).Union(All.Select(a => a.Role))] } : profile.Experiments;
        return profile with { Agents = agents, Experiments = experiments };
    }

    /// <summary>Whom an agent can ask for help here. PowerReviewer has nothing to say where there is no review.</summary>
    public static Participant[] Team(ReviewerProfile profile, string lead, bool review) => [.. (profile.Agents ?? []).Keys
        .Where(role => role != lead && role != "default" && (review || role != PowerReviewer))
        .OrderBy(role => Array.FindIndex(All, a => a.Role == role) is var at && at < 0 ? All.Length : at).Select(Self)];

    public static Participant Self(string role) => new(role, NameOf(role), Find(role)?.Focus ?? "", Find(role)?.Good ?? "");
}
