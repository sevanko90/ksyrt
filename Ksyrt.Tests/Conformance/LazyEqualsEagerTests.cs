using System.Globalization;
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
    private const int NodeLimit = 5_000;

    [Theory]
    [MemberData(nameof(KstCase.IdData), MemberType = typeof(KstCase))]
    public void ReadingInAnyOrder_GivesTheSameAnswers(string id)
    {
        var kst = KstCase.Read(id);
        var spec = KsySpec.Load(ConformanceSpecs.Formats.Read(id + ".ksy"));
        var bytes = KstCase.ReadInput(kst.Data);

        using var inOrder = spec.Open(new MemoryInput(bytes));
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        var visited = 0;
        Collect(inOrder.Root, expected, ref visited);

        using var shuffled = spec.Open(new MemoryInput(bytes));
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
