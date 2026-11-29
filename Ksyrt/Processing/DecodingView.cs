using System;
using System.Buffers;
using System.Threading;

namespace Ksyrt.Processing;

/// <summary>
/// The decoded bytes of a processor that changes one byte at a time, as an input over the raw bytes:
/// byte <i>i</i> of the output depends on byte <i>i</i> of the raw range alone, so nothing is decoded
/// until a read needs it, and then only the 64 KB block around it. Memory is bounded per view whatever
/// the attribute's size: at most <see cref="RecentLimit"/> blocks are kept, as one immutable array
/// replaced by compare-and-swap. Every block is a fresh array no one writes after it is published, so
/// a span handed out stays valid after its block is dropped, and nothing is pooled.
///
/// <para>Its length is the raw range's and it is settled: a view is made only once the raw bytes
/// have arrived, because placing the attribute asked for exactly that.</para>
/// </summary>
internal sealed class DecodingView : ProcessedInput
{
    /// <summary>How many bytes a block decodes at a time.</summary>
    public const int BlockSize = 64 * 1024;

    /// <summary>How many decoded blocks a view keeps.</summary>
    public const int RecentLimit = 4;

    private const int CopyStep = 512;

    private readonly Ksyrt.Input.IBinaryInput raw;
    private readonly long rawStart;
    private readonly long length;
    private readonly IKsByteTransform transform;
    private Block[] recent = [];
    private string? fault;

    /// <summary>A view of <paramref name="length"/> bytes decoding the raw bytes from <paramref name="rawStart"/>.</summary>
    /// <param name="raw">The input holding the raw bytes.</param>
    /// <param name="rawStart">Where the raw range starts in <paramref name="raw"/>.</param>
    /// <param name="length">How many raw bytes there are, and so how many decoded.</param>
    /// <param name="transform">What decodes them.</param>
    public DecodingView(Ksyrt.Input.IBinaryInput raw, long rawStart, long length, IKsByteTransform transform)
    {
        this.raw = raw;
        this.rawStart = rawStart;
        this.length = length;
        this.transform = transform;
    }

    /// <inheritdoc/>
    public override long AvailableLength => this.Fault is null ? this.length : 0;

    /// <inheritdoc/>
    public override bool LengthSettled => true;

    /// <inheritdoc/>
    public override string? Fault => Volatile.Read(ref this.fault);

    /// <summary>How many blocks are kept now; for tests of the bound.</summary>
    internal int BlocksKept => Volatile.Read(ref this.recent).Length;

    /// <inheritdoc/>
    public override ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);
        if (offset >= this.length || maxLength == 0)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var number = offset / BlockSize;
        var block = this.Find(number) ?? this.Decode(number);
        if (block is null)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var within = (int)(offset - (number * BlockSize));
        return block.Bytes.AsSpan(within, Math.Min(maxLength, block.Bytes.Length - within));
    }

    /// <inheritdoc/>
    public override int CopyTo(long offset, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var count = (int)Math.Min(destination.Length, Math.Max(0, this.length - offset));
        Span<byte> encoded = stackalloc byte[CopyStep];
        var done = 0;
        while (done < count)
        {
            var step = Math.Min(CopyStep, count - done);
            if (this.raw.CopyTo(this.rawStart + offset + done, encoded[..step]) < step)
            {
                break;
            }

            if (!this.TryDecode(encoded[..step], offset + done, destination.Slice(done, step)))
            {
                break;
            }

            done += step;
        }

        return done;
    }

    private Block? Find(long number)
    {
        foreach (var block in Volatile.Read(ref this.recent))
        {
            if (block.Number == number)
            {
                return block;
            }
        }

        return null;
    }

    private Block? Decode(long number)
    {
        var first = number * BlockSize;
        var count = (int)Math.Min(BlockSize, this.length - first);
        var encoded = this.raw.GetContiguousSpan(this.rawStart + first, count);
        byte[]? rented = null;
        if (encoded.Length < count)
        {
            rented = ArrayPool<byte>.Shared.Rent(count);
            if (this.raw.CopyTo(this.rawStart + first, rented.AsSpan(0, count)) < count)
            {
                ArrayPool<byte>.Shared.Return(rented);
                this.Fail("the raw bytes could not be read again");
                return null;
            }

            encoded = rented.AsSpan(0, count);
        }

        try
        {
            var decoded = new byte[count];
            if (!this.TryDecode(encoded, first, decoded))
            {
                return null;
            }

            return this.Keep(new Block(number, decoded));
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Host code runs here, so what it throws is caught and kept as the view's fault.</summary>
    private bool TryDecode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded)
    {
        try
        {
            this.transform.Decode(encoded, index, decoded);
            return true;
        }
        catch (Exception exception)
        {
            this.Fail(exception.Message);
            return false;
        }
    }

    private void Fail(string message) => Interlocked.CompareExchange(ref this.fault, message, null);

    /// <summary>Adds <paramref name="made"/> to the blocks kept, dropping the oldest past the limit; returns the block that is kept for its number.</summary>
    private Block Keep(Block made)
    {
        while (true)
        {
            var before = Volatile.Read(ref this.recent);
            foreach (var block in before)
            {
                if (block.Number == made.Number)
                {
                    return block;
                }
            }

            var after = new Block[Math.Min(before.Length + 1, RecentLimit)];
            after[0] = made;
            Array.Copy(before, 0, after, 1, after.Length - 1);
            if (ReferenceEquals(Interlocked.CompareExchange(ref this.recent, after, before), before))
            {
                return made;
            }
        }
    }

    private sealed class Block(long number, byte[] bytes)
    {
        public long Number { get; } = number;

        public byte[] Bytes { get; } = bytes;
    }
}
