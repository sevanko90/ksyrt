using System;

namespace Ksyrt.Streams;

// `bytes` and `str` reads: a fixed size, size-eos, and a terminator, ported from KaitaiStream's
// ReadBytes, ReadBytesFull, ReadBytesTerm and ReadBytesTermMulti (MIT; see
// THIRD-PARTY-NOTICES.txt). Each returns a ByteRange, never the bytes: Kaitai's runtime copies
// every read into a new array, which here is left to whoever wants the value.
public partial struct KsStream
{
    /// <summary>The longest terminator <see cref="ReadBytesTerm(ReadOnlySpan{byte}, bool, bool, bool, out ByteRange)"/>
    /// takes: a unit is compared through a stack buffer when the input splits it.</summary>
    public const int MaxTerminatorLength = 64;

    /// <summary>
    /// Reads <paramref name="count"/> bytes (<c>size:</c>), aligning to a byte first, and returns
    /// where they are. The bytes are checked to have arrived but are not read, so a range of any
    /// size costs the same. Throws for a negative count.
    /// </summary>
    public ReadStatus ReadBytes(long count, out ByteRange range)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var status = this.Reach(this.position, count);
        if (status != ReadStatus.Done)
        {
            range = default;
            return status;
        }

        range = new ByteRange(this.position, count);
        this.MoveAligned(this.position + count);
        return ReadStatus.Done;
    }

    /// <summary>
    /// Reads everything to the end of the window (<c>size-eos: true</c>), aligning to a byte
    /// first. Over a whole input still arriving this is <see cref="ReadStatus.Incomplete"/>
    /// until the input settles: the end is not known before then, and an answer given early
    /// would be frozen short.
    /// </summary>
    public ReadStatus ReadBytesFull(out ByteRange range)
    {
        long count;
        if (this.IsBounded)
        {
            count = this.end - this.position;
        }
        else
        {
            bool settled = this.input.LengthSettled;
            long available = this.input.AvailableLength;
            if (!settled)
            {
                range = default;
                return ReadStatus.Incomplete;
            }

            count = available - this.position;
        }

        if (count < 0)
        {
            range = default;
            return ReadStatus.EndOfStream;
        }

        return this.ReadBytes(count, out range);
    }

    /// <summary>
    /// Reads up to a <paramref name="terminator"/> byte (<c>terminator:</c>), aligning to a byte
    /// first, with Kaitai's flags: <paramref name="include"/> puts the terminator in the range,
    /// <paramref name="consume"/> moves past it (otherwise the next read starts at it), and
    /// <paramref name="eosError"/> makes reaching the end without finding it
    /// <see cref="ReadStatus.EndOfStream"/> - without it, the range runs to the end. The scan
    /// reads the input a contiguous span at a time; reaching what has arrived of an input still
    /// arriving is <see cref="ReadStatus.Incomplete"/>, never a terminator "not found".
    /// </summary>
    public ReadStatus ReadBytesTerm(byte terminator, bool include, bool consume, bool eosError, out ByteRange range)
    {
        long scan = this.position;
        while (true)
        {
            bool settled = this.input.LengthSettled;
            long available = this.input.AvailableLength;
            long limit = Math.Min(this.end, available);

            if (scan < limit)
            {
                var chunk = this.input.GetContiguousSpan(scan, ChunkLength(limit - scan));
                if (chunk.IsEmpty)
                    return this.NotArrived(out range);

                if (!Budgets.KsBudget.TrySpendBytes(chunk.Length))
                {
                    range = default;
                    return ReadStatus.Pending;
                }

                int found = chunk.IndexOf(terminator);
                if (found >= 0)
                    return this.Terminated(scan + found, 1, include, consume, out range);

                scan += chunk.Length;
                continue;
            }

            // The end is final once the window's end has arrived or the input has settled.
            if (!settled && available < this.end)
                return this.NotArrived(out range);

            return this.Unterminated(scan, eosError, out range);
        }
    }

    /// <summary>
    /// Reads up to a multi-byte <paramref name="terminator"/>, as
    /// <see cref="ReadBytesTerm(byte, bool, bool, bool, out ByteRange)"/> does for one byte, with
    /// Kaitai's rule for a multi-byte one: the input is compared a whole unit of the
    /// terminator's length at a time from the start, so a match straddling two units is not a
    /// match (a UTF-16 <c>strz</c> stops only at an aligned <c>00 00</c>). Reaching the end with
    /// fewer than a unit's bytes left, and no <paramref name="eosError"/>, includes those bytes.
    /// </summary>
    public ReadStatus ReadBytesTerm(ReadOnlySpan<byte> terminator, bool include, bool consume, bool eosError, out ByteRange range)
    {
        int unit = terminator.Length;
        if (unit == 1)
            return this.ReadBytesTerm(terminator[0], include, consume, eosError, out range);

        ArgumentOutOfRangeException.ThrowIfZero(unit, nameof(terminator));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unit, MaxTerminatorLength, nameof(terminator));

        Span<byte> straddling = stackalloc byte[MaxTerminatorLength];
        long scan = this.position;
        while (true)
        {
            bool settled = this.input.LengthSettled;
            long available = this.input.AvailableLength;
            long limit = Math.Min(this.end, available);

            if (limit - scan >= unit)
            {
                var chunk = this.input.GetContiguousSpan(scan, ChunkLength(limit - scan));
                if (chunk.IsEmpty)
                    return this.NotArrived(out range);

                if (!Budgets.KsBudget.TrySpendBytes(chunk.Length))
                {
                    range = default;
                    return ReadStatus.Pending;
                }

                int whole = chunk.Length - chunk.Length % unit;
                if (whole == 0)
                {
                    // The input splits this unit: gather it to compare.
                    var gathered = straddling[..unit];
                    if (this.input.CopyTo(scan, gathered) < unit)
                        return this.NotArrived(out range);
                    if (gathered.SequenceEqual(terminator))
                        return this.Terminated(scan, unit, include, consume, out range);

                    scan += unit;
                    continue;
                }

                for (int at = 0; at < whole; at += unit)
                {
                    if (chunk.Slice(at, unit).SequenceEqual(terminator))
                        return this.Terminated(scan + at, unit, include, consume, out range);
                }

                scan += whole;
                continue;
            }

            // Fewer than a unit's bytes before the limit: the end, unless more may arrive.
            if (!settled && available < this.end)
                return this.NotArrived(out range);

            return this.Unterminated(Math.Max(scan, limit), eosError, out range);
        }
    }

    /// <summary>
    /// Reads a <c>strz</c> in <paramref name="encoding"/>: bytes up to its zero terminator - one
    /// zero byte, or a whole aligned unit of 2 (UTF-16) or 4 (UTF-32) - with the same flags as
    /// <see cref="ReadBytesTerm(byte, bool, bool, bool, out ByteRange)"/>. Kaitai's defaults are
    /// <c>include: false</c>, <c>consume: true</c>, <c>eos-error: true</c>. Returns the range;
    /// <see cref="KsEncoding.Decode"/> makes the string when it is wanted.
    /// </summary>
    public ReadStatus ReadStrz(KsEncoding encoding, bool include, bool consume, bool eosError, out ByteRange range)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return this.ReadBytesTerm(encoding.Terminator, include, consume, eosError, out range);
    }

    /// <summary>The span length to ask for when <paramref name="remaining"/> bytes are left to
    /// scan.</summary>
    private static int ChunkLength(long remaining) => (int)Math.Min(remaining, int.MaxValue);

    /// <summary>The result of a terminator of <paramref name="unit"/> bytes found at
    /// <paramref name="at"/>, applying the include and consume flags.</summary>
    private ReadStatus Terminated(long at, int unit, bool include, bool consume, out ByteRange range)
    {
        range = new ByteRange(this.position, at - this.position + (include ? unit : 0));
        this.MoveAligned(consume ? at + unit : at);
        return ReadStatus.Done;
    }

    /// <summary>The result of reaching the final end at <paramref name="stop"/> with no
    /// terminator: an error with eos-error, otherwise everything up to the end.</summary>
    private ReadStatus Unterminated(long stop, bool eosError, out ByteRange range)
    {
        if (eosError)
        {
            range = default;
            return ReadStatus.EndOfStream;
        }

        range = new ByteRange(this.position, Math.Max(0, stop - this.position));
        this.MoveAligned(Math.Max(stop, this.position));
        return ReadStatus.Done;
    }

    /// <summary>The result of a scan that reached what has arrived of an unsettled input.</summary>
    private readonly ReadStatus NotArrived(out ByteRange range)
    {
        range = default;
        return ReadStatus.Incomplete;
    }
}
