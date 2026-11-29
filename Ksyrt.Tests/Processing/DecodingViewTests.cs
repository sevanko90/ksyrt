using Ksyrt.Input;
using Ksyrt.Processing;

namespace Ksyrt.Tests.Processing;

public class DecodingViewTests
{
    private sealed class AddIndex : IKsByteTransform
    {
        public int Calls;

        public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded)
        {
            Calls++;
            for (var i = 0; i < encoded.Length; i++)
            {
                decoded[i] = unchecked((byte)(encoded[i] + index + i));
            }
        }
    }

    private sealed class Throwing : IKsByteTransform
    {
        public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded) => throw new InvalidOperationException("the cipher broke");
    }

    private static DecodingView Over(int length, IKsByteTransform transform, long rawStart = 0)
        => new(new MemoryInput(new byte[length + (int)rawStart]), rawStart, length, transform);

    [Fact]
    public void TheViewIsAsLongAsTheRawRange_AndSettled()
    {
        var view = Over(1000, new AddIndex(), rawStart: 10);

        Assert.Equal(1000, view.AvailableLength);
        Assert.True(view.LengthSettled);
        Assert.True(view.GetContiguousSpan(1000, 4).IsEmpty);
    }

    [Fact]
    public void AByteIsDecodedFromItsRawByteAndItsPlaceInTheAttribute()
    {
        var view = Over(200_000, new AddIndex());

        Assert.Equal(unchecked((byte)150_000), view.GetContiguousSpan(150_000, 1)[0]);
        Assert.Equal(unchecked((byte)65_536), view.GetContiguousSpan(65_536, 1)[0]);
    }

    [Fact]
    public void ASpanEndsAtItsBlock_AsTheInputContractAllows()
    {
        var view = Over(200_000, new AddIndex());

        var span = view.GetContiguousSpan(DecodingView.BlockSize - 3, 100);

        Assert.Equal(3, span.Length);
    }

    [Fact]
    public void ReadingTheSameBlockAgain_DoesNotDecodeItAgain()
    {
        var transform = new AddIndex();
        var view = Over(200_000, transform);

        _ = view.GetContiguousSpan(10, 4);
        _ = view.GetContiguousSpan(20, 4);
        _ = view.GetContiguousSpan(70_000, 4);
        _ = view.GetContiguousSpan(30, 4);

        Assert.Equal(2, transform.Calls);
    }

    [Fact]
    public void AtMostFourBlocksAreKept_AndASpanOfADroppedBlockStaysValid()
    {
        var view = Over(DecodingView.BlockSize * 10, new AddIndex());
        var first = view.GetContiguousSpan(0, 8);
        var firstBytes = first.ToArray();

        for (var block = 1; block < 10; block++)
        {
            _ = view.GetContiguousSpan(block * (long)DecodingView.BlockSize, 1);
            Assert.True(view.BlocksKept <= DecodingView.RecentLimit);
        }

        Assert.Equal(DecodingView.RecentLimit, view.BlocksKept);
        Assert.Equal(firstBytes, first.ToArray());
    }

    [Fact]
    public void CopyTo_DecodesIntoTheDestination_AndAllocatesNothing()
    {
        var view = Over(300_000, new AddIndex());
        var destination = new byte[100_000];
        _ = view.CopyTo(1000, destination);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var copied = view.CopyTo(5000, destination);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(destination.Length, copied);
        Assert.Equal(unchecked((byte)5000), destination[0]);
        Assert.Equal(unchecked((byte)(5000 + 99_999)), destination[^1]);
        Assert.Equal(0, view.BlocksKept);
        Assert.True(allocated < 200, $"CopyTo allocated {allocated} bytes");
    }

    [Fact]
    public void CopyTo_StopsAtTheEnd()
    {
        var view = Over(100, new AddIndex());
        var destination = new byte[300];

        Assert.Equal(40, view.CopyTo(60, destination));
        Assert.Equal(0, view.CopyTo(100, destination));
    }

    [Fact]
    public void ATransformThatThrows_ReadsAsShort_AndTheViewSaysWhy()
    {
        var view = Over(1000, new Throwing());

        Assert.True(view.GetContiguousSpan(0, 8).IsEmpty);
        Assert.Equal(0, view.CopyTo(0, new byte[8]));
        Assert.Equal("the cipher broke", view.Fault);
    }

    [Fact]
    public void AViewWithNoFault_SaysNone() => Assert.Null(Over(10, new AddIndex()).Fault);
}
