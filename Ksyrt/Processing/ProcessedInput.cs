using System;
using Ksyrt.Input;
using Ksyrt.Tree;

namespace Ksyrt.Processing;

/// <summary>
/// The decoded bytes of a processed attribute as an input of their own, which the attribute's
/// object (or its bytes value) reads like any other: offsets in it count from the first decoded
/// byte. Knows which attribute it is the decoding of, so a node under it can say whose bytes
/// its range counts in (<see cref="KsNode.DecodedFrom"/>).
/// </summary>
internal abstract class ProcessedInput : IBinaryInput
{
    /// <summary>The processed attribute's node, whose decoded bytes these are.</summary>
    public KsNode Source { get; init; }

    /// <summary>
    /// Why reads of this input come back short, when the processor failed part-way (a transform
    /// that threw while a block was read, say): the input has no way to say so itself, so whoever
    /// finds a read short asks here. Null when nothing went wrong.
    /// </summary>
    public abstract string? Fault { get; }

    /// <inheritdoc/>
    public abstract long AvailableLength { get; }

    /// <inheritdoc/>
    public abstract bool LengthSettled { get; }

    /// <inheritdoc/>
    public abstract ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength);

    /// <inheritdoc/>
    public abstract int CopyTo(long offset, Span<byte> destination);
}
