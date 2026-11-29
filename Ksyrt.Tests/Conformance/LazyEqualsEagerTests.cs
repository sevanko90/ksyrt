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
/// by its path from the root, agree on every node's status, error, range and value. The same for each
/// sample of the gallery.
/// </summary>
public class LazyEqualsEagerTests
{
    private static readonly ReadOptions Options = new() { Processors = SuiteProcessors.Registry };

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
        NodeWalk.Collect(inOrder.Root, expected, ref visited);

        using var shuffled = spec.Open(new MemoryInput(bytes), Options);
        var paths = expected.Keys.ToList();
        new Random(NodeWalk.Seed(id)).Shuffle(NodeWalk.AsSpan(paths));
        foreach (var path in paths)
        {
            var node = NodeWalk.Find(shuffled.Root, path);
            Assert.True(node.IsValid, $"{path} cannot be found again.");
            var actual = NodeWalk.Describe(node);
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
        NodeWalk.Collect(inOrder.Root, expected, ref visited);

        var random = new Random(NodeWalk.Seed(id) ^ 0x5eed);
        using var budgeted = spec.Open(new MemoryInput(bytes), Options);
        var budget = new KsBudget(bytesRead: 1 << 20, steps: random.Next(32, 129));
        var paths = expected.Keys.ToList();
        random.Shuffle(NodeWalk.AsSpan(paths));
        foreach (var path in paths)
        {
            var actual = NodeWalk.DescribeUnderBudget(budgeted.Root.Budgeted(budget), path, budget);
            Assert.True(actual == expected[path], $"{path}: under a budget it is {actual}, unbudgeted {expected[path]}.");
        }
    }

    [Theory]
    [MemberData(nameof(GalleryFormats.SampleData), MemberType = typeof(GalleryFormats))]
    public void TheGallery_ReadingInAnyOrder_GivesTheSameAnswers(string format, string name)
    {
        var sample = GalleryFormats.Sample(format, name);
        var spec = GalleryFormats.Load(format);
        var bytes = sample.ReadBytes();

        using var inOrder = spec.Open(new MemoryInput(bytes));
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        var visited = 0;
        NodeWalk.Collect(inOrder.Root, expected, ref visited);

        using var shuffled = spec.Open(new MemoryInput(bytes));
        var paths = expected.Keys.ToList();
        new Random(NodeWalk.Seed(sample.ToString())).Shuffle(NodeWalk.AsSpan(paths));
        foreach (var path in paths)
        {
            var node = NodeWalk.Find(shuffled.Root, path);
            Assert.True(node.IsValid, $"{path} cannot be found again.");
            var actual = NodeWalk.Describe(node);
            Assert.True(actual == expected[path], $"{path}: read out of order it is {actual}, in order {expected[path]}.");
        }
    }

    [Theory]
    [MemberData(nameof(GalleryFormats.SampleData), MemberType = typeof(GalleryFormats))]
    public void TheGallery_ReadingUnderRandomBudgets_RefilledUntilDone_GivesTheSameAnswers(string format, string name)
    {
        var sample = GalleryFormats.Sample(format, name);
        var spec = GalleryFormats.Load(format);
        var bytes = sample.ReadBytes();

        using var inOrder = spec.Open(new MemoryInput(bytes));
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        var visited = 0;
        NodeWalk.Collect(inOrder.Root, expected, ref visited);

        var random = new Random(NodeWalk.Seed(sample.ToString()) ^ 0x5eed);
        using var budgeted = spec.Open(new MemoryInput(bytes));
        var budget = new KsBudget(bytesRead: 1 << 20, steps: random.Next(32, 129));
        var paths = expected.Keys.ToList();
        random.Shuffle(NodeWalk.AsSpan(paths));
        foreach (var path in paths)
        {
            var actual = NodeWalk.DescribeUnderBudget(budgeted.Root.Budgeted(budget), path, budget);
            Assert.True(actual == expected[path], $"{path}: under a budget it is {actual}, unbudgeted {expected[path]}.");
        }
    }
}
