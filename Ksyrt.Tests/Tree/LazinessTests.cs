using Ksyrt.Specs;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>
/// Laziness is tested, not trusted: a counting input records every range read, over synthetic
/// inputs of gigabytes that are never in memory, and the tests say what may be touched.
/// </summary>
public class LazinessTests
{
    private const long FourGigabytes = 4L << 30;

    private const string SizedBlob = """
        meta:
          id: sized_blob
          endian: be
        seq:
          - id: version
            type: u1
          - id: data_size
            type: u4
          - id: data
            size: data_size
          - id: trailer
            type: u4
        """;

    private static (CountingInput Input, long DataSize) SizedBlobInput()
    {
        var dataSize = FourGigabytes - 5 - 4;
        var header = new byte[] { 7, (byte)(dataSize >> 24), (byte)(dataSize >> 16), (byte)(dataSize >> 8), (byte)dataSize };
        return (new CountingInput(new SyntheticInput(FourGigabytes, (0, header), (FourGigabytes - 4, [0, 0, 1, 2]))), dataSize);
    }

    [Fact]
    public void OpeningReadsNothing()
    {
        var (input, _) = SizedBlobInput();

        using var tree = OpenedSpec.Load(SizedBlob).Open(input);
        _ = tree.Root.Kind;
        _ = tree.Root["data"].Name;

        Assert.Empty(input.Reads);
    }

    [Fact]
    public void ReadingTheFirstFieldOfAHugeInput_ReadsItsBytesAndNothingElse()
    {
        var (input, _) = SizedBlobInput();
        using var tree = OpenedSpec.Load(SizedBlob).Open(input);

        Assert.Equal(7, tree.Root["version"].AsInteger());

        Assert.Equal(1, input.DistinctBytesRead);
    }

    [Fact]
    public void SkippingASizedBlob_ReadsOnlyItsLengthField()
    {
        var (input, dataSize) = SizedBlobInput();
        using var tree = OpenedSpec.Load(SizedBlob).Open(input);

        // The trailer is 4 GB in, after the blob: placing it needs the blob's size and nothing of
        // what is in it - and not even the version before the length field.
        Assert.Equal(258, tree.Root["trailer"].AsInteger());

        Assert.False(input.Touched(0, 1), "the version was read to place the length field");
        Assert.False(input.Touched(5, dataSize), "the blob was read");
        Assert.Equal(4 + 4, input.DistinctBytesRead);
    }

    [Fact]
    public void ABytesNode_IsARangeOfTheInput_NotACopy()
    {
        var (input, dataSize) = SizedBlobInput();
        using var tree = OpenedSpec.Load(SizedBlob).Open(input);

        var range = tree.Root["data"].AsBytes();

        Assert.Equal(new ByteRange(5, dataSize), range);
        Assert.False(input.Touched(5, dataSize));
    }

    [Fact]
    public void AFixedSizeArray_FindsElementNineMillionByArithmetic()
    {
        const string Spec = """
            meta:
              id: big_array
              endian: le
            seq:
              - id: count
                type: u4
              - id: items
                type: u4
                repeat: expr
                repeat-expr: count
            """;
        var input = new CountingInput(new SyntheticInput(4 + (10_000_000L * 4), (0, BitConverter.GetBytes(10_000_000)), (4 + (9_000_000L * 4), BitConverter.GetBytes(0xCAFE))));
        using var tree = OpenedSpec.Load(Spec).Open(input);

        var value = tree.Root["items"][9_000_000].AsInteger();

        Assert.Equal(0xCAFE, value);
        Assert.Equal(4 + 4, input.DistinctBytesRead);
    }

    [Fact]
    public void AnArrayOfFixedSizeObjects_IsArithmeticToo()
    {
        const string Spec = """
            meta:
              id: records
              endian: le
            seq:
              - id: items
                type: record
                repeat: expr
                repeat-expr: 5000000
            types:
              record:
                seq:
                  - id: a
                    type: u2
                  - id: b
                    type: u4
            """;
        var input = new CountingInput(new SyntheticInput(5_000_000L * 6, (3_000_000L * 6 + 2, BitConverter.GetBytes(77))));
        using var tree = OpenedSpec.Load(Spec).Open(input);

        var b = tree.Root["items"][3_000_000]["b"].AsInteger();

        Assert.Equal(77, b);
        Assert.Equal(4, input.DistinctBytesRead);
    }

    [Fact]
    public void TheFormatOneGigabyteIn_CostsTheSameFourBytes()
    {
        const string Spec = """
            meta:
              id: sized_blob
              endian: be
            seq:
              - id: version
                type: u1
              - id: data_size
                type: b24
              - id: data
                size: data_size
            """;
        var input = new CountingInput(new SyntheticInput(2L << 30, (1L << 30, [3, 0, 0, 5])));
        var spec = OpenedSpec.Load(Spec);

        using var tree = spec.Open(input, at: 1L << 30);

        Assert.Equal(3, tree.Root["version"].AsInteger());
        Assert.Equal(5, tree.Root["data_size"].AsInteger());
        var data = tree.Root["data"].AsBytes();
        Assert.Equal((1L << 30) + 4, data.Offset);
        Assert.Equal(5, data.Length);
        Assert.Equal(4, input.DistinctBytesRead);
        Assert.All(input.Reads, read => Assert.True(read.Offset >= 1L << 30));
    }

    [Fact]
    public void AnUnsizedObject_IsPlacedByItsSizesAlone()
    {
        const string Spec = """
            meta:
              id: chain
              endian: le
            seq:
              - id: first
                type: chunk
              - id: second
                type: chunk
            types:
              chunk:
                seq:
                  - id: len
                    type: u4
                  - id: body
                    size: len
            """;
        var input = new CountingInput(new SyntheticInput(
            4L << 30,
            (0, BitConverter.GetBytes(3_000_000_000)),
            (4 + 3_000_000_000L, BitConverter.GetBytes(6))));
        using var tree = OpenedSpec.Load(Spec).Open(input);

        var range = tree.Root["second"]["body"].AsBytes();

        Assert.Equal(new ByteRange(4 + 3_000_000_000L + 4, 6), range);
        Assert.Equal(8, input.DistinctBytesRead);
    }
}
