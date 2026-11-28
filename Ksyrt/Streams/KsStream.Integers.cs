using System;
using System.Buffers.Binary;

namespace Ksyrt.Streams;

// Byte-aligned numbers: u1-u8, s1-s8, f4, f8. Each aligns to a byte first (dropping pending
// bits) and reads from a contiguous span, through a stackalloc buffer when the input splits it.
public partial struct KsStream
{
    /// <summary>Reads Kaitai's <c>u1</c>, aligning to a byte first.</summary>
    public ReadStatus ReadU1(out byte u1)
    {
        var status = this.ReadAligned(1, bigEndian: false, out ulong raw);
        u1 = (byte)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>s1</c>, aligning to a byte first.</summary>
    public ReadStatus ReadS1(out sbyte s1)
    {
        var status = this.ReadAligned(1, bigEndian: false, out ulong raw);
        s1 = (sbyte)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>u2le</c>, aligning to a byte first.</summary>
    public ReadStatus ReadU2Le(out ushort u2)
    {
        var status = this.ReadAligned(2, bigEndian: false, out ulong raw);
        u2 = (ushort)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>u2be</c>, aligning to a byte first.</summary>
    public ReadStatus ReadU2Be(out ushort u2)
    {
        var status = this.ReadAligned(2, bigEndian: true, out ulong raw);
        u2 = (ushort)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>u4le</c>, aligning to a byte first.</summary>
    public ReadStatus ReadU4Le(out uint u4)
    {
        var status = this.ReadAligned(4, bigEndian: false, out ulong raw);
        u4 = (uint)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>u4be</c>, aligning to a byte first.</summary>
    public ReadStatus ReadU4Be(out uint u4)
    {
        var status = this.ReadAligned(4, bigEndian: true, out ulong raw);
        u4 = (uint)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>u8le</c>, aligning to a byte first.</summary>
    public ReadStatus ReadU8Le(out ulong u8) => this.ReadAligned(8, bigEndian: false, out u8);

    /// <summary>Reads Kaitai's <c>u8be</c>, aligning to a byte first.</summary>
    public ReadStatus ReadU8Be(out ulong u8) => this.ReadAligned(8, bigEndian: true, out u8);

    /// <summary>Reads Kaitai's <c>s2le</c>, aligning to a byte first.</summary>
    public ReadStatus ReadS2Le(out short s2)
    {
        var status = this.ReadAligned(2, bigEndian: false, out ulong raw);
        s2 = (short)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>s2be</c>, aligning to a byte first.</summary>
    public ReadStatus ReadS2Be(out short s2)
    {
        var status = this.ReadAligned(2, bigEndian: true, out ulong raw);
        s2 = (short)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>s4le</c>, aligning to a byte first.</summary>
    public ReadStatus ReadS4Le(out int s4)
    {
        var status = this.ReadAligned(4, bigEndian: false, out ulong raw);
        s4 = (int)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>s4be</c>, aligning to a byte first.</summary>
    public ReadStatus ReadS4Be(out int s4)
    {
        var status = this.ReadAligned(4, bigEndian: true, out ulong raw);
        s4 = (int)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>s8le</c>, aligning to a byte first.</summary>
    public ReadStatus ReadS8Le(out long s8)
    {
        var status = this.ReadAligned(8, bigEndian: false, out ulong raw);
        s8 = (long)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>s8be</c>, aligning to a byte first.</summary>
    public ReadStatus ReadS8Be(out long s8)
    {
        var status = this.ReadAligned(8, bigEndian: true, out ulong raw);
        s8 = (long)raw;
        return status;
    }

    /// <summary>Reads Kaitai's <c>f4le</c> (IEEE 754 single), aligning to a byte first.</summary>
    public ReadStatus ReadF4Le(out float f4)
    {
        var status = this.ReadAligned(4, bigEndian: false, out ulong raw);
        f4 = BitConverter.UInt32BitsToSingle((uint)raw);
        return status;
    }

    /// <summary>Reads Kaitai's <c>f4be</c> (IEEE 754 single), aligning to a byte first.</summary>
    public ReadStatus ReadF4Be(out float f4)
    {
        var status = this.ReadAligned(4, bigEndian: true, out ulong raw);
        f4 = BitConverter.UInt32BitsToSingle((uint)raw);
        return status;
    }

    /// <summary>Reads Kaitai's <c>f8le</c> (IEEE 754 double), aligning to a byte first.</summary>
    public ReadStatus ReadF8Le(out double f8)
    {
        var status = this.ReadAligned(8, bigEndian: false, out ulong raw);
        f8 = BitConverter.UInt64BitsToDouble(raw);
        return status;
    }

    /// <summary>Reads Kaitai's <c>f8be</c> (IEEE 754 double), aligning to a byte first.</summary>
    public ReadStatus ReadF8Be(out double f8)
    {
        var status = this.ReadAligned(8, bigEndian: true, out ulong raw);
        f8 = BitConverter.UInt64BitsToDouble(raw);
        return status;
    }

    /// <summary>The one read under every number: <paramref name="width"/> (1, 2, 4 or 8) bytes at
    /// the byte position, zero-extended into <paramref name="raw"/>, then aligned past them.</summary>
    private ReadStatus ReadAligned(int width, bool bigEndian, out ulong raw)
    {
        Span<byte> scratch = stackalloc byte[8];
        var status = this.Fetch(this.position, width, scratch, out var run);
        if (status != ReadStatus.Done)
        {
            raw = 0;
            return status;
        }

        raw = width switch
        {
            1 => run[0],
            2 => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(run) : BinaryPrimitives.ReadUInt16LittleEndian(run),
            4 => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(run) : BinaryPrimitives.ReadUInt32LittleEndian(run),
            _ => bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(run) : BinaryPrimitives.ReadUInt64LittleEndian(run),
        };
        this.MoveAligned(this.position + width);
        return ReadStatus.Done;
    }
}
