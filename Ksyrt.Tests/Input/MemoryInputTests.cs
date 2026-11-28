using Ksyrt.Input;

namespace Ksyrt.Tests.Input;

public class MemoryInputTests
{
    private static readonly byte[] Bytes = [1, 2, 3, 4, 5];

    [Fact]
    public void ASpanIsServedWhole_UpToTheEnd()
    {
        IBinaryInput input = new MemoryInput(Bytes);

        Assert.Equal([2, 3, 4], input.GetContiguousSpan(1, 3).ToArray());
        Assert.Equal([4, 5], input.GetContiguousSpan(3, 10).ToArray());
    }

    [Fact]
    public void AtOrPastTheEnd_TheSpanIsEmpty()
    {
        IBinaryInput input = new MemoryInput(Bytes);

        Assert.True(input.GetContiguousSpan(5, 1).IsEmpty);
        Assert.True(input.GetContiguousSpan(500, 1).IsEmpty);
    }

    [Fact]
    public void ACopyIsShortOnlyAtTheEnd()
    {
        IBinaryInput input = new MemoryInput(Bytes);
        Span<byte> destination = stackalloc byte[4];

        Assert.Equal(4, input.CopyTo(0, destination));
        Assert.Equal(2, input.CopyTo(3, destination));
        Assert.Equal(0, input.CopyTo(5, destination));
    }

    [Fact]
    public void ItIsSettledFromBirth()
    {
        IBinaryInput input = new MemoryInput(Bytes);

        Assert.True(input.LengthSettled);
        Assert.Equal(5, input.AvailableLength);
    }
}
