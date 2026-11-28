using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Streams;

public class KsStreamBitTests
{
    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void BigEndianBits_TakeTheHighBitsFirst(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, [0b1010_1100, 0b0111_0001]));

        Assert.Equal(ReadStatus.Done, io.ReadBitsIntBe(3, out ulong first));
        Assert.Equal(0b101UL, first);
        Assert.Equal(5, io.PendingBitCount);
        Assert.Equal(1, io.Pos);

        // Spanning the byte boundary: the five pending bits, then three of the next byte.
        io.ReadBitsIntBe(8, out ulong spanning);
        Assert.Equal(0b01100_011UL, spanning);
        io.ReadBitsIntBe(5, out ulong rest);
        Assert.Equal(0b10001UL, rest);
        Assert.Equal(0, io.PendingBitCount);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void LittleEndianBits_TakeTheLowBitsFirst(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, [0b1010_1100, 0b0111_0001]));

        io.ReadBitsIntLe(3, out ulong first);
        Assert.Equal(0b100UL, first);

        // The five pending high bits of the first byte are the low bits; three of the next follow.
        io.ReadBitsIntLe(8, out ulong spanning);
        Assert.Equal(0b001_10101UL, spanning);
        io.ReadBitsIntLe(5, out ulong rest);
        Assert.Equal(0b01110UL, rest);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void SixtyFourBits_InBothOrders(string kind)
    {
        byte[] bytes = [0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF, 0xFF];
        var be = new KsStream(TestInputs.Create(kind, bytes));
        var le = new KsStream(TestInputs.Create(kind, bytes));

        be.ReadBitsIntBe(64, out ulong beBits);
        le.ReadBitsIntLe(64, out ulong leBits);

        Assert.Equal(0x0123456789ABCDEFUL, beBits);
        Assert.Equal(0xEFCDAB8967452301UL, leBits);

        // And unaligned: 4 bits, then 64 across nine bytes.
        var beOff = new KsStream(TestInputs.Create(kind, bytes));
        beOff.ReadBitsIntBe(4, out _);
        beOff.ReadBitsIntBe(64, out ulong beShifted);
        Assert.Equal(0x123456789ABCDEFFUL, beShifted);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void AByteRead_AlignsAndDropsThePendingBits(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, [0xF0, 0x12, 0x34, 0b1000_0000]));

        io.ReadBitsIntBe(4, out _);
        Assert.Equal(ReadStatus.Done, io.ReadU2Be(out ushort u2));

        // The low nibble of 0xF0 is gone: the u2 is the next two whole bytes.
        Assert.Equal(0x1234, u2);
        Assert.Equal(0, io.PendingBitCount);
        io.ReadBitsIntBe(1, out ulong bit);
        Assert.Equal(1UL, bit);
    }

    [Fact]
    public void PendingBits_CountAsDataForEndOfStream()
    {
        var io = new KsStream(TestInputs.Create("memory", [0xFF]));

        io.ReadBitsIntBe(3, out _);
        Assert.Equal(ReadStatus.Done, io.IsEof(out bool atEnd));
        Assert.False(atEnd);

        io.ReadBitsIntBe(5, out _);
        io.IsEof(out atEnd);
        Assert.True(atEnd);
    }

    [Fact]
    public void BitsPastTheEnd_AreEndOfStream_AndKeepThePendingBits()
    {
        var io = new KsStream(TestInputs.Create("memory", [0b1100_0000]));
        io.ReadBitsIntBe(2, out _);

        Assert.Equal(ReadStatus.EndOfStream, io.ReadBitsIntBe(7, out _));
        Assert.Equal(6, io.PendingBitCount);
        Assert.Equal(ReadStatus.Done, io.ReadBitsIntBe(6, out ulong rest));
        Assert.Equal(0UL, rest);
    }

    [Fact]
    public void ZeroBits_ReadNothing()
    {
        var io = new KsStream(TestInputs.Create("memory", []));

        Assert.Equal(ReadStatus.Done, io.ReadBitsIntBe(0, out ulong none));
        Assert.Equal(0UL, none);
        Assert.Throws<ArgumentOutOfRangeException>(() => io.ReadBitsIntLe(65, out _));
    }
}
