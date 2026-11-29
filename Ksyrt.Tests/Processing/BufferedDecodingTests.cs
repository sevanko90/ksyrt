using System.IO.Compression;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Processing;

public class BufferedDecodingTests
{
    private const string Blob = "meta: {id: t, endian: le}\nseq:\n  - {id: blob, size-eos: true, process: zlib}\n";

    private static byte[] Deflate(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(bytes);
        }

        return output.ToArray();
    }

    private static byte[] Concat(byte[] first, params byte[] rest) => [.. first, .. rest];

    private static byte[] Patterned(int length)
    {
        var bytes = new byte[length];
        new Random(7).NextBytes(bytes.AsSpan(0, Math.Min(length, 1000)));
        for (var i = 1000; i < length; i++)
        {
            bytes[i] = (byte)(i * 31 >> 3);
        }

        return bytes;
    }

    private static byte[] Read(KsNode node)
    {
        var value = node.ReadValue();
        Assert.True(value.IsDone, value.ToString());
        Assert.True(value.Result.TryGetByteRange(out var input, out var range));
        var bytes = new byte[range.Length];
        Assert.Equal(bytes.Length, input!.CopyTo(range.Offset, bytes));
        return bytes;
    }

    [Fact]
    public void Zlib_InflatesTheAttribute()
    {
        var original = Patterned(5000);
        using var tree = OpenedSpec.Load(Blob).Open(new MemoryInput(Deflate(original)));

        Assert.Equal(original, Read(tree.Root["blob"]));
    }

    [Fact]
    public void ACorruptZlibStream_FailsTheNode_WithTheDecompressorsMessage()
    {
        using var tree = OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: blob, size: 8, process: zlib}\n  - {id: after, type: u1}\n")
            .Open(new MemoryInput(new byte[] {0x78, 0x9c, 1, 2, 3, 4, 5, 6, 7}));

        var blob = tree.Root["blob"];

        Assert.Equal(KsNodeStatus.Failed, blob.Status);
        Assert.Equal(KsErrorKind.Decoding, blob.Error!.Kind);
        Assert.Equal(7, tree.Root["after"].AsInteger());
    }

    [Fact]
    public void DecodedBytesPastAMegabyte_AreServedAChunkAtATime()
    {
        var original = Patterned((3 << 20) + 17);
        using var tree = OpenedSpec.Load(Blob).Open(new MemoryInput(Deflate(original)), new ReadOptions { MaxDecodedRatio = 100_000 });

        var value = tree.Root["blob"].ReadValue();
        Assert.True(value.Result.TryGetByteRange(out var input, out var range));

        Assert.Equal(original.Length, range.Length);
        Assert.Equal(DecodedBuffer.ChunkSize, input!.GetContiguousSpan(0, int.MaxValue).Length);
        Assert.Equal(original[(2 << 20) + 5], input.GetContiguousSpan((2 << 20) + 5, 1)[0]);
        Assert.Equal(original, Read(tree.Root["blob"]));
    }

    [Fact]
    public void PlacingAZlibAttributeDecodesNothing_ReadingTheU4AfterItReadsFourBytes()
    {
        var input = new CountingInput(new MemoryInput(Concat(Deflate(Patterned(100)), 5, 0, 0, 0)));
        var deflated = Deflate(Patterned(100)).Length;
        var spec = OpenedSpec.Load($"meta: {{id: t, endian: le}}\nseq:\n  - {{id: blob, size: {deflated}, process: zlib}}\n  - {{id: after, type: u4}}\n");
        using var tree = spec.Open(input);

        Assert.Equal(5, tree.Root["after"].AsInteger());

        Assert.Equal(4, input.BytesRead);
    }

    [Fact]
    public void UnderABudget_ANodeThatNeedsADecodeIsPending_NeverMemoised_AndSettleDecodesIt()
    {
        var original = Patterned(5000);
        using var tree = OpenedSpec.Load(Blob).Open(new MemoryInput(Deflate(original)));
        var budget = new KsBudget(1 << 20, 1000);
        var node = tree.Root["blob"].Budgeted(budget);

        Assert.Equal(ExpressionStatus.Pending, node.ReadValue().Status);
        Assert.Equal(KsNodeStatus.Pending, node.Status);
        budget.Refill();
        Assert.Equal(ExpressionStatus.Pending, node.ReadValue().Status);

        Assert.Equal(SettleStatus.Done, tree.Settle(tree.Root["blob"], CancellationToken.None));

        budget.Refill();
        Assert.Equal(ExpressionStatus.Done, node.ReadValue().Status);
        Assert.Equal(original, Read(node));
    }

    private sealed class StopsOnce(CancellationTokenSource source) : IKsDecoder
    {
        public int Runs;

        public void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping)
        {
            Runs++;
            decoded.Write(new byte[1000]);
            if (Runs == 1)
            {
                source.Cancel();
            }

            decoded.Write(new byte[1000]);
        }
    }

    [Fact]
    public void AStoppedSettle_KeepsNothing_AndOpensNoSpillBufferThatOutlivesIt_AndASecondOneFinishes()
    {
        using var source = new CancellationTokenSource();
        var decoder = new StopsOnce(source);
        var registry = new KsProcessorRegistry().AddDecoder("stops_once", _ => decoder);
        var store = new RecordingSpillStore();
        var spec = OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: blob, size: 2, process: stops_once}\n");
        using var tree = spec.Open(new MemoryInput(new byte[] {1, 2}), new ReadOptions { Processors = registry, SpillStore = store, DecodedMemoryCap = 100 });

        Assert.Equal(SettleStatus.Stopped, tree.Settle(tree.Root["blob"], source.Token));
        Assert.All(store.Buffers, buffer => Assert.True(buffer.Disposed));

        Assert.Equal(SettleStatus.Done, tree.Settle(tree.Root["blob"], CancellationToken.None));
        Assert.Equal(2, decoder.Runs);
        Assert.Equal(2000, Read(tree.Root["blob"]).Length);
    }

    private sealed class Inflater(int bytes) : IKsDecoder
    {
        public void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping)
        {
            var step = new byte[1 << 16];
            for (var written = 0; written < bytes; written += step.Length)
            {
                if (!decoded.Write(step))
                {
                    return;
                }
            }
        }
    }

    [Fact]
    public void PastTheCap_WithNoStore_TheNodeFailsWithTheMessage_AndItsSiblingsRead()
    {
        var registry = new KsProcessorRegistry().AddDecoder("big", _ => new Inflater(3 << 20));
        var spec = OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: blob, size: 1, process: big}\n  - {id: after, type: u1}\n");
        using var tree = spec.Open(new MemoryInput(new byte[] {1, 9}), new ReadOptions { Processors = registry, DecodedMemoryCap = 2 << 20, MaxDecodedRatio = 10_000_000 });

        var blob = tree.Root["blob"];

        Assert.Equal(KsNodeStatus.Failed, blob.Status);
        Assert.Equal("decoded size exceeds 2 MB", blob.Error!.Message);
        Assert.Equal(9, tree.Root["after"].AsInteger());
    }

    [Fact]
    public void PastTheCap_WithAStore_ItSpills_ReadsTheSameBytes_AndTheBufferIsDisposedWithTheTree()
    {
        var original = Patterned((3 << 20) + 123);
        var compressed = Deflate(original);
        var store = new RecordingSpillStore();
        var options = new ReadOptions { DecodedMemoryCap = 1 << 20, SpillStore = store, MaxDecodedRatio = 100_000 };
        var spec = OpenedSpec.Load(Blob);

        var inMemory = spec.Open(new MemoryInput(compressed), new ReadOptions { MaxDecodedRatio = 100_000 });
        var expected = Read(inMemory.Root["blob"]);
        inMemory.Dispose();
        var tree = spec.Open(new MemoryInput(compressed), options);

        Assert.Equal(expected, Read(tree.Root["blob"]));
        Assert.Equal(original, expected);
        var buffer = Assert.Single(store.Buffers);
        Assert.True(buffer.Sealed);
        Assert.False(buffer.Disposed);

        tree.Dispose();

        Assert.True(buffer.Disposed);
    }

    [Fact]
    public void AStoreThatNeverReceivesASpill_OpensNothing()
    {
        var store = new RecordingSpillStore();
        using var tree = OpenedSpec.Load(Blob).Open(new MemoryInput(Deflate(Patterned(1000))), new ReadOptions { SpillStore = store });

        _ = Read(tree.Root["blob"]);

        Assert.Empty(store.Buffers);
    }

    [Fact]
    public void ADecompressionBomb_FailsOnTheRatio()
    {
        var bomb = Deflate(new byte[100 << 20]);
        using var tree = OpenedSpec.Load(Blob).Open(new MemoryInput(bomb), new ReadOptions { DecodedMemoryCap = 1 << 30 });

        var blob = tree.Root["blob"];

        Assert.Equal(KsNodeStatus.Failed, blob.Status);
        Assert.Contains("1000 times", blob.Error!.Message, StringComparison.Ordinal);
    }

    private sealed class Throws : IKsDecoder
    {
        public void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping) => throw new InvalidOperationException("the decoder broke");
    }

    [Fact]
    public void ADecoderThatThrows_FailsItsNode_AndNothingElse()
    {
        var registry = new KsProcessorRegistry().AddDecoder("breaks", _ => new Throws());
        var spec = OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: blob, size: 1, process: breaks}\n  - {id: after, type: u1}\n");
        using var tree = spec.Open(new MemoryInput(new byte[] {1, 9}), new ReadOptions { Processors = registry });

        Assert.Equal(KsNodeStatus.Failed, tree.Root["blob"].Status);
        Assert.Contains("the decoder broke", tree.Root["blob"].Error!.Message, StringComparison.Ordinal);
        Assert.Equal(9, tree.Root["after"].AsInteger());
    }

    [Fact]
    public void AZlibObject_ReadsFromTheInflatedBytes()
    {
        var spec = OpenedSpec.Load("meta: {id: t, endian: le}\nseq:\n  - {id: head, type: u1}\n  - {id: body, size-eos: true, process: zlib, type: inner}\ntypes:\n  inner:\n    seq:\n      - {id: a, type: u4}\n");
        using var tree = spec.Open(new MemoryInput(Concat(new byte[] { 3 }, Deflate(new byte[] { 7, 0, 0, 0 }))));

        Assert.Equal(7, tree.Root["body"]["a"].AsInteger());
        Assert.Equal(tree.Root["body"], tree.Root["body"]["a"].DecodedFrom);
    }
}
