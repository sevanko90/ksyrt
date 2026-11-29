using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Processing;

public class ProcessedAttributeTests
{
    private static KsTree Open(string ksy, byte[] bytes, ReadOptions? options = null)
        => OpenedSpec.Load(ksy).Open(new MemoryInput(bytes), options ?? new ReadOptions { Processors = SuiteProcessors.Registry });

    private static byte[] BytesOf(KsNode node)
    {
        var value = node.ReadValue();
        Assert.True(value.IsDone, value.ToString());
        return value.Result.ToByteArray();
    }

    [Fact]
    public void Xor_WithAOneByteKey_DecodesTheBytes()
    {
        using var tree = Open("meta: {id: t}\nseq:\n  - {id: packed, size: 3, process: xor(0xff)}\n", [1, 2, 3]);

        Assert.Equal(new byte[] { 0xFE, 0xFD, 0xFC }, BytesOf(tree.Root["packed"]));
    }

    [Fact]
    public void Xor_WithAByteArrayKey_CyclesItFromTheStartOfTheAttribute()
    {
        using var tree = Open("meta: {id: t}\nseq:\n  - {id: skip, size: 1}\n  - {id: packed, size: 5, process: 'xor([1, 2])'}\n", [9, 0, 0, 0, 0, 0]);

        Assert.Equal(new byte[] { 1, 2, 1, 2, 1 }, BytesOf(tree.Root["packed"]));
    }

    [Fact]
    public void Xor_WithAKeyOfNoBytes_FailsTheNode()
    {
        using var tree = Open("meta: {id: t}\nseq:\n  - {id: key, size: 0}\n  - {id: packed, size: 2, process: xor(key)}\n", [1, 2]);

        var packed = tree.Root["packed"];

        Assert.Equal(ExpressionStatus.Failed, packed.ReadValue().Status);
        Assert.Equal(KsNodeStatus.Failed, packed.Status);
        Assert.Equal(KsErrorKind.Decoding, packed.Error!.Kind);
        Assert.Contains("no bytes", packed.Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rol(3)", 0b1000_0001, 0b0000_1100)]
    [InlineData("ror(3)", 0b1000_0001, 0b0011_0000)]
    [InlineData("rol(11)", 0b1000_0001, 0b0000_1100)]
    [InlineData("rol(0)", 0b1000_0001, 0b1000_0001)]
    [InlineData("ror(8)", 0b1000_0001, 0b1000_0001)]
    [InlineData("rol(-1)", 0b0000_0001, 0b1000_0000)]
    public void Rotations_RotateEachByte_ByTheAmountModuloEight(string process, int raw, int decoded)
    {
        using var tree = Open($"meta: {{id: t}}\nseq:\n  - {{id: packed, size: 1, process: '{process}'}}\n", [(byte)raw]);

        Assert.Equal((byte)decoded, BytesOf(tree.Root["packed"])[0]);
    }

    [Fact]
    public void TheRawBytesAreTrimmedBeforeTheyAreDecoded()
    {
        using var tree = Open(
            "meta: {id: t}\nseq:\n  - {id: padded, size: 4, pad-right: 0x40, process: xor(0x15)}\n  - {id: ended, size: 4, terminator: 0x40, process: xor(0x15)}\n",
            [0x73, 0x74, 0x40, 0x40, 0x73, 0x40, 0x73, 0x73]);

        Assert.Equal(new byte[] { 0x66, 0x61 }, BytesOf(tree.Root["padded"]));
        Assert.Equal(new byte[] { 0x66 }, BytesOf(tree.Root["ended"]));
    }

    [Fact]
    public void ATypedAttribute_ReadsFromTheDecodedBytes_AndItsIoIsTheDecodedStream()
    {
        const string Ksy = """
            meta: {id: t, endian: le}
            seq:
              - {id: inner, size: 6, process: xor(0xff), type: block}
            types:
              block:
                seq:
                  - {id: a, type: u2}
                instances:
                  decoded_size: {value: _io.size}
                  rest: {pos: 2, size: 4}
            """;
        using var tree = Open(Ksy, [0xFE, 0xFF, 1, 2, 3, 4]);
        var inner = tree.Root["inner"];

        Assert.Equal(1, inner["a"].AsInteger());
        Assert.Equal(6, inner["decoded_size"].AsInteger());
        Assert.Equal(new byte[] { 0xFE, 0xFD, 0xFC, 0xFB }, BytesOf(inner["rest"]));
        Assert.Equal(new KsRange(2, 4, 0, 32), inner["rest"].Range);
        Assert.Equal(new KsRange(0, 6, 0, 48), tree.Root["inner"].Range);
    }

    [Fact]
    public void TheArgumentsSeeThePositionJustPastTheRawBytes_AndTheElementNumber()
    {
        using var tree = Open(
            "meta: {id: t}\nseq:\n  - {id: items, size: 2, process: 'xor(_index + _io.pos)', repeat: expr, repeat-expr: 2}\n",
            [0, 0, 0, 0]);

        Assert.Equal(new byte[] { 2, 2 }, BytesOf(tree.Root["items"][0]));
        Assert.Equal(new byte[] { 5, 5 }, BytesOf(tree.Root["items"][1]));
    }

    [Fact]
    public void ReadingTheSameProcessedAttributeTwice_DecodesOnce()
    {
        using var tree = Open("meta: {id: t}\nseq:\n  - {id: packed, size: 3, process: xor(1)}\n", [1, 2, 3]);

        _ = tree.Root["packed"].ReadValue().Result.TryGetByteRange(out var first, out _);
        _ = tree.Root["packed"].ReadValue().Result.TryGetByteRange(out var second, out _);

        Assert.Same(first, second);
    }

    [Fact]
    public void PlacingAProcessedAttribute_DecodesNothing_AndReadingAfterItReadsFourBytes()
    {
        const long Size = 1L << 30;
        var input = new CountingInput(new SyntheticInput(Size + 4, (Size, [1, 0, 0, 0])));
        var spec = OpenedSpec.Load($"meta: {{id: t, endian: le}}\nseq:\n  - {{id: blob, size: {Size}, process: xor(0x55)}}\n  - {{id: after, type: u4}}\n");
        using var tree = spec.Open(input);

        Assert.Equal(1, tree.Root["after"].AsInteger());

        Assert.Equal(4, input.BytesRead);
    }

    [Fact]
    public void ReadingAByteInTheMiddleOfAGigabyteXorAttribute_ReadsOneBlock()
    {
        const long Size = 1L << 30;
        var input = new CountingInput(new SyntheticInput(Size + 4));
        var spec = OpenedSpec.Load($"meta: {{id: t, endian: le}}\nseq:\n  - {{id: blob, size: {Size}, process: xor(0x55)}}\n  - {{id: after, type: u4}}\n");
        using var tree = spec.Open(input);
        var blob = tree.Root["blob"].ReadValue().Result;
        Assert.True(blob.TryGetByteRange(out var decoded, out _));
        input.Reset();

        var span = decoded!.GetContiguousSpan(500_000_000, 1);

        Assert.Equal(0xAA ^ 0x55, span[0]);
        Assert.Equal(DecodingView.BlockSize, input.BytesRead);
    }

    [Fact]
    public void ADecodedRange_IsCountedInTheDecodedBytes_AndDecodedFromSaysWhichAttribute()
    {
        const string Ksy = """
            meta: {id: t, endian: le}
            seq:
              - {id: head, type: u1}
              - {id: inner, size: 4, process: xor(0), type: block}
            types:
              block:
                seq:
                  - {id: a, type: u1}
                  - {id: b, type: u2}
            """;
        using var tree = Open(Ksy, [9, 1, 2, 3, 4]);
        var inner = tree.Root["inner"];
        var b = inner["b"];

        Assert.Equal(new KsRange(1, 2, 0, 16), b.Range);
        Assert.Equal(inner, b.DecodedFrom);
        Assert.Equal(inner, inner.DecodedFrom);
        Assert.Equal(new KsRange(1, 4, 0, 32), inner.Range);
        Assert.False(tree.Root["head"].DecodedFrom.IsValid);
        Assert.False(tree.Root.DecodedFrom.IsValid);
    }

    [Fact]
    public void ANodeUnderAnElementOfAProcessedRepeat_IsDecodedFromThatElement()
    {
        const string Ksy = """
            meta: {id: t, endian: le}
            seq:
              - {id: blocks, size: 2, process: xor(0), type: block, repeat: expr, repeat-expr: 2}
            types:
              block:
                seq:
                  - {id: a, type: u2}
            """;
        using var tree = Open(Ksy, [1, 0, 2, 0]);

        var second = tree.Root["blocks"][1];

        Assert.Equal(second, second["a"].DecodedFrom);
        Assert.NotEqual(tree.Root["blocks"][0], second["a"].DecodedFrom);
    }

    [Fact]
    public void Locate_StopsAtAProcessedAttribute()
    {
        const string Ksy = """
            meta: {id: t, endian: le}
            seq:
              - {id: inner, size: 4, process: xor(0), type: block}
            types:
              block:
                seq:
                  - {id: a, type: u4}
            """;
        using var tree = Open(Ksy, [1, 2, 3, 4]);

        var location = tree.Locate(2, null);

        Assert.Equal(KsLocationStatus.Found, location.Status);
        Assert.Equal("/inner", location.Deepest.Path);
    }

    [Fact]
    public void AProcessorNobodyRegistered_FailsItsNode_AndTheRestReads()
    {
        using var tree = Open(
            "meta: {id: t}\nseq:\n  - {id: a, type: u1}\n  - {id: packed, size: 2, process: my_cipher(1)}\n  - {id: b, type: u1}\n",
            [1, 2, 3, 4],
            new ReadOptions());

        var packed = tree.Root["packed"];

        Assert.Equal(KsNodeStatus.Failed, packed.Status);
        Assert.Contains("the custom processor 'my_cipher' is not registered", packed.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(4, tree.Root["b"].AsInteger());
        Assert.Equal(1, tree.Root["a"].AsInteger());
    }

    [Fact]
    public void ATransformThatThrowsWhenMade_FailsItsNode_AndNothingElse()
    {
        var registry = new KsProcessorRegistry().AddTransform("bad", _ => throw new InvalidOperationException("no such key"));
        using var tree = Open("meta: {id: t}\nseq:\n  - {id: packed, size: 2, process: bad}\n  - {id: b, type: u1}\n", [1, 2, 3], new ReadOptions { Processors = registry });

        Assert.Equal(KsNodeStatus.Failed, tree.Root["packed"].Status);
        Assert.Contains("no such key", tree.Root["packed"].Error!.Message, StringComparison.Ordinal);
        Assert.Equal(3, tree.Root["b"].AsInteger());
    }

    private sealed class ThrowsWhenRead : IKsByteTransform
    {
        public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded) => throw new InvalidOperationException("the block broke");
    }

    [Fact]
    public void AHostTransformThatThrows_FailsEveryNodeThatReadsIt_WithItsMessage_InAnyOrder()
    {
        var registry = new KsProcessorRegistry().AddTransform("breaks", _ => new ThrowsWhenRead());
        const string Ksy = "meta: {id: t}\nseq:\n  - {id: packed, size: 4, process: breaks}\n  - {id: b, type: u1}\ninstances:\n  same: {value: 'packed == [1, 2, 3, 4]'}\n  first: {value: 'packed[0]'}\n";
        var options = new ReadOptions { Processors = registry };
        var spec = OpenedSpec.Load(Ksy);
        string Describe(KsNode node)
        {
            var value = node.ReadValue();
            return $"{node.Status}|{node.Error?.Message}|{value}";
        }

        using var forwards = spec.Open(new MemoryInput(new byte[] { 1, 2, 3, 4, 5 }), options);
        var inOrder = new[] { "packed", "same", "first" }.Select(name => Describe(forwards.Root[name])).ToArray();
        using var backwards = spec.Open(new MemoryInput(new byte[] { 1, 2, 3, 4, 5 }), options);
        var reversed = new[] { "first", "same", "packed" }.Select(name => Describe(backwards.Root[name])).Reverse().ToArray();

        Assert.Equal(inOrder, reversed);
        Assert.All(inOrder, answer => Assert.Contains("the block broke", answer, StringComparison.Ordinal));
        Assert.All(inOrder, answer => Assert.StartsWith("Failed|", answer, StringComparison.Ordinal));
        Assert.Equal(5, forwards.Root["b"].AsInteger());
    }

    [Fact]
    public void AHostTransform_IsDecodedIntoABuffer_PendingUnderABudget_UntilSettled()
    {
        using var tree = Open("meta: {id: t}\nseq:\n  - {id: items, size: 2, process: 'my_custom_fx(1, true, [0])'}\n", [10, 20]);
        var node = tree.Root["items"].Budgeted(new KsBudget(1 << 20, 1000));

        Assert.Equal(ExpressionStatus.Pending, node.ReadValue().Status);
        Assert.Equal(SettleStatus.Done, tree.Settle(tree.Root["items"], CancellationToken.None));
        Assert.Equal(new byte[] { 11, 21 }, BytesOf(node));
    }

    [Fact]
    public void ASpillPublishedAfterTheTreeWasDisposed_IsDisposedAtOnce()
    {
        var store = new RecordingSpillStore();
        var tree = OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: a, type: u1}\n").Open(new MemoryInput(new byte[] { 1 }));
        var buffer = (RecordingSpillStore.Buffer)store.Open(1)!;
        tree.Dispose();

        tree.KeepSpill(buffer);

        Assert.True(buffer.Disposed);
    }

    [Fact]
    public void AProcessedAttributeOverBytesStillArriving_IsIncomplete_ThenRightOnceTheyArrive()
    {
        var input = new GrowingInput([1, 2, 3, 4, 5, 6], arrived: 3);
        var spec = OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: packed, size: 4, process: xor(0xff)}\n  - {id: tail, size: 2}\n");
        using var tree = spec.Open(input);

        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["packed"].Status);
        Assert.Equal(ExpressionStatus.Incomplete, tree.Root["packed"].ReadValue().Status);

        input.ArriveAllAndSettle();

        Assert.Equal(KsNodeStatus.Ready, tree.Root["packed"].Status);
        Assert.Equal(new byte[] { 0xFE, 0xFD, 0xFC, 0xFB }, BytesOf(tree.Root["packed"]));
    }

    [Fact]
    public void ACustomTransform_IsMadeFromItsArguments_ForEachElement()
    {
        using var tree = Open(
            "meta: {id: t}\nseq:\n  - {id: items, size: 2, process: 'my_custom_fx(_index + 1, true, [0])', repeat: expr, repeat-expr: 2}\n",
            [10, 20, 30, 40]);

        Assert.Equal(new byte[] { 11, 21 }, BytesOf(tree.Root["items"][0]));
        Assert.Equal(new byte[] { 32, 42 }, BytesOf(tree.Root["items"][1]));
    }

    [Fact]
    public void AProcessWithTheWrongArguments_IsASpecProblemOnItsNode()
    {
        using var tree = Open("meta: {id: t}\nseq:\n  - {id: packed, size: 2, process: xor}\n  - {id: b, type: u1}\n", [1, 2, 3]);

        Assert.Equal(KsErrorKind.Spec, tree.Root["packed"].Error!.Kind);
        Assert.Contains("takes 1 argument", tree.Root["packed"].Error!.Message, StringComparison.Ordinal);
    }
}
