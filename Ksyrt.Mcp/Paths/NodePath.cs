using System.Globalization;
using ModelContextProtocol;
using Ksyrt.Tree;

namespace Ksyrt.Mcp.Paths;

/// <summary>
/// A path to a node as a model writes it - <c>header.entries[3].name</c> - or as the tree spells it
/// (<see cref="KsNode.Path"/>, <c>/header/entries/3/name</c>), so a path a listing printed can be
/// passed straight back. The empty path and <c>/</c> are the root.
/// </summary>
internal static class NodePath
{
    private const string Forms = "write header.entries[3].name or /header/entries/3/name";

    /// <summary>Splits <paramref name="path"/> into its steps.</summary>
    /// <param name="path">A path in either form; null or empty for the root.</param>
    /// <exception cref="McpException">The path is neither form, saying where and what is accepted.</exception>
    public static IReadOnlyList<PathStep> Parse(string? path)
    {
        var text = path?.Trim() ?? string.Empty;
        return text.StartsWith('/') ? ParseSlashed(text) : ParseDotted(text);
    }

    /// <summary>
    /// The node <paramref name="path"/> names under <paramref name="root"/>. The nodes are as
    /// <paramref name="root"/> is budgeted, so a path through a deep array may find a node that is pending.
    /// </summary>
    /// <param name="root">The tree's root, with the call's budget.</param>
    /// <param name="path">A path in either form.</param>
    /// <exception cref="McpException">The path is malformed, or names no member or element, saying what there is.</exception>
    public static KsNode Find(KsNode root, string? path)
    {
        var node = root;
        var spelled = string.Empty;
        foreach (var step in Parse(path))
        {
            node = step.IsElement ? Element(node, step.Element, spelled) : Member(node, step.Member!, spelled);
            spelled = node.Path;
        }

        return node;
    }

    private static KsNode Member(KsNode parent, string name, string spelled)
    {
        var where = spelled.Length == 0 ? "the root" : spelled;
        if (parent.Kind == KsNodeKind.Array)
        {
            throw new McpException($"{where} is an array: pick an element with [n] before '{name}'.");
        }

        var members = new List<string>();
        foreach (var child in parent.Children)
        {
            if (child.Name == name)
            {
                return child;
            }

            members.Add(child.Name);
        }

        if (members.Count > 0)
        {
            throw new McpException($"'{name}' is not a member of {where}; its members are {string.Join(", ", members)}.");
        }

        // An object that is pending or failed has no members to name yet, and a scalar never had any.
        var status = parent.Status;
        if (status == KsNodeStatus.Pending)
        {
            return parent[name];
        }

        throw new McpException($"{where} has no members ({Describe(parent, status)}), so there is no '{name}' in it.");
    }

    private static KsNode Element(KsNode parent, long number, string spelled)
    {
        var where = spelled.Length == 0 ? "the root" : spelled;
        if (parent.Kind != KsNodeKind.Array)
        {
            throw new McpException($"{where} is not an array, so it has no element [{number}].");
        }

        if (parent.TryGetCount(out var count) && number >= count)
        {
            throw new McpException($"[{number}] is out of range for {where}, which has {count} elements (0..{count - 1}).");
        }

        return parent[number];
    }

    private static string Describe(KsNode node, KsNodeStatus status) => status switch
    {
        KsNodeStatus.Absent => "it is absent",
        KsNodeStatus.Failed => $"it failed: {node.Error}",
        KsNodeStatus.Incomplete => "its bytes have not arrived",
        _ => $"it is a {node.Kind.ToString().ToLowerInvariant()}",
    };

    private static List<PathStep> ParseSlashed(string text)
    {
        var steps = new List<PathStep>();
        foreach (var part in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (IsNumber(part))
            {
                steps.Add(PathStep.OfElement(long.Parse(part, CultureInfo.InvariantCulture)));
            }
            else if (IsName(part))
            {
                steps.Add(PathStep.OfMember(part));
            }
            else
            {
                throw Bad(text, $"'{part}' is not a name or an element number");
            }
        }

        return steps;
    }

    private static List<PathStep> ParseDotted(string text)
    {
        var steps = new List<PathStep>();
        var at = 0;
        while (at < text.Length)
        {
            var start = at;
            while (at < text.Length && IsNameCharacter(text[at]))
            {
                at++;
            }

            if (at == start)
            {
                throw Bad(text, $"expected a name at character {at + 1}");
            }

            steps.Add(PathStep.OfMember(text[start..at]));
            while (at < text.Length && text[at] == '[')
            {
                var close = text.IndexOf(']', at);
                var digits = close < 0 ? string.Empty : text[(at + 1)..close];
                if (!IsNumber(digits))
                {
                    throw Bad(text, $"expected a number between [ and ] at character {at + 1}");
                }

                steps.Add(PathStep.OfElement(long.Parse(digits, CultureInfo.InvariantCulture)));
                at = close + 1;
            }

            if (at < text.Length)
            {
                if (text[at] != '.' || at + 1 == text.Length)
                {
                    throw Bad(text, $"expected '.' followed by a name at character {at + 1}");
                }

                at++;
            }
        }

        return steps;
    }

    private static bool IsNumber(string text) => text.Length is > 0 and <= 18 && text.All(char.IsAsciiDigit);

    private static bool IsName(string text) => text.Length > 0 && !char.IsAsciiDigit(text[0]) && text.All(IsNameCharacter);

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private static McpException Bad(string path, string problem) => new($"'{path}' is not a path: {problem}; {Forms}.");
}
