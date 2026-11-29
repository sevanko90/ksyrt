using System.Globalization;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Tests.Support;
using Ksyrt.Streams;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>
/// A budget stops work and comes back pending with the progress kept. The correctness risk is a
/// pending result that gets remembered as an answer: so every kind of memo is read pending, the
/// budget refilled, and read again until the value is the one an unbudgeted tree gives.
/// </summary>
public class BudgetTests
{
    private const string Spec = """
        meta: {id: t, endian: le}
        seq:
          - {id: a0, type: u1}
          - {id: a1, type: u1}
          - {id: a2, type: u1}
          - {id: a3, type: u1}
          - {id: a4, type: u1}
          - {id: a5, type: u1}
          - {id: a6, type: u1}
          - {id: a7, type: u1}
          - {id: a8, type: u1}
          - {id: a9, type: u1}
          - {id: after, type: u1}
          - {id: guarded, type: u1, if: 'a9 == 10'}
          - {id: sized, size: a2}
          - id: switched
            type:
              switch-on: a9
              cases:
                10: u2
                _: u1
          - {id: validated, type: u1, valid: {expr: '_ > a8'}}
          - {id: swd, type: sw}
          - {id: items, type: rec, repeat: eos}
        instances:
          total: {value: a9 + a8 + after}
          far: {pos: a9, type: u1}
          count: {value: items.size}
          last: {value: 'items[items.size - 1].len'}
        types:
          sw:
            meta:
              endian:
                switch-on: _root.a9
                cases:
                  10: le
                  _: be
            seq:
              - {id: n, type: u2}
          rec:
            seq:
              - {id: len, type: u1}
              - {id: body, size: len}
        """;

    private static byte[] Bytes()
    {
        var bytes = new List<byte> { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 7, 9, 0xA, 0xB, 0xC, 0x14, 0x01, 200, 1, 2 };
        for (var i = 0; i < 50; i++)
        {
            bytes.Add((byte)(i % 5));
            bytes.AddRange(new byte[i % 5]);
        }

        return bytes.ToArray();
    }

    public static IEnumerable<object[]> Probes()
    {
        foreach (var name in new[] { "after", "guarded", "sized", "switched", "validated", "swd.n", "total", "far", "count", "last", "items.20.len", "items.20.body", "items" })
        {
            yield return [name];
        }
    }

    private static KsNode Find(KsNode root, string path)
    {
        var node = root;
        foreach (var step in path.Split('.'))
        {
            // A child of a node still pending would be a node that is failed for good, so the parent is settled first.
            for (var tries = 0; node.Budget is { } spent && (node.ReadValue().Status == ExpressionStatus.Pending); tries++)
            {
                Assert.True(tries < 10_000, "the parent never resolved");
                spent.Refill();
            }

            node = long.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? node[index] : node[step];
        }

        return node;
    }

    private static string Describe(KsNode node)
    {
        var range = node.Range;
        var value = node.Kind is KsNodeKind.Object or KsNodeKind.Array ? node.Kind.ToString() : node.ReadValue().ToString();
        return string.Create(CultureInfo.InvariantCulture, $"{node.Status}|{node.Error?.Code}|{range.Offset}+{range.Length}|{value}");
    }

    [Theory]
    [MemberData(nameof(Probes))]
    public void AQueryReadPendingThenRefilled_GivesTheUnbudgetedAnswer(string path)
    {
        var spec = OpenedSpec.Load(Spec);
        using var plain = spec.Open(new MemoryInput(Bytes()));
        var expected = Describe(Find(plain.Root, path));

        using var tree = spec.Open(new MemoryInput(Bytes()));
        var budget = new KsBudget(bytesRead: 1 << 20, steps: 4);
        var node = Find(tree.Root.Budgeted(budget), path);
        var pendings = 0;
        var tries = 0;
        while (true)
        {
            Assert.True(++tries < 10_000, "the query never finished");
            if (node.ReadValue().Status == ExpressionStatus.Pending || node.Status == KsNodeStatus.Pending)
            {
                pendings++;
                Assert.True(budget.IsSpent);
                budget.Refill();
                continue;
            }

            break;
        }

        Assert.Equal(expected, Describe(Find(tree.Root, path)));
        Assert.Equal(expected, Describe(node));
        if (!path.Contains('.', StringComparison.Ordinal) && path is not "after" and not "guarded")
        {
            Assert.True(pendings > 0, $"{path} never came back pending under four steps");
        }
    }

    [Fact]
    public void ANodeFoundThroughAPendingParent_ResolvesWhenTheParentDoes()
    {
        using var tree = OpenedSpec.Over(Spec, Bytes());
        var budget = new KsBudget(1 << 20, steps: 4);
        var length = tree.Root.Budgeted(budget)["items"][20]["len"];

        Assert.Equal(KsNodeStatus.Pending, length.Status);
        Assert.Equal("/items/20/len", length.Path);
        var tries = 0;
        while (length.Status == KsNodeStatus.Pending && ++tries < 1_000)
        {
            budget.Refill();
        }

        Assert.Equal(KsNodeStatus.Ready, length.Status);
        Assert.Equal(20 % 5, length.AsInteger());
        Assert.Equal(tree.Root["items"][20]["len"], length);
    }

    [Fact]
    public void AnUnbudgetedNode_IsNeverPending()
    {
        using var tree = OpenedSpec.Over(Spec, Bytes());

        Assert.Equal(KsNodeStatus.Ready, tree.Root["total"].Status);
        Assert.True(tree.Root["items"].TryGetCount(out var count));
        Assert.Equal(50, count);
    }

    [Fact]
    public void ProgressUnderASmallBudget_IsKept_SoTheNextQueryCarriesOn()
    {
        using var tree = OpenedSpec.Over(Spec, Bytes());
        var budget = new KsBudget(1 << 20, steps: 40);
        var items = tree.Root.Budgeted(budget)["items"];

        Assert.False(items.TryGetCount(out _));
        var first = items.ElementsFound.Found;
        Assert.InRange(first, 1, 40);
        budget.Refill();
        Assert.False(items.TryGetCount(out _));
        Assert.True(items.ElementsFound.Found > first);
        for (var i = 0; i < 5; i++)
        {
            budget.Refill();
            items.TryGetCount(out _);
        }

        Assert.True(items.TryGetCount(out var count));
        Assert.Equal(50, count);
    }

    [Fact]
    public void ASpentBudget_StillAnswersWhatIsAlreadyWorkedOut()
    {
        using var tree = OpenedSpec.Over(Spec, Bytes());
        Assert.Equal(7, tree.Root["after"].AsInteger());
        var budget = new KsBudget(0, 0);

        var node = tree.Root.Budgeted(budget);

        Assert.Equal(10, node["after"].Range.Offset);
        Assert.Equal(KsNodeStatus.Pending, node["total"].Status);
    }

    [Fact]
    public void TheBytesAreMetered_AndASmallReadFitsWhereALargeOneDoesNot()
    {
        using var tree = OpenedSpec.Over("meta: {id: t, endian: le}\nseq:\n  - {id: a, type: u4}\n  - {id: blob, size: 100}\n", new byte[200]);
        var budget = new KsBudget(bytesRead: 3, steps: 100);
        var root = tree.Root.Budgeted(budget);

        Assert.Equal(KsNodeStatus.Pending, root["a"].Status);
        Assert.True(budget.IsSpent);
        budget.Refill();
        Assert.Equal(KsNodeStatus.Pending, root["a"].Status);
    }

    [Fact]
    public void TheSameNode_FromTwoBudgets_IsTheSameNode()
    {
        using var tree = OpenedSpec.Over(Spec, Bytes());

        Assert.Equal(tree.Root["after"], tree.Root.Budgeted(new KsBudget(1, 1))["after"]);
    }
}

/// <summary>Nodes that are equal hash equally, however they were found.</summary>
public class NodeIdentityTests
{
    private const string Spec = "meta: {id: t, endian: le}\nseq:\n  - {id: items, type: rec, repeat: eos}\ntypes:\n  rec:\n    seq:\n      - {id: len, type: u1}\n      - {id: body, size: len}\n";

    private static byte[] Bytes()
    {
        var bytes = new List<byte>();
        for (var i = 0; i < 40; i++)
        {
            bytes.Add((byte)(i % 3));
            bytes.AddRange(new byte[i % 3]);
        }

        return bytes.ToArray();
    }

    [Fact]
    public void AnUnresolvedNodeAndItsResolvedForm_AreEqual_HashEqually_AndKeyOneEntry()
    {
        using var tree = OpenedSpec.Over(Spec, Bytes());
        var budget = new KsBudget(1 << 20, steps: 2);
        var waiting = tree.Root.Budgeted(budget)["items"][30]["len"];
        Assert.Equal(KsNodeStatus.Pending, waiting.Status);
        var resolved = tree.Root["items"][30]["len"];
        var element = tree.Root.Budgeted(new KsBudget(1 << 20, 2))["items"][30];

        Assert.Equal(waiting, resolved);
        Assert.Equal(resolved, waiting);
        Assert.Equal(waiting.GetHashCode(), resolved.GetHashCode());
        Assert.Equal(tree.Root["items"][30].GetHashCode(), element.GetHashCode());
        var keyed = new Dictionary<KsNode, string> { [waiting] = "a" };
        Assert.Equal("a", keyed[resolved]);
        keyed[resolved] = "b";
        Assert.Single(keyed);
    }

    [Fact]
    public void DifferentPaths_AreNotEqual()
    {
        using var tree = OpenedSpec.Over(Spec, Bytes());
        var waiting = tree.Root.Budgeted(new KsBudget(1 << 20, 2))["items"][30]["len"];

        Assert.NotEqual(waiting, tree.Root["items"][31]["len"]);
        Assert.NotEqual(waiting, tree.Root["items"][30]["body"]);
        Assert.False(waiting.Equals(tree.Root));
    }

    /// <summary>Six hundred records of a length byte and that many bytes: element 500 is found only by walking.</summary>
    private const string Walked = "meta: {id: walked}\nseq:\n  - {id: items, type: rec, repeat: expr, repeat-expr: 600}\ntypes:\n  rec:\n    seq:\n      - {id: len, type: u1}\n      - {id: body, size: len}\n";

    private static byte[] WalkedBytes()
    {
        var bytes = new byte[1200];
        for (var i = 0; i < 600; i++)
        {
            bytes[i * 2] = 1;
            bytes[(i * 2) + 1] = (byte)i;
        }

        return bytes;
    }

    [Fact]
    public void SettlingANodeFoundThroughAPendingParent_FinishesIt_WithoutTheBudgetItWasFoundUnder()
    {
        using var tree = OpenedSpec.Over(Walked, WalkedBytes());
        var budget = new KsBudget(1 << 20, 10);
        var waiting = tree.Root.Budgeted(budget)["items"][500]["body"];
        Assert.Equal(KsNodeStatus.Pending, waiting.Status);
        Assert.True(budget.IsSpent);

        Assert.Equal(SettleStatus.Done, tree.Settle(waiting, System.Threading.CancellationToken.None));
        Assert.Equal(new ByteRange(1001, 1), tree.Root["items"][500]["body"].AsBytes());
    }

    [Fact]
    public void ANodeFoundThroughAPendingParent_RebudgetedWithMore_ResolvesUnderTheNewBudget()
    {
        using var tree = OpenedSpec.Over(Walked, WalkedBytes());
        var small = new KsBudget(1 << 20, 10);
        var waiting = tree.Root.Budgeted(small)["items"][500]["body"];
        Assert.Equal(KsNodeStatus.Pending, waiting.Status);

        var rebudgeted = waiting.Budgeted(new KsBudget(1 << 20, 100_000));

        Assert.Equal(KsNodeStatus.Ready, rebudgeted.Status);
        Assert.Equal(waiting, rebudgeted);
    }
}
