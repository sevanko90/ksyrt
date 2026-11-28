using Ksyrt.Input;

namespace Ksyrt.Tests.Support;

/// <summary>
/// An input still arriving: it serves a prefix of its bytes, grows when the test says, and
/// settles when the test says - the only input that exercises <see cref="IBinaryInput.LengthSettled"/>.
/// Every other input is settled from birth, so a reader that confuses "nothing more yet" with
/// "nothing more" passes against them all.
/// </summary>
public sealed class GrowingInput : IBinaryInput
{
    private readonly byte[] bytes;
    private int arrived;
    private bool settled;
    private bool settleBehindNextLengthRead;

    /// <summary>An input that will eventually hold <paramref name="bytes"/>, of which
    /// <paramref name="arrived"/> are present now; not settled.</summary>
    public GrowingInput(byte[] bytes, int arrived)
    {
        this.bytes = bytes;
        this.arrived = arrived;
    }

    /// <summary>How many times <see cref="AvailableLength"/> has been read.</summary>
    public int LengthReads { get; private set; }

    /// <inheritdoc/>
    public long AvailableLength
    {
        get
        {
            this.LengthReads++;
            long length = this.arrived;
            if (this.settleBehindNextLengthRead)
            {
                // The race: the old length is handed out, and the rest arrives and settles just
                // after. A reader that reads the flag after the length sees "settled" with a
                // length that is no longer the end.
                this.settleBehindNextLengthRead = false;
                this.arrived = this.bytes.Length;
                this.settled = true;
            }

            return length;
        }
    }

    /// <inheritdoc/>
    public bool LengthSettled => this.settled;

    /// <summary>Makes <paramref name="count"/> more bytes arrive (capped at the total).</summary>
    public void Arrive(int count) => this.arrived = Math.Min(this.bytes.Length, this.arrived + count);

    /// <summary>Makes every byte arrive and settles the input.</summary>
    public void ArriveAllAndSettle()
    {
        this.arrived = this.bytes.Length;
        this.settled = true;
    }

    /// <summary>Settles the input at what has arrived so far - a download cut short.</summary>
    public void SettleHere() => this.settled = true;

    /// <summary>Arranges that the next <see cref="AvailableLength"/> read returns the current length,
    /// and that every byte then arrives and the input settles - deterministically reproducing an
    /// input settling between a reader's two length reads.</summary>
    public void SettleBehindTheNextLengthRead() => this.settleBehindNextLengthRead = true;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (offset >= this.arrived)
            return ReadOnlySpan<byte>.Empty;

        int start = (int)offset;
        return this.bytes.AsSpan(start, Math.Min(maxLength, this.arrived - start));
    }

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination)
    {
        var run = this.GetContiguousSpan(offset, destination.Length);
        run.CopyTo(destination);
        return run.Length;
    }
}
