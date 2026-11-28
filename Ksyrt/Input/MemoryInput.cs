using System;

namespace Ksyrt.Input;

/// <summary>
/// An input over bytes already in memory: one contiguous buffer, fully present, so every request
/// is served whole and <see cref="IBinaryInput.LengthSettled"/> is true from birth. The input
/// processed data (a decompressed blob) is parsed from, and the one most tests use.
/// </summary>
public sealed class MemoryInput : IBinaryInput
{
    private readonly ReadOnlyMemory<byte> bytes;

    /// <summary>An input over <paramref name="bytes"/>, which are not copied: the caller keeps
    /// them unchanged for as long as the input is read.</summary>
    public MemoryInput(ReadOnlyMemory<byte> bytes) => this.bytes = bytes;

    /// <inheritdoc/>
    public long AvailableLength => this.bytes.Length;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);
        if (offset >= this.bytes.Length)
            return ReadOnlySpan<byte>.Empty;

        int start = (int)offset;
        return this.bytes.Span.Slice(start, Math.Min(maxLength, this.bytes.Length - start));
    }

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination)
    {
        var run = GetContiguousSpan(offset, destination.Length);
        run.CopyTo(destination);
        return run.Length;
    }
}
