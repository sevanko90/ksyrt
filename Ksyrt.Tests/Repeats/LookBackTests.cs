using Ksyrt.Budgets;
using Ksyrt.Repeats;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Repeats;

/// <summary>
/// Elements that read earlier elements of their own array: a delta-encoded array of a million
/// elements is readable from any element (bounded by a checkpoint), and a look-back the checkpoints
/// cannot carry is reported and comes back pending under a small budget.
/// </summary>
public class LookBackTests
{
    private const string Delta = """
        meta: {id: d, endian: le}
        seq:
          - {id: n, type: u4}
          - id: samples
            type: sample(_index)
            repeat: expr
            repeat-expr: n
        types:
          sample:
            params:
              - {id: idx, type: u4}
            seq:
              - {id: delta, type: u1}
            instances:
              scaled:
                value: delta * 2
              pair:
                value: 'scaled + (idx > 0 ? _parent.samples[idx - 1].scaled : 0)'
        """;

    private static string Scattered(string index) => Delta.Replace("_parent.samples[idx - 1].scaled", $"_parent.samples[{index}].scaled", StringComparison.Ordinal);

    private static byte[] DeltaBytes(int count)
    {
        var bytes = new byte[4 + count];
        BitConverter.GetBytes(count).CopyTo(bytes, 0);
        for (var i = 0; i < count; i++)
        {
            bytes[4 + i] = (byte)((i % 7) + 1);
        }

        return bytes;
    }

    private static long Delta2(int i) => 2L * ((i % 7) + 1);

    private static long Pair(int i) => Delta2(i) + (i > 0 ? Delta2(i - 1) : 0);

    [Fact]
    public void TheAnalysis_ReportsAConstantAnArbitraryAndNoLookBack()
    {
        Assert.Equal(LookBackKind.Constant, OpenedSpec.Load(Delta).AnalyseRepeats().Single(r => r.Name == "samples").LookBack);
        Assert.Equal(LookBackKind.Arbitrary, OpenedSpec.Load(Scattered("idx / 2")).AnalyseRepeats().Single(r => r.Name == "samples").LookBack);
        Assert.Equal(LookBackKind.None, OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: a, type: u1, repeat: expr, repeat-expr: 3}\n").AnalyseRepeats().Single().LookBack);
    }

    [Fact]
    public void ADeltaEncodedArrayOfAMillion_ReadsItsLastElement_WithinOneBlockAndNoNestingError()
    {
        const int Count = 1_000_000;
        var input = new CountingInput(new SyntheticInput(4 + Count, (0, BitConverter.GetBytes(Count))));
        using var tree = OpenedSpec.Load(Delta).Open(input);
        var samples = tree.Root["samples"];
        Assert.Equal(WalkStatus.Complete, DriveWalk(tree));
        input.Reset();

        var last = samples[Count - 1]["pair"];

        Assert.Equal(KsNodeStatus.Ready, last.Status);
        Assert.Null(last.Error);
        Assert.Equal(4L * 0xAA, last.AsInteger());
        Assert.InRange(input.DistinctBytesRead, 1, 1_100);
    }

    private static WalkStatus DriveWalk(KsTree tree)
    {
        WalkStatus status;
        while ((status = tree.Walk.Advance(1 << 20, CancellationToken.None)) == WalkStatus.Progressed)
        {
        }

        return status;
    }

    [Fact]
    public void ReadingElementsInAnyOrder_GivesTheSumsOfNeighbours()
    {
        const int Count = 5_000;
        using var tree = OpenedSpec.Over(Delta, DeltaBytes(Count));
        var samples = tree.Root["samples"];
        var order = Enumerable.Range(0, Count).Where(i => i % 37 == 0 || i is 1023 or 1024 or 1025 or 4999).ToList();
        new Random(7).Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(order));

        foreach (var i in order)
        {
            Assert.Equal(Pair(i), samples[i]["pair"].AsInteger());
        }
    }

    [Fact]
    public void AnArbitraryLookBack_GivesTheRightValues_ByAForwardPass()
    {
        const int Count = 3_000;
        using var tree = OpenedSpec.Over(Scattered("idx / 2"), DeltaBytes(Count));
        static long Expected(int i) => Delta2(i) + (i > 0 ? Delta2(i / 2) : 0);

        foreach (var i in new[] { 2_999, 5, 1_500, 0, 1 })
        {
            Assert.Equal(Expected(i), tree.Root["samples"][i]["pair"].AsInteger());
        }
    }

    [Fact]
    public void AnArbitraryLookBack_IsPendingUnderASmallBudget_AndDoneOnceRefilledOrSettled()
    {
        const int Count = 3_000;
        using var tree = OpenedSpec.Over(Scattered("idx / 2"), DeltaBytes(Count));
        var budget = new KsBudget(1 << 20, steps: 50);
        var element = tree.Root.Budgeted(budget)["samples"][2_999]["pair"];
        static long Expected(int i) => Delta2(i) + (i > 0 ? Delta2(i / 2) : 0);

        Assert.Equal(KsNodeStatus.Pending, element.Status);

        Assert.Equal(SettleStatus.Done, tree.Settle(tree.Root["samples"][2_999], CancellationToken.None));
        budget.Refill();
        var tries = 0;
        while (element.Status == KsNodeStatus.Pending && ++tries < 5_000)
        {
            budget.Refill();
        }

        Assert.Equal(Expected(2_999), element.AsInteger());
    }

    [Fact]
    public void ALookBackThatReadsASeqMember_NeedsNoState()
    {
        const string Spec = """
            meta: {id: t, endian: le}
            seq:
              - id: items
                type: item
                repeat: expr
                repeat-expr: 5000
            types:
              item:
                seq:
                  - {id: a, type: u1}
                  - {id: b, size: '_parent.items[0].a'}
            """;

        // Not a look-back of the constant kind: the first element is read by every other, which is arbitrary.
        Assert.Equal(LookBackKind.Arbitrary, OpenedSpec.Load(Spec).AnalyseRepeats().Single(r => r.Name == "items").LookBack);
    }
}
