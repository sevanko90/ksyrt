namespace Ksyrt.Streams;

/// <summary>
/// A run of bytes in an input, by absolute offset and length - what a <c>bytes</c> or
/// <c>str</c> read returns instead of a copy. It holds no bytes: the caller reads or decodes
/// them from the input when (and only if) the value itself is wanted, so laying an attribute out
/// never allocates, and a range can be longer than any array.
/// </summary>
/// <param name="Offset">Where the run starts, from the start of the input (not of a window).</param>
/// <param name="Length">How many bytes the run holds; never negative.</param>
public readonly record struct ByteRange(long Offset, long Length)
{
    /// <summary>The offset just past the run's last byte.</summary>
    public long End => this.Offset + this.Length;
}
