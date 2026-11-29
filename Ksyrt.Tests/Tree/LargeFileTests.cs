using Ksyrt.Budgets;
using Ksyrt.Input;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>
/// The large-file guarantees, over synthetic inputs of gigabytes that are never in memory: what a
/// walk, a lookup after it and a locate read, and that a host can drive the walk in slices.
/// </summary>
public class LargeFileTests
{
    private const string LengthPrefixed = """
        meta: {id: r, endian: le}
        seq:
          - {id: items, type: record, repeat: eos}
        types:
          record:
            seq:
              - {id: len, type: u1}
              - {id: body, size: len}
        """;

    // The synthetic filler is 0xAA everywhere, so every record is 1 + 170 bytes.
    private const long RecordSize = 171;

    private static void WalkToTheEnd(StructureWalk walk, long slice)
    {
        var slices = 0;
        long reached = 0;
        WalkStatus status;
        while ((status = walk.Advance(slice, CancellationToken.None)) == WalkStatus.Progressed)
        {
            slices++;
            Assert.True(walk.ReachedOffset >= reached, "the walk went backwards");
            reached = walk.ReachedOffset;
        }

        Assert.Equal(WalkStatus.Complete, status);
        Assert.True(slices >= 1, "the walk was one slice");
    }

    [Fact]
    public void ElementTwoPointNineMillionAfterTheStructureWalk_ReadsOnlyItsCheckpointsBlock()
    {
        const long Records = 3_000_000;
        var input = new CountingInput(new SyntheticInput(Records * RecordSize));
        using var tree = OpenedSpec.Load(LengthPrefixed).Open(input);

        WalkToTheEnd(tree.Walk, slice: 256L << 20);
        Assert.Equal(Records * RecordSize, tree.Walk.ReachedOffset);
        input.Reset();

        var len = tree.Root["items"][2_900_000]["len"].AsInteger();

        Assert.Equal(0xAA, len);
        var blockStart = 2_900_000 / 1024 * 1024 * RecordSize;
        Assert.All(input.Reads, read => Assert.InRange(read.Offset, blockStart, blockStart + (1024 * RecordSize)));
        Assert.InRange(input.DistinctBytesRead, 1, 1025);
    }

    [Fact]
    public void ALookupBeforeTheWalkHasReachedIt_IsPendingUnderABudget_AndFoundOnceTheWalkHas()
    {
        var input = new SyntheticInput(2_000_000 * RecordSize);
        using var tree = OpenedSpec.Load(LengthPrefixed).Open(input);
        var budget = new KsBudget(bytesRead: 1 << 20, steps: 5_000);
        var items = tree.Root.Budgeted(budget)["items"];
        var element = items[1_900_000];

        Assert.Equal(KsNodeStatus.Pending, element.Status);

        Assert.Equal(WalkStatus.Progressed, tree.Walk.Advance(1L << 20, CancellationToken.None));
        budget.Refill();
        Assert.Equal(KsNodeStatus.Pending, element.Status);
        while (tree.Walk.Advance(1L << 30, CancellationToken.None) == WalkStatus.Progressed)
        {
        }

        budget.Refill();
        Assert.Equal(KsNodeStatus.Ready, element.Status);
        Assert.Equal(1_900_000 * RecordSize, element.Range.Offset);
    }

    [Fact]
    public void LocatingAByteThreeGigabytesIn_ReadsTheHeadersOnItsPathAndOneBlock()
    {
        const long Megabyte = 1 << 20;
        var islands = new List<(long, byte[])>();
        for (var i = 0; i < 3_100; i++)
        {
            islands.Add((i * Megabyte, BitConverter.GetBytes((uint)(Megabyte - 4))));
        }

        var input = new CountingInput(new SyntheticInput(3_100 * Megabyte, [.. islands]));
        const string Spec = """
            meta: {id: r, endian: le}
            seq:
              - {id: items, type: chunk, repeat: eos}
            types:
              chunk:
                seq:
                  - {id: len, type: u4}
                  - {id: body, size: len}
            """;
        using var tree = OpenedSpec.Load(Spec).Open(input);

        var found = tree.Locate((3_000L * Megabyte) + 500, budget: null);

        Assert.Equal(KsLocationStatus.Found, found.Status);
        Assert.Equal(["", "/items", "/items/3000", "/items/3000/body"], found.Nodes.Select(node => node.Path).ToArray());
        Assert.InRange(input.DistinctBytesRead, 1, 3_100 * 4);
        Assert.All(input.Reads, read => Assert.True(read.Length <= 4));
    }

    [Fact]
    public void LocatingInAnArrayOfFixedSizeObjects_IsArithmetic_AndAllocatesLittle()
    {
        const string Spec = """
            meta: {id: r, endian: le}
            seq:
              - {id: header, type: u4}
              - {id: items, type: rec, repeat: expr, repeat-expr: 1000000}
            types:
              rec:
                seq:
                  - {id: a, type: u2}
                  - {id: b, type: u4}
            """;
        var input = new CountingInput(new SyntheticInput(4 + (1_000_000L * 6)));
        using var tree = OpenedSpec.Load(Spec).Open(input);
        _ = tree.Locate(10, null);
        input.Reset();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = tree.Locate(4 + (500_000L * 6) + 3, null);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(KsLocationStatus.Found, found.Status);
        Assert.Equal(["", "/items", "/items/500000", "/items/500000/b"], found.Nodes.Select(node => node.Path).ToArray());
        Assert.Equal("/items/500000/b", found.Deepest.Path);
        Assert.InRange(allocated, 0, 8_192);
        Assert.True(input.DistinctBytesRead <= 8, "arithmetic reads no headers at all");
    }

    [Fact]
    public void ALocateUnderASmallBudget_IsPending_ThenCarriesOn()
    {
        var input = new SyntheticInput(200_000 * RecordSize);
        using var tree = OpenedSpec.Load(LengthPrefixed).Open(input);
        var budget = new KsBudget(1 << 20, steps: 3_000);
        var offset = (150_000 * RecordSize) + 10;
        var pendings = 0;
        KsLocation found;
        while ((found = tree.Locate(offset, budget)).Status == KsLocationStatus.Pending)
        {
            pendings++;
            Assert.True(pendings < 1_000);
            budget.Refill();
        }

        Assert.True(pendings > 3);
        Assert.Equal(KsLocationStatus.Found, found.Status);
        Assert.Equal("/items/150000/body", found.Deepest.Path);
        Assert.Equal(found.Deepest.Path, tree.Locate(offset, null).Deepest.Path);
    }

    [Fact]
    public void ABeforeTheFormatAndAPastItsEnd_AreOutside()
    {
        using var tree = OpenedSpec.Over("meta: {id: t, endian: le}\nseq:\n  - {id: a, type: u2}\n  - {id: b, type: u1}\n", new byte[10]);

        Assert.Equal(KsLocationStatus.Found, tree.Locate(0, null).Status);
        Assert.Equal("/b", tree.Locate(2, null).Deepest.Path);
        Assert.Equal(KsLocationStatus.Outside, tree.Locate(3, null).Status);
        Assert.Equal(KsLocationStatus.Outside, tree.Locate(-1, null).Status);
    }

    [Fact]
    public void AGrowingInput_StopsTheWalkIncomplete_AndResumesAsItGrows()
    {
        var bytes = new List<byte>();
        for (var i = 0; i < 3_000; i++)
        {
            bytes.Add((byte)(i % 5));
            bytes.AddRange(new byte[i % 5]);
        }

        var all = bytes.ToArray();
        var input = new GrowingInput(all, arrived: all.Length / 3);
        using var tree = OpenedSpec.Load(LengthPrefixed).Open(input);

        Assert.Equal(WalkStatus.Incomplete, tree.Walk.Advance(1L << 20, CancellationToken.None));
        var first = tree.Walk.ReachedOffset;
        Assert.InRange(first, all.Length / 4, all.Length / 3);
        Assert.False(tree.Root["items"].TryGetCount(out _));

        input.Arrive(all.Length / 3);
        Assert.Equal(WalkStatus.Incomplete, tree.Walk.Advance(1L << 20, CancellationToken.None));
        Assert.True(tree.Walk.ReachedOffset > first);

        input.ArriveAllAndSettle();
        Assert.Equal(WalkStatus.Complete, tree.Walk.Advance(1L << 20, CancellationToken.None));
        Assert.Equal(all.Length, tree.Walk.ReachedOffset);
        Assert.True(tree.Root["items"].TryGetCount(out var count));
        Assert.Equal(3_000, count);
    }

    [Fact]
    public void TheWalkCoversTheKeptSpine_ButNotArraysInsideElements()
    {
        const string Spec = """
            meta: {id: t, endian: le}
            seq:
              - {id: header, type: head}
              - {id: groups, type: group, repeat: expr, repeat-expr: 3}
            types:
              head:
                seq:
                  - {id: n, type: u1}
                  - {id: entries, type: rec, repeat: expr, repeat-expr: n}
              group:
                seq:
                  - {id: m, type: u1}
                  - {id: inner, type: rec, repeat: expr, repeat-expr: m}
              rec:
                seq:
                  - {id: len, type: u1}
                  - {id: body, size: len}
            """;
        using var tree = OpenedSpec.Over(Spec, 2, 1, 9, 0, 1, 5, 1, 7, 1, 3);
        Assert.Equal(WalkStatus.Complete, tree.Walk.Advance(100, CancellationToken.None));

        Assert.Equal((2L, true), tree.Root["header"]["entries"].ElementsFound);
        Assert.Equal((0L, false), tree.Root["groups"][0]["inner"].ElementsFound);
    }

    [Fact]
    public void ADisposedTreesWalk_IsCompleteAndTouchesNothing()
    {
        var tree = OpenedSpec.Over(LengthPrefixed, 1, 2);
        tree.Dispose();

        Assert.Equal(WalkStatus.Complete, tree.Walk.Advance(10, CancellationToken.None));
    }
}
