using System.Globalization;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Support;

/// <summary>
/// Walking a tree by path, and describing a node as one line - its status, error, range and value - so two
/// readings of the same bytes can be compared node by node, in order, out of order or under a budget.
/// </summary>
public static class NodeWalk
{
    private const int NodeLimit = 5_000;

    /// <summary>A number made of <paramref name="name"/> that is the same in every run, which <c>string.GetHashCode</c> is not: a random order that failed can be made again.</summary>
    /// <param name="name">What the random order is for.</param>
    public static int Seed(string name)
    {
        var seed = 17;
        foreach (var character in name)
        {
            seed = unchecked((seed * 31) + character);
        }

        return seed;
    }

    /// <summary>Finds <paramref name="path"/> and describes it, refilling the budget while anything is pending; a node a budget is too small for is finished unbudgeted, as a host would settle it.</summary>
    public static string DescribeUnderBudget(KsNode root, string path, KsBudget budget)
    {
        var node = root;
        foreach (var step in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            Refilled(budget, () => node.Kind is KsNodeKind.Object or KsNodeKind.Array ? node.ReadValue().Status == ExpressionStatus.Pending : false);
            node = long.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? node[index] : node[step];
        }

        string result = string.Empty;
        bool StillPending()
        {
            result = Describe(node);
            return result.StartsWith("Pending|", StringComparison.Ordinal) || node.ReadValue().Status == ExpressionStatus.Pending;
        }

        // A node a budget is never enough for (a decode) is settled, as a host would, and then asked again under the budget.
        if (!Refilled(budget, StillPending))
        {
            node.Tree!.Settle(node, CancellationToken.None);
            if (!Refilled(budget, StillPending))
            {
                return Describe(Find(node.Tree!.Root, path));
            }
        }

        return result;
    }

    private static bool Refilled(KsBudget budget, Func<bool> stillPending)
    {
        for (var tries = 0; tries < 500; tries++)
        {
            if (!stillPending())
            {
                return true;
            }

            budget.Refill();
        }

        return false;
    }

    public static Span<string> AsSpan(List<string> list) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);

    public static void Collect(KsNode node, Dictionary<string, string> into, ref int visited, int depth = 0)
    {
        // A type that holds itself through an instance is endless, and a value instance can hand
        // out an object that is also somewhere else: count visits, not distinct paths.
        if (visited++ >= NodeLimit || depth > 40)
        {
            return;
        }

        into[node.Path] = Describe(node);
        if (node.Kind is KsNodeKind.Object or KsNodeKind.Array)
        {
            foreach (var child in node.Children)
            {
                Collect(child, into, ref visited, depth + 1);
            }
        }
    }

    public static string Describe(KsNode node)
    {
        var range = node.Range;
        var value = node.Kind is KsNodeKind.Object or KsNodeKind.Array ? node.Kind.ToString() : node.ReadValue().ToString();
        return string.Create(CultureInfo.InvariantCulture, $"{node.Status}|{node.Error?.Code}|{range.Offset}+{range.Length}@{range.BitOffset}:{range.BitLength}|{value}");
    }

    public static KsNode Find(KsNode root, string path)
    {
        var node = root;
        var steps = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var step in steps)
        {
            node = long.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? node[index] : node[step];
        }

        return node;
    }
}
