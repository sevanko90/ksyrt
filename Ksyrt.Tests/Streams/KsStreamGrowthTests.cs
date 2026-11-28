using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Streams;

public class KsStreamGrowthTests
{
    private static readonly byte[] Bytes = [1, 2, 3, 4, 0, 6, 7, 8];

    [Fact]
    public void PastWhatHasArrived_AReadIsIncomplete_ThenDoneOnceItArrives()
    {
        var input = new GrowingInput(Bytes, arrived: 2);
        var io = new KsStream(input);

        Assert.Equal(ReadStatus.Incomplete, io.ReadU4Le(out _));
        Assert.Equal(0, io.Pos);

        input.Arrive(2);
        Assert.Equal(ReadStatus.Done, io.ReadU4Le(out uint u4));
        Assert.Equal(0x04030201u, u4);
    }

    [Fact]
    public void PastTheEndOfASettledInput_AReadIsEndOfStream()
    {
        var input = new GrowingInput(Bytes, arrived: 2);
        input.SettleHere();
        var io = new KsStream(input);

        Assert.Equal(ReadStatus.EndOfStream, io.ReadU4Le(out _));
        Assert.Equal(ReadStatus.EndOfStream, io.ReadBitsIntBe(17, out _));
        Assert.Equal(ReadStatus.EndOfStream, io.ReadBytes(3, out _));
    }

    [Fact]
    public void AnInputSettlingBetweenTheLengthReads_IsNotMistakenForItsEnd()
    {
        // Reading the flag after the length would see "settled" with the old length of 2.
        var input = new GrowingInput(Bytes, arrived: 2);
        var io = new KsStream(input);
        input.SettleBehindTheNextLengthRead();

        Assert.Equal(ReadStatus.Incomplete, io.ReadU4Le(out _));
        Assert.Equal(ReadStatus.Done, io.ReadU4Le(out _));
    }

    [Fact]
    public void ATerminatorNotYetArrived_IsIncomplete_NeverNotFound()
    {
        var input = new GrowingInput(Bytes, arrived: 3);
        var io = new KsStream(input);

        Assert.Equal(ReadStatus.Incomplete, io.ReadBytesTerm(0, false, true, false, out _));
        Assert.Equal(ReadStatus.Incomplete, io.ReadBytesTerm([0, 6], false, true, false, out _));
        Assert.Equal(0, io.Pos);

        input.Arrive(3);
        Assert.Equal(ReadStatus.Done, io.ReadBytesTerm(0, false, true, false, out var range));
        Assert.Equal(new ByteRange(0, 4), range);
    }

    [Fact]
    public void ATerminatorScan_SettlingBetweenTheLengthReads_KeepsScanning()
    {
        var input = new GrowingInput(Bytes, arrived: 3);
        var io = new KsStream(input);
        input.SettleBehindTheNextLengthRead();

        // The first turn sees an unsettled input of 3 and scans it; the scan's next turn re-reads
        // the length, finds the rest arrived, and carries on to the terminator.
        Assert.Equal(ReadStatus.Done, io.ReadBytesTerm(0, false, true, true, out var range));
        Assert.Equal(new ByteRange(0, 4), range);
    }

    [Fact]
    public void AnUnterminatedScan_EndsOnlyWhenTheInputSettles()
    {
        var input = new GrowingInput(Bytes, arrived: 8);
        var io = new KsStream(input);

        Assert.Equal(ReadStatus.Incomplete, io.ReadBytesTerm(9, false, true, false, out _));

        input.SettleHere();
        Assert.Equal(ReadStatus.Done, io.ReadBytesTerm(9, false, true, false, out var range));
        Assert.Equal(new ByteRange(0, 8), range);
    }

    [Fact]
    public void SizeEosAndSize_OverAnUnsettledInput_AreIncomplete()
    {
        var input = new GrowingInput(Bytes, arrived: 8);
        var io = new KsStream(input);

        Assert.Equal(ReadStatus.Incomplete, io.ReadBytesFull(out _));
        Assert.Equal(ReadStatus.Incomplete, io.Size(out _));
        Assert.Equal(ReadStatus.Done, io.IsEof(out bool atStart));
        Assert.False(atStart);
        var atArrived = io;
        atArrived.Seek(8);
        Assert.Equal(ReadStatus.Incomplete, atArrived.IsEof(out _));

        input.SettleHere();
        Assert.Equal(ReadStatus.Done, io.ReadBytesFull(out var all));
        Assert.Equal(new ByteRange(0, 8), all);
        Assert.Equal(ReadStatus.Done, atArrived.IsEof(out bool atEnd));
        Assert.True(atEnd);
    }

    [Fact]
    public void AWindowWhoseBytesHaveArrived_IsFinalEvenWhileTheInputGrows()
    {
        var input = new GrowingInput(Bytes, arrived: 6);
        var io = new KsStream(input);

        Assert.Equal(ReadStatus.Incomplete, io.ReadWindow(7, out _));
        Assert.Equal(ReadStatus.Done, io.ReadWindow(4, out var window));

        Assert.Equal(ReadStatus.Done, window.ReadBytesFull(out var all));
        Assert.Equal(new ByteRange(0, 4), all);
        Assert.Equal(ReadStatus.Done, window.ReadBytesTerm(9, false, true, false, out var empty));
        Assert.Equal(new ByteRange(4, 0), empty);
    }

    [Fact]
    public void AWindowsTerminatorScan_PastWhatHasArrived_IsIncomplete()
    {
        var input = new GrowingInput(Bytes, arrived: 2);
        var window = new KsStream(input).Window(new ByteRange(0, 6));

        Assert.Equal(ReadStatus.Incomplete, window.ReadBytesTerm(9, false, true, false, out _));
        Assert.Equal(ReadStatus.Incomplete, window.ReadBytesTerm([9, 9], false, true, false, out _));
        Assert.Equal(ReadStatus.Incomplete, window.ReadBytesFull(out _));
    }
}
