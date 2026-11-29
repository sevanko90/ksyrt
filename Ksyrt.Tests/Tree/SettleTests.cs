using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>Settle does a node's pending work unbudgeted, stops when told to, and never waits.</summary>
public class SettleTests
{
    private const string Records = """
        meta: {id: t, endian: le}
        seq:
          - {id: head, type: u1}
          - {id: items, type: rec, repeat: eos}
        types:
          rec:
            seq:
              - {id: len, type: u1}
              - {id: body, size: len}
        """;

    private static byte[] Bytes(int records)
    {
        var bytes = new List<byte> { 9 };
        for (var i = 0; i < records; i++)
        {
            bytes.Add((byte)(i % 4));
            bytes.AddRange(new byte[i % 4]);
        }

        return bytes.ToArray();
    }

    [Fact]
    public void SettlingAnArray_FindsItsCountAndEnd_ForTheNextBudgetedQuery()
    {
        using var tree = OpenedSpec.Over(Records, Bytes(20_000));
        var items = tree.Root["items"];

        Assert.Equal(SettleStatus.Done, tree.Settle(items, CancellationToken.None));

        var budgeted = items.Budgeted(new Ksyrt.Budgets.KsBudget(0, 0));
        Assert.True(budgeted.TryGetCount(out var count));
        Assert.Equal(20_000, count);
    }

    [Fact]
    public void SettlingAnObject_PlacesItsEnd()
    {
        using var tree = OpenedSpec.Over(Records, Bytes(3));
        var first = tree.Root["items"][0];

        Assert.Equal(SettleStatus.Done, tree.Settle(first, CancellationToken.None));
        Assert.Equal(SettleStatus.Done, tree.Settle(tree.Root["head"], CancellationToken.None));
    }

    [Fact]
    public void ATokenThatHasFired_StopsTheWorkAtOnce_AndNothingHalfDoneIsKept()
    {
        using var tree = OpenedSpec.Over(Records, Bytes(20_000));
        var items = tree.Root["items"];
        using var fired = new CancellationTokenSource();
        fired.Cancel();

        Assert.Equal(SettleStatus.Stopped, tree.Settle(items, fired.Token));

        Assert.Equal(SettleStatus.Done, tree.Settle(items, CancellationToken.None));
        Assert.True(items.TryGetCount(out var count));
        Assert.Equal(20_000, count);
    }

    [Fact]
    public void AStopInTheMiddle_KeepsWhatWasFinished_AndSettlingAgainCarriesOn()
    {
        using var source = new CancellationTokenSource();
        var input = new CancelAfterReads(new Ksyrt.Input.MemoryInput(Bytes(20_000)), source, reads: 3_000);
        using var tree = OpenedSpec.Over(Records, input);
        var items = tree.Root["items"];

        Assert.Equal(SettleStatus.Stopped, tree.Settle(items, source.Token));
        var found = items.ElementsFound.Found;
        Assert.InRange(found, 1, 19_999);

        using var fresh = new CancellationTokenSource();
        Assert.Equal(SettleStatus.Done, tree.Settle(items, fresh.Token));
        Assert.True(items.TryGetCount(out var count));
        Assert.Equal(20_000, count);
    }

    private sealed class CancelAfterReads(Ksyrt.Input.IBinaryInput inner, CancellationTokenSource source, int reads) : Ksyrt.Input.IBinaryInput
    {
        private int seen;

        public long AvailableLength => inner.AvailableLength;

        public bool LengthSettled => inner.LengthSettled;

        public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
        {
            if (++this.seen == reads)
            {
                source.Cancel();
            }

            return inner.GetContiguousSpan(offset, maxLength);
        }

        public int CopyTo(long offset, Span<byte> destination) => inner.CopyTo(offset, destination);
    }

    [Fact]
    public void AnInputStillArriving_SettlesAsIncomplete_WithoutWaiting()
    {
        var all = Bytes(100);
        var input = new GrowingInput(all, arrived: all.Length / 2);
        using var tree = OpenedSpec.Over(Records, input);
        var items = tree.Root["items"];

        Assert.Equal(SettleStatus.Incomplete, tree.Settle(items, CancellationToken.None));
        Assert.True(items.ElementsFound.Found > 10);

        input.ArriveAllAndSettle();

        Assert.Equal(SettleStatus.Done, tree.Settle(items, CancellationToken.None));
        Assert.True(items.TryGetCount(out var count));
        Assert.Equal(100, count);
    }

    [Fact]
    public void ANodeOfAnotherTree_HasNothingToSettle()
    {
        using var one = OpenedSpec.Over(Records, Bytes(2));
        using var other = OpenedSpec.Over(Records, Bytes(2));

        Assert.Equal(SettleStatus.Done, one.Settle(other.Root["items"], CancellationToken.None));
        Assert.Equal(SettleStatus.Done, one.Settle(default, CancellationToken.None));
    }
}
