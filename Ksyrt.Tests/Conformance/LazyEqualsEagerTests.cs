using System.Globalization;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Conformance;

/// <summary>
/// Lazy equals eager: every result is a pure function of the bytes and the spec, so opening the
/// nodes of a tree in any order gives what opening them in reading order does. For each case of the
/// suite, a tree read front to back and a tree whose nodes are asked for in a shuffled order, each
/// by its path from the root, agree on every node's status, error, range and value.
/// </summary>
public class LazyEqualsEagerTests
{
    private static readonly ReadOptions Options = new() { Processors = SuiteProcessors.Registry };

    private const int NodeLimit = 5_000;

    [Theory]
    [MemberData(nameof(KstCase.IdData), MemberType = typeof(KstCase))]
    public void ReadingInAnyOrder_GivesTheSameAnswers(string id)
    {
        var kst = KstCase.Read(id);
        var spec = ConformanceSpecs.Formats.Load(id + ".ksy");
        var bytes = KstCase.ReadInput(kst.Data);

        using var inOrder = spec.Open(new MemoryInput(bytes), Options);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        var visited = 0;
        Collect(inOrder.Root, expected, ref visited);

        using var shuffled = spec.Open(new MemoryInput(bytes), Options);
        var paths = expected.Keys.ToList();
        new Random(id.GetHashCode(StringComparison.Ordinal)).Shuffle(CollectionsMarshalAsSpan(paths));
        foreach (var path in paths)
        {
            var node = Find(shuffled.Root, path);
            Assert.True(node.IsValid, $"{path} cannot be found again.");
            var actual = Describe(node);
            Assert.True(actual == expected[path], $"{path}: read out of order it is {actual}, in order {expected[path]}.");
        }
    }

    [Theory]
    [MemberData(nameof(KstCase.IdData), MemberType = typeof(KstCase))]
    public void ReadingUnderRandomBudgets_RefilledUntilDone_GivesTheSameAnswers(string id)
    {
        var kst = KstCase.Read(id);
        var spec = ConformanceSpecs.Formats.Load(id + ".ksy");
        var bytes = KstCase.ReadInput(kst.Data);

        using var inOrder = spec.Open(new MemoryInput(bytes), Options);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        var visited = 0;
        Collect(inOrder.Root, expected, ref visited);

        var random = new Random(id.GetHashCode(StringComparison.Ordinal) ^ 0x5eed);
        using var budgeted = spec.Open(new MemoryInput(bytes), Options);
        var budget = new KsBudget(bytesRead: 1 << 20, steps: random.Next(32, 129));
        var paths = expected.Keys.ToList();
        random.Shuffle(CollectionsMarshalAsSpan(paths));
        foreach (var path in paths)
        {
            var actual = DescribeUnderBudget(budgeted.Root.Budgeted(budget), path, budget);
            Assert.True(actual == expected[path], $"{path}: under a budget it is {actual}, unbudgeted {expected[path]}.");
        }
    }

    /// <summary>Finds <paramref name="path"/> and describes it, refilling the budget while anything is pending; a node a budget is too small for is finished unbudgeted, as a host would settle it.</summary>
    private static string DescribeUnderBudget(KsNode root, string path, KsBudget budget)
    {
        var node = root;
        foreach (var step in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            Refilled(budget, () => node.Kind is KsNodeKind.Object or KsNodeKind.Array ? node.ReadValue().Status == ExpressionStatus.Pending : false);
            node = long.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && node.Kind == KsNodeKind.Array ? node[index] : node[step];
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

    private static Span<string> CollectionsMarshalAsSpan(List<string> list) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);

    private static void Collect(KsNode node, Dictionary<string, string> into, ref int visited, int depth = 0)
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

    private static string Describe(KsNode node)
    {
        var range = node.Range;
        var value = node.Kind is KsNodeKind.Object or KsNodeKind.Array ? node.Kind.ToString() : node.ReadValue().ToString();
        return string.Create(CultureInfo.InvariantCulture, $"{node.Status}|{node.Error?.Code}|{range.Offset}+{range.Length}@{range.BitOffset}:{range.BitLength}|{value}");
    }

    private static KsNode Find(KsNode root, string path)
    {
        var node = root;
        var steps = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var step in steps)
        {
            node = long.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && node.Kind == KsNodeKind.Array ? node[index] : node[step];
        }

        return node;
    }
}
