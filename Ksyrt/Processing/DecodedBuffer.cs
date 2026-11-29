using System;
using System.Buffers;
using Ksyrt.Input;

namespace Ksyrt.Processing;

/// <summary>
/// Decoded bytes held in memory in chunks of 1 MB rather than one array, so a decoded attribute may
/// pass 2 GB. Sealed from birth: it is made only once decoding has finished, so readers never see a
/// half-decoded buffer. Its chunks were rented from the array pool while decoding and are its own for
/// life - a byte value may still be reading one - so they are never given back. A span is one chunk at a
/// time, short at a chunk's end as the input contract allows.
/// </summary>
internal sealed class DecodedBuffer(byte[][] chunks, long length) : ProcessedInput
{
    /// <summary>How many bytes a chunk holds.</summary>
    public const int ChunkSize = 1 << 20;

    /// <inheritdoc/>
    public override long AvailableLength => length;

    /// <inheritdoc/>
    public override bool LengthSettled => true;

    /// <inheritdoc/>
    public override string? Fault => null;

    /// <summary>Rents a chunk for a decode in progress.</summary>
    public static byte[] RentChunk() => ArrayPool<byte>.Shared.Rent(ChunkSize);

    /// <summary>Gives back a chunk of a decode that did not finish, whose bytes nobody has seen.</summary>
    public static void ReturnChunk(byte[] chunk) => ArrayPool<byte>.Shared.Return(chunk);

    /// <inheritdoc/>
    public override ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);
        if (offset >= length)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var within = (int)(offset & (ChunkSize - 1));
        var count = (int)Math.Min(Math.Min(maxLength, ChunkSize - within), length - offset);
        return chunks[(int)(offset >> 20)].AsSpan(within, count);
    }

    /// <inheritdoc/>
    public override int CopyTo(long offset, Span<byte> destination)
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

/// <summary>Decoded bytes that outgrew memory and live in a host's spill buffer, which is sealed; a thin face for it that knows what it is the decoding of.</summary>
internal sealed class SpilledBuffer(ISpillBuffer buffer) : ProcessedInput
{
    /// <summary>The host's buffer; the tree disposes it.</summary>
    public ISpillBuffer Buffer { get; } = buffer;

    /// <inheritdoc/>
    public override long AvailableLength => this.Buffer.AvailableLength;

    /// <inheritdoc/>
    public override bool LengthSettled => this.Buffer.LengthSettled;

    /// <inheritdoc/>
    public override string? Fault => null;

    /// <inheritdoc/>
    public override ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength) => this.Buffer.GetContiguousSpan(offset, maxLength);

    /// <inheritdoc/>
    public override int CopyTo(long offset, Span<byte> destination) => this.Buffer.CopyTo(offset, destination);
}
