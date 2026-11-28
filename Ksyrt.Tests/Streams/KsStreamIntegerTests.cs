using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Streams;

public class KsStreamIntegerTests
{
    private static readonly byte[] Bytes = [0x81, 0x02, 0x83, 0x04, 0x85, 0x06, 0x87, 0x08, 0xFF];

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void OneByteNumbers(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, Bytes));

        Assert.Equal(ReadStatus.Done, io.ReadU1(out byte u1));
        Assert.Equal(ReadStatus.Done, io.ReadS1(out sbyte s1));
        Assert.Equal(0x81, u1);
        Assert.Equal(2, s1);
        io.Seek(0);
        io.ReadS1(out s1);
        Assert.Equal(unchecked((sbyte)0x81), s1);
        Assert.Equal(1, io.Pos);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void UnsignedInBothEndiannesses(string kind)
    {
        var input = TestInputs.Create(kind, Bytes);

        Assert.Equal(0x0281UL, Read(input, (ref KsStream io, out ulong v) => { var s = io.ReadU2Le(out ushort x); v = x; return s; }));
        Assert.Equal(0x8102UL, Read(input, (ref KsStream io, out ulong v) => { var s = io.ReadU2Be(out ushort x); v = x; return s; }));
        Assert.Equal(0x04830281UL, Read(input, (ref KsStream io, out ulong v) => { var s = io.ReadU4Le(out uint x); v = x; return s; }));
        Assert.Equal(0x81028304UL, Read(input, (ref KsStream io, out ulong v) => { var s = io.ReadU4Be(out uint x); v = x; return s; }));
        Assert.Equal(0x0887068504830281UL, Read(input, (ref KsStream io, out ulong v) => io.ReadU8Le(out v)));
        Assert.Equal(0x8102830485068708UL, Read(input, (ref KsStream io, out ulong v) => io.ReadU8Be(out v)));
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void SignedInBothEndiannesses(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, [0xFE, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]));

        io.ReadS2Le(out short s2le);
        io.Seek(0);
        io.ReadS2Be(out short s2be);
        io.Seek(0);
        io.ReadS4Le(out int s4le);
        io.Seek(0);
        io.ReadS4Be(out int s4be);
        io.Seek(0);
        io.ReadS8Le(out long s8le);
        io.Seek(0);
        io.ReadS8Be(out long s8be);

        Assert.Equal(-2, s2le);
        Assert.Equal(-257, s2be);
        Assert.Equal(-2, s4le);
        Assert.Equal(-16777217, s4be);
        Assert.Equal(-2L, s8le);
        Assert.Equal(-72057594037927937L, s8be);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void FloatsInBothEndiannesses(string kind)
    {
        // 1.5f is 3FC00000; 1.5 is 3FF8000000000000.
        var io = new KsStream(TestInputs.Create(kind, [0x3F, 0xC0, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x3F]));
        io.ReadF4Be(out float f4be);
        io.ReadF4Le(out float f4le);
        Assert.Equal(1.5f, f4be);
        Assert.Equal(1.5f, f4le);

        var io8 = new KsStream(TestInputs.Create(kind, [0x3F, 0xF8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF8, 0x3F]));
        io8.ReadF8Be(out double f8be);
        io8.ReadF8Le(out double f8le);
        Assert.Equal(1.5, f8be);
        Assert.Equal(1.5, f8le);
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void ANumberPastTheEnd_IsEndOfStream_AndMovesNothing(string kind)
    {
        var io = new KsStream(TestInputs.Create(kind, Bytes));
        io.Seek(6);

        Assert.Equal(ReadStatus.EndOfStream, io.ReadU4Le(out uint u4));
        Assert.Equal(0u, u4);
        Assert.Equal(6, io.Pos);
        Assert.Equal(ReadStatus.Done, io.ReadU2Be(out ushort u2));
        Assert.Equal(0x8708, u2);
    }

    [Fact]
    public void CopyingAStream_ForksAnIndependentCursor()
    {
        var io = new KsStream(TestInputs.Create("memory", Bytes));
        io.ReadU1(out _);
        var fork = io;

        fork.ReadU4Le(out _);

        Assert.Equal(1, io.Pos);
        Assert.Equal(5, fork.Pos);
    }

    private delegate ReadStatus Reader(ref KsStream io, out ulong number);

    private static ulong Read(Ksyrt.Input.IBinaryInput input, Reader read)
    {
        var io = new KsStream(input);
        Assert.Equal(ReadStatus.Done, read(ref io, out ulong number));
        return number;
    }
}
