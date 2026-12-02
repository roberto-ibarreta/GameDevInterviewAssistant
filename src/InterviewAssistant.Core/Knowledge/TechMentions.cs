using System.Text.RegularExpressions;

namespace InterviewAssistant.Core.Knowledge;

/// <summary>Engines / networking frameworks mentioned in a question, and whether it is a comparison.</summary>
public sealed record TechMention(IReadOnlyList<string> Engines, IReadOnlyList<string> Frameworks, bool IsComparison)
{
    public string? Engine => Engines.Count == 1 ? Engines[0] : null;
}

/// <summary>
/// Detects engine / networking-framework mentions so retrieval can avoid, e.g., answering a Unity Netcode
/// question with Godot documentation (unless the question is a comparison). Framework names are canonical
/// and match the <c>framework</c> metadata of the built-in knowledge packs.
/// </summary>
public static partial class TechMentions
{
    public static readonly IReadOnlyList<(string Name, string Engine, string[] Aliases)> Frameworks =
    [
        ("Netcode for GameObjects", "Unity", ["netcode for gameobjects", "ngo", "unity netcode", "networkobject", "networkvariable", "networkbehaviour"]),
        ("Netcode for Entities", "Unity", ["netcode for entities", "ghostcomponent", "ghost snapshot"]),
        ("Mirror", "Unity", ["mirror networking", "mirror", "syncvar", "networkbehaviour mirror", "[command]", "clientrpc"]),
        ("FishNet", "Unity", ["fishnet", "fish-net", "fish net"]),
        ("Photon PUN", "Unity", ["photon pun", "pun2", "pun 2", "photonview"]),
        ("Photon Fusion", "Unity", ["photon fusion", "fusion 2", "networkrunner", "fusion"]),
        ("Photon Quantum", "Unity", ["photon quantum", "quantum"]),
        ("Godot MultiplayerAPI", "Godot", ["multiplayerapi", "multiplayer api", "scenemultiplayer", "multiplayerspawner", "multiplayersynchronizer", "enetmultiplayerpeer", "high-level multiplayer"]),
    ];

    [GeneratedRegex(@"(?i)\b(vs\.?|versus|compare[ds]?|comparison|differences?\s+between|differ|which\s+is\s+better|pros\s+and\s+cons)\b|比较|对比|区别|不同|相比")]
    private static partial Regex ComparisonCue();

    public static TechMention Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new([], [], false);
        var lower = " " + text.ToLowerInvariant() + " ";
        var engines = new List<string>();
        if (Regex.IsMatch(lower, @"\bunity\b|unity3d|monobehaviou?r|scriptableobject") && !Regex.IsMatch(lower, @"\bunity\s+of\b")) engines.Add("Unity");
        if (Regex.IsMatch(lower, @"\bgodot\b|gdscript|\bscenetree\b|scene tree|节点树")) engines.Add("Godot");
        var frameworks = new List<string>();
        foreach (var (name, engine, aliases) in Frameworks)
        {
            if (aliases.Any(a => Ambiguous.Contains(a) ? MentionsCapitalized(text, a) : Mentions(lower, a)))
            {
                frameworks.Add(name);
                if (!engines.Contains(engine) && name != "Photon Quantum") engines.Add(engine);
            }
        }
        // "Photon" alone → the Photon family (PUN by default is not assumed).
        if (frameworks.Count == 0 && Mentions(lower, "photon")) frameworks.Add("Photon");
        // A comparison needs two things to compare: "Unity vs Godot", "Mirror or FishNet", "NGO 和 Mirror 的区别".
        var comparison = engines.Count >= 2 || frameworks.Count >= 2 || (ComparisonCue().IsMatch(text) && engines.Count + frameworks.Count >= 2);
        return new(engines, frameworks, comparison);
    }

    /// <summary>True when the document framework belongs to the mentioned family ("Photon" ⊃ "Photon Fusion").</summary>
    public static bool SameFamily(string mentioned, string docFramework) =>
        docFramework.Equals(mentioned, StringComparison.OrdinalIgnoreCase)
        || docFramework.StartsWith(mentioned + " ", StringComparison.OrdinalIgnoreCase)
        || mentioned.StartsWith(docFramework + " ", StringComparison.OrdinalIgnoreCase);

    /// <summary>Framework names that are also ordinary words ("mirror the state"): only matched when capitalized.</summary>
    private static readonly HashSet<string> Ambiguous = ["mirror", "fusion", "quantum"];

    private static bool MentionsCapitalized(string text, string alias)
    {
        var cap = char.ToUpperInvariant(alias[0]) + alias[1..];
        return Mentions(" " + text + " ", cap) || Mentions(" " + text + " ", alias.ToUpperInvariant());
    }

    private static bool Mentions(string lower, string alias)
    {
        if (!alias.Any(char.IsAsciiLetter)) return lower.Contains(alias, StringComparison.Ordinal);
        var idx = 0;
        while ((idx = lower.IndexOf(alias, idx, StringComparison.Ordinal)) >= 0)
        {
            var before = idx == 0 || !char.IsAsciiLetterOrDigit(lower[idx - 1]);
            var end = idx + alias.Length;
            var after = end >= lower.Length || !char.IsAsciiLetterOrDigit(lower[end]);
            if (before && after) return true;
            idx++;
        }
        return false;
    }
}
