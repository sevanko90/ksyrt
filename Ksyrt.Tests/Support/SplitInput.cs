using Ksyrt.Input;

namespace Ksyrt.Tests.Support;

/// <summary>
/// A settled input whose bytes live in separate buffers, so <see cref="IBinaryInput.GetContiguousSpan"/>
/// comes back short at every boundary - what a piece table over edits does. The only input that
/// exercises a read's gather path; every byte read must give the same answer over it as over one
/// buffer.
/// </summary>
public sealed class SplitInput : IBinaryInput
{
    private readonly byte[][] pieces;
    private readonly long[] starts;

    /// <summary>An input over <paramref name="bytes"/>, cut into separate buffers at each of
    /// <paramref name="cuts"/> (ascending offsets).</summary>
    public SplitInput(byte[] bytes, params int[] cuts)
    {
        var pieceList = new List<byte[]>();
        var startList = new List<long>();
        int from = 0;
        foreach (int cut in cuts.Append(bytes.Length))
        {
            if (cut <= from)
                continue;
            startList.Add(from);
            pieceList.Add(bytes[from..cut]);
            from = cut;
        }

        this.pieces = [.. pieceList];
        this.starts = [.. startList];
        this.AvailableLength = bytes.Length;
    }

    /// <summary>An input over <paramref name="bytes"/> with a boundary every <paramref name="stride"/> bytes.</summary>
    public static SplitInput Every(int stride, byte[] bytes)
        => new(bytes, Enumerable.Range(1, Math.Max(0, (bytes.Length - 1) / stride)).Select(i => i * stride).ToArray());

    /// <summary>How many separate buffers the bytes are in.</summary>
    public int PieceCount => this.pieces.Length;

    /// <inheritdoc/>
    public long AvailableLength { get; }

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (offset >= this.AvailableLength)
            return ReadOnlySpan<byte>.Empty;

        int piece = Array.BinarySearch(this.starts, offset);
        if (piece < 0)
            piece = ~piece - 1;

        int within = (int)(offset - this.starts[piece]);
        var bytes = this.pieces[piece];
        return bytes.AsSpan(within, Math.Min(maxLength, bytes.Length - within));
    }

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination)
    {
        int copied = 0;
        while (copied < destination.Length)
        {
            var run = this.GetContiguousSpan(offset + copied, destination.Length - copied);
            if (run.IsEmpty)
                break;
            run.CopyTo(destination[copied..]);
            copied += run.Length;
        }

        return copied;
    }
}
