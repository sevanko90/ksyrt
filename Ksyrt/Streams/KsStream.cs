using System;
using Ksyrt.Input;

namespace Ksyrt.Streams;

/// <summary>
/// Kaitai's <c>_io</c>: a window <c>[start, end)</c> on an <see cref="IBinaryInput"/> and a
/// cursor in it - a byte position plus the bit-reading state (pending bits of a byte already
/// consumed). The reading rules are those of Kaitai's C# runtime <c>KaitaiStream</c>, ported to
/// spans; see THIRD-PARTY-NOTICES.txt.
///
/// <para><b>Why a mutable struct.</b> A lazy object graph reads out of order, from a UI thread
/// and a background thread at once, so the cursor cannot be shared state the way
/// <c>KaitaiStream</c>'s is. As a value, the cursor belongs to whoever holds the copy: copying a
/// stream forks an independent cursor at the same place, for the price of the struct, and two
/// threads reading "the same" stream are reading two copies. Reads mutate the copy they are
/// called on, as Kaitai's sequential reads expect, rather than returning a new stream with every
/// value, which would double the size of every result. The cost is the usual one of a mutable
/// struct: hold it in a local or a non-<c>readonly</c> field, because a read through a
/// <c>readonly</c> field or an <c>in</c> parameter acts on a hidden defensive copy and its
/// advance is lost.</para>
///
/// <para><b>Results, not exceptions.</b> Every read returns a <see cref="ReadStatus"/>. Running
/// out of bytes is <see cref="ReadStatus.EndOfStream"/> when it is final - past the window, or
/// past an input that has settled - and <see cref="ReadStatus.Incomplete"/> when the input is
/// still arriving. A read that is not <see cref="ReadStatus.Done"/> changes nothing, so the host
/// can read again after its input grows. Only a caller's mistake throws (a negative size, an
/// unsupported bit width).</para>
///
/// <para><b>Sub-windows are free.</b> <see cref="Window"/> and <see cref="ReadWindow"/> make a
/// stream over a range of the same input; nothing is copied, and reads under it can never pass
/// its end. <c>default(KsStream)</c> has no input and must not be read.</para>
/// </summary>
public partial struct KsStream
{
    /// <summary>The window end of a stream over a whole input, whose end is wherever the input's
    /// turns out to be.</summary>
    private const long ToEndOfInput = long.MaxValue;

    private readonly IBinaryInput input;
    private readonly long start;
    private readonly long end;
    private long position;
    private ulong bits;
    private int bitsLeft;

    /// <summary>A stream over the whole of <paramref name="input"/>, at its start. Its end is the
    /// input's, which for an input still arriving is not known until it settles.</summary>
    public KsStream(IBinaryInput input)
        : this(input, 0, ToEndOfInput)
    {
        ArgumentNullException.ThrowIfNull(input);
    }

    /// <summary>
    /// A stream over <paramref name="input"/> from <paramref name="start"/> to its end, at its
    /// start: a format that begins part-way into the input, with <see cref="Pos"/> counted from
    /// there. Its end is the input's, which for an input still arriving is not known until it
    /// settles.
    /// </summary>
    /// <param name="input">The input to read.</param>
    /// <param name="start">Where the window starts, from the start of the input; never negative.</param>
    public KsStream(IBinaryInput input, long start)
        : this(input, start, ToEndOfInput)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
    }

    private KsStream(IBinaryInput input, long start, long end)
    {
        this.input = input;
        this.start = start;
        this.end = end;
        this.position = start;
        this.bits = 0;
        this.bitsLeft = 0;
    }

    /// <summary>The input this stream reads.</summary>
    public readonly IBinaryInput Input => this.input;

    /// <summary>Where the window starts, from the start of the input.</summary>
    public readonly long Start => this.start;

    /// <summary>True for a sub-window of a known size; false for a stream over a whole input,
    /// whose size is the input's.</summary>
    public readonly bool IsBounded => this.end != ToEndOfInput;

    /// <summary>Kaitai's <c>_io.pos</c>: the byte position relative to the window's start. Pending
    /// bits are of the byte before it, which has already been consumed.</summary>
    public readonly long Pos => this.position - this.start;

    /// <summary>The byte position from the start of the input - <see cref="Pos"/> plus
    /// <see cref="Start"/>. What a host draws a range at.</summary>
    public readonly long Offset => this.position;

    /// <summary>How many bits of the last byte consumed are still unread by a bit read (0..7).
    /// A byte-oriented read drops them.</summary>
    public readonly int PendingBitCount => this.bitsLeft;

    /// <summary>
    /// Kaitai's <c>_io.size</c>: the window's size. Known at once for a sub-window; for a stream
    /// over a whole input, <see cref="ReadStatus.Incomplete"/> until the input settles, because
    /// the size is not known before then.
    /// </summary>
    public readonly ReadStatus Size(out long size)
    {
        if (this.IsBounded)
        {
            size = this.end - this.start;
            return ReadStatus.Done;
        }

        bool settled = this.input.LengthSettled;
        long available = this.input.AvailableLength;
        if (!settled)
        {
            size = 0;
            return ReadStatus.Incomplete;
        }

        size = Math.Max(0, available - this.start);
        return ReadStatus.Done;
    }

    /// <summary>
    /// Kaitai's <c>_io.eof</c>: whether the cursor is at the end, with pending bits counting as
    /// data still to read. <see cref="ReadStatus.Incomplete"/> when the cursor has reached what
    /// has arrived of an input that has not settled, since more may follow.
    /// </summary>
    public readonly ReadStatus IsEof(out bool atEnd)
    {
        if (this.bitsLeft > 0)
        {
            atEnd = false;
            return ReadStatus.Done;
        }

        if (this.position >= this.end)
        {
            atEnd = true;
            return ReadStatus.Done;
        }

        bool settled = this.input.LengthSettled;
        long available = this.input.AvailableLength;
        if (this.position < available)
        {
            atEnd = false;
            return ReadStatus.Done;
        }

        atEnd = settled;
        return settled ? ReadStatus.Done : ReadStatus.Incomplete;
    }

    /// <summary>
    /// Kaitai's <c>_io.seek</c>: moves the cursor to <paramref name="pos"/>, relative to the
    /// window's start, dropping pending bits. A position past the end is allowed; reads there come
    /// back <see cref="ReadStatus.EndOfStream"/> or <see cref="ReadStatus.Incomplete"/>.
    /// </summary>
    public void Seek(long pos)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pos);
        this.position = this.start + pos;
        this.AlignToByte();
    }

    /// <summary>Kaitai's <c>align_to_byte</c>: drops the pending bits of a partly read byte, so
    /// the next read starts at <see cref="Pos"/>. Every byte-oriented read does this first.</summary>
    public void AlignToByte()
    {
        this.bits = 0;
        this.bitsLeft = 0;
    }

    /// <summary>
    /// A stream over <paramref name="range"/> of the same input, at its start, bounded so that
    /// nothing read under it passes the range's end. Nothing is copied or read. Throws if the
    /// range does not lie within this stream's window - a range this stream returned always
    /// does.
    /// </summary>
    public readonly KsStream Window(ByteRange range)
    {
        if (range.Offset < this.start || range.Length < 0 || range.Length > this.end - range.Offset)
            throw new ArgumentOutOfRangeException(nameof(range), range, "The range is not within this stream's window.");

        return new KsStream(this.input, range.Offset, range.End);
    }

    /// <summary>
    /// What a sized attribute's substream is: reads <paramref name="size"/> bytes as
    /// <see cref="ReadBytes"/> does - moving past them, once they have arrived - and returns a
    /// <see cref="Window"/> over them. The bytes are only checked to be present, never read.
    /// </summary>
    public ReadStatus ReadWindow(long size, out KsStream window)
    {
        var status = this.ReadBytes(size, out var range);
        window = status == ReadStatus.Done ? this.Window(range) : default;
        return status;
    }

    /// <summary>
    /// Whether <paramref name="count"/> bytes from <paramref name="offset"/> (from the start of
    /// the input) could be read, without reading them or moving the cursor: <see cref="ReadStatus.Done"/>
    /// when they have arrived inside the window, <see cref="ReadStatus.EndOfStream"/> past the
    /// window or the end of a settled input, <see cref="ReadStatus.Incomplete"/> past what has
    /// arrived of an input still arriving. What placing an attribute asks of its bytes: that they
    /// are there, never what they say.
    /// </summary>
    /// <param name="offset">Where the bytes would start, from the start of the input.</param>
    /// <param name="count">How many bytes; never negative.</param>
    public readonly ReadStatus CanRead(long offset, long count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return offset < this.start ? ReadStatus.EndOfStream : this.Reach(offset, count);
    }

    /// <summary>
    /// Whether <paramref name="count"/> bytes from <paramref name="offset"/> can be read: final
    /// end of stream past the window or a settled input, incomplete past an input still arriving.
    /// Reads <see cref="IBinaryInput.LengthSettled"/> before <see cref="IBinaryInput.AvailableLength"/>.
    /// </summary>
    private readonly ReadStatus Reach(long offset, long count)
    {
        if (count > this.end - offset)
            return ReadStatus.EndOfStream;

        bool settled = this.input.LengthSettled;
        long available = this.input.AvailableLength;
        if (count <= available - offset)
            return ReadStatus.Done;

        return settled ? ReadStatus.EndOfStream : ReadStatus.Incomplete;
    }

    /// <summary>
    /// The <paramref name="count"/> bytes at <paramref name="offset"/>: zero-copy from the input
    /// when they are contiguous there, otherwise gathered into <paramref name="scratch"/>. Changes
    /// nothing; the caller commits the advance.
    /// </summary>
    private readonly ReadStatus Fetch(long offset, int count, Span<byte> scratch, out ReadOnlySpan<byte> run)
    {
        if (!Budgets.KsBudget.TrySpendBytes(count))
        {
            run = default;
            return ReadStatus.Pending;
        }

        if (count <= this.end - offset)
        {
            // The fast path: bytes served whole have arrived, so there is no length to ask about.
            run = this.input.GetContiguousSpan(offset, count);
            if (run.Length == count)
                return ReadStatus.Done;
        }

        var status = this.Reach(offset, count);
        if (status != ReadStatus.Done)
        {
            run = default;
            return status;
        }

        var gathered = scratch[..count];
        if (this.input.CopyTo(offset, gathered) < count)
        {
            // The input said the bytes were there and then did not serve them: treat them as not
            // yet arrived rather than read garbage.
            run = default;
            return ReadStatus.Incomplete;
        }

        run = gathered;
        return ReadStatus.Done;
    }

    /// <summary>Moves past a byte-oriented read ending at <paramref name="newPosition"/>, dropping
    /// pending bits as every byte-oriented read does.</summary>
    private void MoveAligned(long newPosition)
    {
        this.position = newPosition;
        this.bits = 0;
        this.bitsLeft = 0;
    }
}
