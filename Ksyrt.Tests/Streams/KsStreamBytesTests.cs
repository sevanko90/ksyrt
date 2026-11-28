using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Streams;

public class KsStreamBytesTests
{
    private static readonly byte[] Bytes = [1, 2, 0, 3, 4, 0, 5];

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void FixedSize_ReturnsTheRange_AndMovesPastIt(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, Bytes));

        Assert.Equal(ReadStatus.Done, io.ReadBytes(3, out var range));
        Assert.Equal(new ByteRange(0, 3), range);
        Assert.Equal(3, io.Pos);
        Assert.Equal(ReadStatus.Done, io.ReadBytes(0, out var empty));
        Assert.Equal(new ByteRange(3, 0), empty);
        Assert.Equal(ReadStatus.EndOfStream, io.ReadBytes(5, out _));
        Assert.Equal(3, io.Pos);
        Assert.Throws<ArgumentOutOfRangeException>(() => io.ReadBytes(-1, out _));
    }

    [Fact]
    public void FixedSize_AlignsFirst()
    {
        var io = new KsStream(TestInputs.Create("memory", Bytes));
        io.ReadBitsIntBe(3, out _);

        io.ReadBytes(2, out var range);

        Assert.Equal(new ByteRange(1, 2), range);
        Assert.Equal(0, io.PendingBitCount);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void SizeEos_RunsToTheEnd(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, Bytes));
        io.ReadU2Le(out _);

        Assert.Equal(ReadStatus.Done, io.ReadBytesFull(out var rest));
        Assert.Equal(new ByteRange(2, 5), rest);
        Assert.Equal(ReadStatus.Done, io.ReadBytesFull(out var none));
        Assert.Equal(new ByteRange(7, 0), none);
    }

    // Terminator 0 from position 0: found at 2.
    [Theory]
    [InlineData(false, false, 0, 2, 2)]
    [InlineData(false, true, 0, 2, 3)]
    [InlineData(true, false, 0, 3, 2)]
    [InlineData(true, true, 0, 3, 3)]
    public void ATerminatorFound_AppliesIncludeAndConsume(bool include, bool consume, long offset, long length, long posAfter)
    {
        foreach (string kind in new[] { "memory", "split" })
        {
            foreach (bool eosError in new[] { false, true })
            {
                var io = new KsStream(TestInputs.Create(kind, Bytes));

                Assert.Equal(ReadStatus.Done, io.ReadBytesTerm(0, include, consume, eosError, out var range));
                Assert.Equal(new ByteRange(offset, length), range);
                Assert.Equal(posAfter, io.Pos);
            }
        }
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void ATerminatorNotFound_IsAnErrorOnlyWithEosError(string kind)
    {
        foreach (bool include in new[] { false, true })
        {
            foreach (bool consume in new[] { false, true })
            {
                var io = new KsStream(TestInputs.Create(kind, Bytes));
                io.Seek(1);

                Assert.Equal(ReadStatus.EndOfStream, io.ReadBytesTerm(9, include, consume, true, out _));
                Assert.Equal(1, io.Pos);
                Assert.Equal(ReadStatus.Done, io.ReadBytesTerm(9, include, consume, false, out var range));
                Assert.Equal(new ByteRange(1, 6), range);
                Assert.Equal(7, io.Pos);
            }
        }
    }

    [Fact]
    public void WithoutConsume_TheNextReadStartsAtTheTerminator()
    {
        var io = new KsStream(TestInputs.Create("memory", Bytes));

        io.ReadBytesTerm(0, false, false, true, out _);
        io.ReadBytesTerm(0, false, false, true, out var again);

        Assert.Equal(new ByteRange(2, 0), again);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void AMultiByteTerminator_MatchesOnlyAWholeAlignedUnit(string kind)
    {
        // 00 00 at offsets 1-2 straddles two units; the aligned 00 00 is at 4-5.
        byte[] bytes = [0x41, 0x00, 0x00, 0x42, 0x00, 0x00, 0x43, 0x00];
        var io = new KsStream(TestInputs.Create(kind, bytes));

        Assert.Equal(ReadStatus.Done, io.ReadBytesTerm([0, 0], false, true, true, out var range));
        Assert.Equal(new ByteRange(0, 4), range);
        Assert.Equal(6, io.Pos);

        var including = new KsStream(TestInputs.Create(kind, bytes));
        including.ReadBytesTerm([0, 0], true, false, true, out var withTerminator);
        Assert.Equal(new ByteRange(0, 6), withTerminator);
        Assert.Equal(4, including.Pos);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void AMultiByteTerminatorNotFound_IncludesATrailingPartialUnit(string kind)
    {
        byte[] bytes = [0x41, 0x00, 0x42, 0x00, 0x43];
        var io = new KsStream(TestInputs.Create(kind, bytes));

        Assert.Equal(ReadStatus.EndOfStream, io.ReadBytesTerm([0, 0], false, true, true, out _));
        Assert.Equal(ReadStatus.Done, io.ReadBytesTerm([0, 0], false, true, false, out var range));
        Assert.Equal(new ByteRange(0, 5), range);
        Assert.Equal(5, io.Pos);
    }

    [Fact]
    public void SizeAndTerminator_IsATerminatorScanInAWindow()
    {
        // `size: 5, terminator: 0` - Kaitai's BytesTerminate over the sized bytes.
        var io = new KsStream(TestInputs.Create("memory", Bytes));
        io.ReadWindow(5, out var sized);

        sized.ReadBytesTerm(0, false, false, false, out var value);

        Assert.Equal(new ByteRange(0, 2), value);
        Assert.Equal(5, io.Pos);
    }
}
