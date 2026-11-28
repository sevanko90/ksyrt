using Ksyrt.Input;

namespace Ksyrt.Tests.Support;

/// <summary>
/// An input that records what is read from it: every range handed out by
/// <see cref="GetContiguousSpan"/> or <see cref="CopyTo"/>, and how many bytes that is in all.
/// What a laziness test asserts on - a read that does not need a byte must not touch it.
/// </summary>
public sealed class CountingInput : IBinaryInput
{
    private readonly IBinaryInput inner;
    private readonly List<(long Offset, long Length)> reads = [];

    /// <summary>A counting wrapper around <paramref name="inner"/>.</summary>
    public CountingInput(IBinaryInput inner) => this.inner = inner;

    /// <summary>Every range read so far, in order.</summary>
    public IReadOnlyList<(long Offset, long Length)> Reads => this.reads;

    /// <summary>The total number of bytes read, counting a byte read twice twice.</summary>
    public long BytesRead => this.reads.Sum(read => read.Length);

    /// <summary>How many different bytes were read: a byte read twice counts once.</summary>
    public long DistinctBytesRead
    {
        get
        {
            long total = 0;
            long reachedEnd = long.MinValue;
            foreach (var (offset, length) in this.reads.OrderBy(read => read.Offset).ThenByDescending(read => read.Length))
            {
                var start = Math.Max(offset, reachedEnd);
                if (offset + length > start)
                {
                    total += offset + length - start;
                    reachedEnd = offset + length;
                }
            }

            return total;
        }
    }

    /// <summary>Whether any byte of [<paramref name="offset"/>, <paramref name="offset"/> + <paramref name="length"/>) was read.</summary>
    public bool Touched(long offset, long length) => this.reads.Any(read => read.Offset < offset + length && offset < read.Offset + read.Length);

    /// <summary>Forgets what was read.</summary>
    public void Reset() => this.reads.Clear();

    /// <inheritdoc/>
    public long AvailableLength => this.inner.AvailableLength;

    /// <inheritdoc/>
    public bool LengthSettled => this.inner.LengthSettled;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        var span = this.inner.GetContiguousSpan(offset, maxLength);
        if (span.Length > 0)
        {
            this.reads.Add((offset, span.Length));
        }

        return span;
    }

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination)
    {
        var copied = this.inner.CopyTo(offset, destination);
        if (copied > 0)
        {
            this.reads.Add((offset, copied));
        }

        return copied;
    }
}
