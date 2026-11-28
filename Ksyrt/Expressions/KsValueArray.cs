using System;
using Ksyrt.Streams;

namespace Ksyrt.Expressions;

/// <summary>
/// An array whose elements are all in hand: an array literal's, or the result of an expression
/// that builds one (<c>a + b</c>). Immutable.
/// </summary>
public sealed class KsValueArray : IExpressionArray
{
    private readonly KsValue[] elements;

    /// <summary>An array of <paramref name="elements"/>, which must not change afterwards.</summary>
    /// <param name="elements">The elements; not copied.</param>
    public KsValueArray(KsValue[] elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        this.elements = elements;
    }

    /// <summary>How many elements there are.</summary>
    public int Length => this.elements.Length;

    /// <inheritdoc/>
    public KsEvaluation Count() => KsEvaluation.Done(KsValue.FromInt64(this.elements.Length));

    /// <inheritdoc/>
    public KsEvaluation ElementAt(long index)
        => (ulong)index < (ulong)this.elements.Length
            ? KsEvaluation.Done(this.elements[index])
            : KsEvaluation.Failed($"Index {index} is outside an array of {this.elements.Length}.");
}

/// <summary>
/// <c>_io</c> over a <see cref="KsStream"/>: a snapshot of the stream's window and cursor, so
/// <c>pos</c> is where that copy of the stream was when this was made. Immutable; reading it never
/// moves the stream it was made from.
/// </summary>
public sealed class KsStreamValue : IExpressionStream
{
    private readonly KsStream stream;

    /// <summary>A stream value over a copy of <paramref name="stream"/>.</summary>
    /// <param name="stream">The stream, copied with its cursor.</param>
    public KsStreamValue(KsStream stream)
    {
        if (stream.Input is null)
        {
            throw new ArgumentException("default(KsStream) has no input.", nameof(stream));
        }

        this.stream = stream;
    }

    /// <summary>A copy of the stream this value is over, at the position it was taken: what a positioned instance's <c>io</c> reads from.</summary>
    internal KsStream Stream => this.stream;

    /// <inheritdoc/>
    public KsEvaluation Pos() => KsEvaluation.Done(KsValue.FromInt64(this.stream.Pos));

    /// <inheritdoc/>
    public KsEvaluation Size()
        => this.stream.Size(out var size) == ReadStatus.Done
            ? KsEvaluation.Done(KsValue.FromInt64(size))
            : KsEvaluation.Incomplete;

    /// <inheritdoc/>
    public KsEvaluation IsEof()
        => this.stream.IsEof(out var atEnd) == ReadStatus.Done
            ? KsEvaluation.Done(KsValue.FromBoolean(atEnd))
            : KsEvaluation.Incomplete;
}
