using Kaitai;
using Ksyrt.Input;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Streams;

/// <summary>
/// Ksyrt's stream against the official C# runtime's <see cref="KaitaiStream"/> (the
/// KaitaiStruct.Runtime.CSharp package, referenced by the tests only): the same seeded random
/// bytes through both readers, and every value, position and end-of-stream answer must agree.
/// A read Kaitai throws on must be <see cref="ReadStatus.EndOfStream"/> here.
///
/// Package 0.11.0 predates the runtime aligning to a byte inside its byte-oriented reads; the
/// generated code it is used with calls <c>AlignToByte</c> before each such read, so the tests
/// do too.
/// </summary>
public class KsStreamOracleTests
{
    private enum Op
    {
        U1, S1, U2Le, U2Be, U4Le, U4Be, U8Le, U8Be, S2Le, S2Be, S4Le, S4Be, S8Le, S8Be,
        F4Le, F4Be, F8Le, F8Be, BitsBe, BitsLe, Bytes, BytesFull, Term, Window, Align,
    }

    public static TheoryData<int, string> Seeds()
    {
        var seeds = new TheoryData<int, string>();
        for (int seed = 0; seed < 60; seed++)
        {
            seeds.Add(seed, "memory");
            seeds.Add(seed, "split");
            seeds.Add(seed, "split3");
        }

        return seeds;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomReadSequences_AgreeWithKaitaiStream(int seed, string kind)
    {
        var rng = new Random(seed);
        byte[] bytes = RandomBytes(rng, rng.Next(0, 400), alphabet: seed % 3 == 0 ? 3 : 256);
        var ours = new KsStream(Input(kind, bytes));
        var theirs = new KaitaiStream(bytes);

        Compare(ref ours, theirs, bytes, rng, depth: 0, steps: 500);
    }

    [Theory]
    [MemberData(nameof(BitWidths))]
    public void EveryBitWidth_InBothOrders_AgreesWithKaitaiStream(int width, bool bigEndian)
    {
        for (int seed = 0; seed < 8; seed++)
        {
            var rng = new Random(seed * 100 + width);
            byte[] bytes = RandomBytes(rng, rng.Next(0, 40), 256);
            foreach (string kind in new[] { "memory", "split" })
            {
                var ours = new KsStream(Input(kind, bytes));
                var theirs = new KaitaiStream(bytes);
                for (int step = 0; step < 100; step++)
                {
                    // The width under test, with a random lead-in now and then so it starts unaligned.
                    int n = step % 3 == 1 ? rng.Next(1, 8) : width;
                    if (!BitsAgree(ref ours, theirs, n, bigEndian))
                        break;
                }
            }
        }
    }

    public static TheoryData<int, bool> BitWidths()
    {
        var widths = new TheoryData<int, bool>();
        for (int n = 1; n <= 64; n++)
        {
            widths.Add(n, true);
            widths.Add(n, false);
        }

        return widths;
    }

    [Theory]
    [MemberData(nameof(TerminatorCases))]
    public void EveryTerminatorFlagCombination_AgreesWithKaitaiStream(int unit, bool include, bool consume, bool eosError)
    {
        for (int seed = 0; seed < 40; seed++)
        {
            var rng = new Random(seed * 31 + unit);
            byte[] bytes = RandomBytes(rng, rng.Next(0, 80), alphabet: unit == 1 ? 4 : 2);
            byte[] terminator = RandomBytes(rng, unit, alphabet: unit == 1 ? 4 : 2);
            foreach (string kind in new[] { "memory", "split", "split3" })
            {
                var ours = new KsStream(Input(kind, bytes));
                var theirs = new KaitaiStream(bytes);
                for (int step = 0; step < 30; step++)
                {
                    if (!TermAgrees(ref ours, theirs, bytes, terminator, include, consume, eosError))
                        break;
                }
            }
        }
    }

    public static TheoryData<int, bool, bool, bool> TerminatorCases()
    {
        var cases = new TheoryData<int, bool, bool, bool>();
        foreach (int unit in new[] { 1, 2, 4 })
            foreach (bool include in new[] { false, true })
                foreach (bool consume in new[] { false, true })
                    foreach (bool eosError in new[] { false, true })
                        cases.Add(unit, include, consume, eosError);
        return cases;
    }

    private static void Compare(ref KsStream ours, KaitaiStream theirs, byte[] bytes, Random rng, int depth, int steps)
    {
        bool? bitOrder = null;
        for (int step = 0; step < steps; step++)
        {
            var op = (Op)rng.Next(depth > 1 ? (int)Op.Window : (int)Op.Align + 1);
            if (op == Op.Window && depth > 1)
                op = Op.Align;

            if (op is Op.BitsBe or Op.BitsLe)
            {
                // Kaitai never mixes bit orders within a byte: generated code aligns between them.
                bool bigEndian = op == Op.BitsBe;
                if (bitOrder is bool order && order != bigEndian)
                {
                    ours.AlignToByte();
                    theirs.AlignToByte();
                }

                bitOrder = bigEndian;
                if (!BitsAgree(ref ours, theirs, rng.Next(1, 65), bigEndian))
                    return;
                continue;
            }

            if (op == Op.Align)
            {
                ours.AlignToByte();
                theirs.AlignToByte();
                continue;
            }

            if (op == Op.Term)
            {
                byte[] terminator = RandomBytes(rng, rng.Next(3) == 0 ? 2 : 1, 4);
                if (!TermAgrees(ref ours, theirs, bytes, terminator, rng.Next(2) == 0, rng.Next(2) == 0, rng.Next(2) == 0))
                    return;
                continue;
            }

            if (op == Op.Window)
            {
                long size = rng.Next(0, 24);
                theirs.AlignToByte();
                KaitaiStream? theirWindow = Attempt(() => new KaitaiStream(theirs.ReadBytes(size)));
                var status = ours.ReadWindow(size, out var ourWindow);
                if (theirWindow is null)
                {
                    Assert.Equal(ReadStatus.EndOfStream, status);
                    return;
                }

                Assert.Equal(ReadStatus.Done, status);
                Compare(ref ourWindow, theirWindow, bytes, rng, depth + 1, 12);
                AssertSamePlace(ref ours, theirs);
                continue;
            }

            if (!ByteOrientedAgrees(ref ours, theirs, bytes, op, rng))
                return;
        }
    }

    /// <summary>One byte-oriented read through both; false once both have reached the end.</summary>
    private static bool ByteOrientedAgrees(ref KsStream ours, KaitaiStream theirs, byte[] bytes, Op op, Random rng)
    {
        theirs.AlignToByte();
        long count = rng.Next(0, 12);
        ulong? theirBits;
        ReadStatus status;
        ulong ourBits;
        switch (op)
        {
            case Op.U1: theirBits = Attempt(() => (ulong)theirs.ReadU1()); status = ours.ReadU1(out byte u1); ourBits = u1; break;
            case Op.S1: theirBits = Attempt(() => (ulong)theirs.ReadS1()); status = ours.ReadS1(out sbyte s1); ourBits = (ulong)s1; break;
            case Op.U2Le: theirBits = Attempt(() => (ulong)theirs.ReadU2le()); status = ours.ReadU2Le(out ushort u2le); ourBits = u2le; break;
            case Op.U2Be: theirBits = Attempt(() => (ulong)theirs.ReadU2be()); status = ours.ReadU2Be(out ushort u2be); ourBits = u2be; break;
            case Op.U4Le: theirBits = Attempt(() => (ulong)theirs.ReadU4le()); status = ours.ReadU4Le(out uint u4le); ourBits = u4le; break;
            case Op.U4Be: theirBits = Attempt(() => (ulong)theirs.ReadU4be()); status = ours.ReadU4Be(out uint u4be); ourBits = u4be; break;
            case Op.U8Le: theirBits = Attempt(() => theirs.ReadU8le()); status = ours.ReadU8Le(out ourBits); break;
            case Op.U8Be: theirBits = Attempt(() => theirs.ReadU8be()); status = ours.ReadU8Be(out ourBits); break;
            case Op.S2Le: theirBits = Attempt(() => (ulong)theirs.ReadS2le()); status = ours.ReadS2Le(out short s2le); ourBits = (ulong)s2le; break;
            case Op.S2Be: theirBits = Attempt(() => (ulong)theirs.ReadS2be()); status = ours.ReadS2Be(out short s2be); ourBits = (ulong)s2be; break;
            case Op.S4Le: theirBits = Attempt(() => (ulong)theirs.ReadS4le()); status = ours.ReadS4Le(out int s4le); ourBits = (ulong)s4le; break;
            case Op.S4Be: theirBits = Attempt(() => (ulong)theirs.ReadS4be()); status = ours.ReadS4Be(out int s4be); ourBits = (ulong)s4be; break;
            case Op.S8Le: theirBits = Attempt(() => (ulong)theirs.ReadS8le()); status = ours.ReadS8Le(out long s8le); ourBits = (ulong)s8le; break;
            case Op.S8Be: theirBits = Attempt(() => (ulong)theirs.ReadS8be()); status = ours.ReadS8Be(out long s8be); ourBits = (ulong)s8be; break;
            case Op.F4Le: theirBits = Attempt(() => (ulong)BitConverter.SingleToUInt32Bits(theirs.ReadF4le())); status = ours.ReadF4Le(out float f4le); ourBits = BitConverter.SingleToUInt32Bits(f4le); break;
            case Op.F4Be: theirBits = Attempt(() => (ulong)BitConverter.SingleToUInt32Bits(theirs.ReadF4be())); status = ours.ReadF4Be(out float f4be); ourBits = BitConverter.SingleToUInt32Bits(f4be); break;
            case Op.F8Le: theirBits = Attempt(() => BitConverter.DoubleToUInt64Bits(theirs.ReadF8le())); status = ours.ReadF8Le(out double f8le); ourBits = BitConverter.DoubleToUInt64Bits(f8le); break;
            case Op.F8Be: theirBits = Attempt(() => BitConverter.DoubleToUInt64Bits(theirs.ReadF8be())); status = ours.ReadF8Be(out double f8be); ourBits = BitConverter.DoubleToUInt64Bits(f8be); break;
            case Op.Bytes:
            case Op.BytesFull:
            {
                byte[]? theirBytes = Attempt(() => op == Op.Bytes ? theirs.ReadBytes(count) : theirs.ReadBytesFull());
                status = op == Op.Bytes ? ours.ReadBytes(count, out var range) : ours.ReadBytesFull(out range);
                if (theirBytes is null)
                {
                    Assert.Equal(ReadStatus.EndOfStream, status);
                    return false;
                }

                Assert.Equal(ReadStatus.Done, status);
                Assert.Equal(theirBytes, BytesOf(bytes, range));
                AssertSamePlace(ref ours, theirs);
                return true;
            }

            default: throw new ArgumentOutOfRangeException(nameof(op), op, null);
        }

        if (theirBits is null)
        {
            Assert.Equal(ReadStatus.EndOfStream, status);
            return false;
        }

        Assert.Equal(ReadStatus.Done, status);
        Assert.Equal(theirBits.Value, ourBits);
        AssertSamePlace(ref ours, theirs);
        return true;
    }

    private static bool BitsAgree(ref KsStream ours, KaitaiStream theirs, int n, bool bigEndian)
    {
        ulong? theirBits = Attempt(() => bigEndian ? theirs.ReadBitsIntBe(n) : theirs.ReadBitsIntLe(n));
        var status = bigEndian ? ours.ReadBitsIntBe(n, out ulong ourBits) : ours.ReadBitsIntLe(n, out ourBits);
        if (theirBits is null)
        {
            Assert.Equal(ReadStatus.EndOfStream, status);
            return false;
        }

        Assert.Equal(ReadStatus.Done, status);
        Assert.Equal(theirBits.Value, ourBits);
        AssertSamePlace(ref ours, theirs);
        return true;
    }

    private static bool TermAgrees(ref KsStream ours, KaitaiStream theirs, byte[] bytes, byte[] terminator, bool include, bool consume, bool eosError)
    {
        theirs.AlignToByte();
        byte[]? theirBytes = Attempt(() => terminator.Length == 1
            ? theirs.ReadBytesTerm(terminator[0], include, consume, eosError)
            : theirs.ReadBytesTermMulti(terminator, include, consume, eosError));
        var status = terminator.Length == 1
            ? ours.ReadBytesTerm(terminator[0], include, consume, eosError, out var range)
            : ours.ReadBytesTerm(terminator, include, consume, eosError, out range);
        if (theirBytes is null)
        {
            Assert.Equal(ReadStatus.EndOfStream, status);
            return false;
        }

        Assert.Equal(ReadStatus.Done, status);
        Assert.Equal(theirBytes, BytesOf(bytes, range));
        AssertSamePlace(ref ours, theirs);
        return !theirs.IsEof;
    }

    private static void AssertSamePlace(ref KsStream ours, KaitaiStream theirs)
    {
        Assert.Equal(theirs.Pos, ours.Pos);
        Assert.Equal(ReadStatus.Done, ours.IsEof(out bool atEnd));
        Assert.Equal(theirs.IsEof, atEnd);
    }

    private static byte[] BytesOf(byte[] bytes, ByteRange range) => bytes.AsSpan((int)range.Offset, (int)range.Length).ToArray();

    private static T? Attempt<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is EndOfStreamException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    private static ulong? Attempt(Func<ulong> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is EndOfStreamException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    private static IBinaryInput Input(string kind, byte[] bytes)
        => kind == "split3" ? SplitInput.Every(3, bytes) : TestInputs.Create(kind, bytes);

    private static byte[] RandomBytes(Random rng, int length, int alphabet)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
            bytes[i] = (byte)rng.Next(alphabet);
        return bytes;
    }
}
