using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Streams;

public class KsStreamWindowTests
{
    private static readonly byte[] Bytes = [10, 11, 12, 13, 14, 15, 16, 17];

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void AWindow_BoundsEveryReadUnderIt(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, Bytes));
        io.ReadU1(out _);

        Assert.Equal(ReadStatus.Done, io.ReadWindow(3, out var window));

        Assert.True(window.IsBounded);
        Assert.Equal(1, window.Start);
        Assert.Equal(0, window.Pos);
        Assert.Equal(ReadStatus.Done, window.Size(out long size));
        Assert.Equal(3, size);
        Assert.Equal(ReadStatus.Done, window.ReadU2Le(out ushort u2));
        Assert.Equal(0x0C0B, u2);
        Assert.Equal(ReadStatus.EndOfStream, window.ReadU2Le(out _));
        Assert.Equal(ReadStatus.Done, window.ReadU1(out byte last));
        Assert.Equal(13, last);
        window.IsEof(out bool atEnd);
        Assert.True(atEnd);

        // The parent moved past the window's bytes and reads on from there.
        Assert.Equal(4, io.Pos);
        io.ReadU1(out byte next);
        Assert.Equal(14, next);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void ATerminatorScan_StopsAtTheWindowsEnd(string kind)
    {
        var window = new KsStream(TestInputs.Create(kind, Bytes)).Window(new ByteRange(2, 3));

        Assert.Equal(ReadStatus.EndOfStream, window.ReadBytesTerm(16, false, true, true, out _));
        Assert.Equal(ReadStatus.Done, window.ReadBytesTerm(16, false, true, false, out var range));
        Assert.Equal(new ByteRange(2, 3), range);
    }

    [Fact]
    public void SizeEos_InAWindow_IsTheRestOfTheWindow()
    {
        var window = new KsStream(TestInputs.Create("memory", Bytes)).Window(new ByteRange(2, 4));
        window.ReadU1(out _);

        Assert.Equal(ReadStatus.Done, window.ReadBytesFull(out var rest));
        Assert.Equal(new ByteRange(3, 3), rest);
    }

    [Fact]
    public void AWindowLargerThanItsParentsRest_IsEndOfStream()
    {
        var io = new KsStream(TestInputs.Create("memory", Bytes));
        var parent = io.Window(new ByteRange(0, 4));

        Assert.Equal(ReadStatus.EndOfStream, parent.ReadWindow(5, out _));
        Assert.Equal(ReadStatus.EndOfStream, io.ReadWindow(9, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => parent.Window(new ByteRange(2, 3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => parent.Window(new ByteRange(-1, 1)));
    }

    [Fact]
    public void Seek_IsRelativeToTheWindow_AndMayGoPastTheEnd()
    {
        var window = new KsStream(TestInputs.Create("memory", Bytes)).Window(new ByteRange(4, 4));

        window.Seek(2);
        Assert.Equal(6, window.Offset);
        window.ReadU1(out byte b);
        Assert.Equal(16, b);

        window.Seek(10);
        Assert.Equal(ReadStatus.EndOfStream, window.ReadU1(out _));
        Assert.Equal(ReadStatus.EndOfStream, window.ReadBytesFull(out _));
        window.IsEof(out bool atEnd);
        Assert.True(atEnd);
    }

    [Fact]
    public void AWholeInputStream_HasTheInputsSize()
    {
        var io = new KsStream(TestInputs.Create("memory", Bytes));

        Assert.False(io.IsBounded);
        Assert.Equal(ReadStatus.Done, io.Size(out long size));
        Assert.Equal(8, size);
    }
}
