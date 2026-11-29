using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Repeats;

/// <summary>
/// A walk keeps a checkpoint every thousand elements and the starts of a few recent blocks: finding
/// an element after the walk costs a block, and the next rows cost nothing more.
/// </summary>
public class CheckpointTests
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

    // The synthetic input is one filler byte everywhere (0xAA), so every record is 1 + 170 bytes.
    private const long RecordSize = 171;

    private static (CountingInput Input, KsTree Tree, long Count) WalkedMillions(long records)
    {
        var input = new CountingInput(new SyntheticInput(records * RecordSize));
        var tree = OpenedSpec.Load(LengthPrefixed).Open(input);
        Assert.True(tree.Root["items"].TryGetCount(out var count));
        Assert.Equal(records, count);
        return (input, tree, count);
    }

    [Fact]
    public void AnElementAfterTheWalk_ReadsOnlyItsBlock()
    {
        var (input, tree, _) = WalkedMillions(2_000_000);
        using (tree)
        {
            input.Reset();

            var len = tree.Root["items"][1_500_000]["len"].AsInteger();

            Assert.Equal(0xAA, len);
            var blockStart = 1_500_000 / 1024 * 1024 * RecordSize;
            Assert.All(input.Reads, read => Assert.InRange(read.Offset, blockStart, blockStart + (1024 * RecordSize)));
            Assert.InRange(input.DistinctBytesRead, 1, 1024 + 1);
        }
    }

    [Fact]
    public void ConsecutiveRowsAfterTheFirst_ReadOnlyTheirOwnBytes()
    {
        var (input, tree, _) = WalkedMillions(200_000);
        using (tree)
        {
            _ = tree.Root["items"][150_000]["len"].AsInteger();
            input.Reset();

            for (var i = 150_001; i < 150_101; i++)
            {
                Assert.Equal(0xAA, tree.Root["items"][i]["len"].AsInteger());
            }

            // Each row reads its length byte and not the thousand placements of a block walk.
            Assert.InRange(input.BytesRead, 100, 400);
        }
    }

    [Fact]
    public void ElementsOfAnyBlock_AreTheSameWhetherReachedByWalkingOrByCheckpoint()
    {
        var bytes = new List<byte>();
        for (var i = 0; i < 5_000; i++)
        {
            bytes.Add((byte)(i % 7));
            bytes.AddRange(Enumerable.Repeat((byte)i, i % 7));
        }

        using var forward = OpenedSpec.Over(LengthPrefixed, bytes.ToArray());
        using var jumping = OpenedSpec.Over(LengthPrefixed, bytes.ToArray());
        Assert.True(forward.Root["items"].TryGetCount(out _));
        var expected = new List<long>();
        var running = 0L;
        for (var i = 0; i < 5_000; i++)
        {
            expected.Add(running);
            running += 1 + (i % 7);
        }

        foreach (var i in new[] { 4_999, 3_000, 1_023, 1_024, 1_025, 0, 2_047, 2_048, 4_096, 17 })
        {
            Assert.Equal(expected[i], forward.Root["items"][i].Range.Offset);
            Assert.Equal(expected[i], jumping.Root["items"][i].Range.Offset);
            Assert.Equal(i % 7, jumping.Root["items"][i]["len"].AsInteger());
        }
    }

    [Fact]
    public void AnArrayKeepsAnEightThousandthOfTheStartsItWalked()
    {
        var (_, tree, _) = WalkedMillions(1_000_000);
        using (tree)
        {
            var array = tree.Root["items"].TryGetArray()!;
            var (checkpoints, blocks) = array.MemoryKept();

            Assert.InRange(checkpoints, 976, 1_000);
            Assert.InRange(blocks, 0, Ksyrt.Repeats.KsArray.RecentBlockLimit);
        }
    }
}
