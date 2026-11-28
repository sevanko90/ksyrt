using Ksyrt.Input;

namespace Ksyrt.Tests.Support;

/// <summary>
/// An input of any length that is never held in memory: a few islands of real bytes at chosen
/// offsets in a sea of one repeated filler byte, served as spans over small buffers. A 4 GB input
/// costs a few kilobytes, so a laziness test can ask what a read of "a huge file" touches.
/// </summary>
public sealed class SyntheticInput : IBinaryInput
{
    private const int FillerLength = 1 << 16;

    private static readonly byte[] Filler = Enumerable.Repeat((byte)0xAA, FillerLength).ToArray();

    private readonly long length;
    private readonly (long Offset, byte[] Bytes)[] islands;

    /// <summary>An input of <paramref name="length"/> bytes holding <paramref name="islands"/> and filler everywhere else.</summary>
    public SyntheticInput(long length, params (long Offset, byte[] Bytes)[] islands)
    {
        this.length = length;
        this.islands = [.. islands.OrderBy(island => island.Offset)];
    }

    /// <inheritdoc/>
    public long AvailableLength => this.length;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        if (offset >= this.length)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var limit = Math.Min(this.length, offset + maxLength);
        foreach (var (start, bytes) in this.islands)
        {
            if (offset >= start && offset < start + bytes.Length)
            {
                var from = (int)(offset - start);
                return bytes.AsSpan(from, (int)Math.Min(bytes.Length - from, limit - offset));
            }

            if (start > offset)
            {
                limit = Math.Min(limit, start);
                break;
            }
        }

        return Filler.AsSpan(0, (int)Math.Min(FillerLength, limit - offset));
    }

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination)
    {
        var copied = 0;
        while (copied < destination.Length)
        {
            var span = this.GetContiguousSpan(offset + copied, destination.Length - copied);
            if (span.IsEmpty)
            {
                break;
            }

            span.CopyTo(destination[copied..]);
            copied += span.Length;
        }

        return copied;
    }
}
