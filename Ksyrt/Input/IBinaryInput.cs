using System;

namespace Ksyrt.Input;

/// <summary>
/// The bytes a format is read from: random access, possibly not physically contiguous, and
/// possibly still arriving. The runtime reads only through this, so a host decides where bytes
/// come from - a memory-mapped file, an array, a piece table over edits, a download in progress -
/// without the runtime knowing.
///
/// Two members do not promise what a caller naively expects, and both traps are silent:
/// <see cref="GetContiguousSpan"/> may return less than was asked for, and
/// <see cref="AvailableLength"/> may grow. See each member.
/// </summary>
public interface IBinaryInput
{
    /// <summary>
    /// How much is readable <b>right now</b> - not a total. An input still receiving data grows,
    /// and <see cref="LengthSettled"/> says when it has stopped. Never snapshot it across a scan:
    /// a loop that reads to a length taken once stops at whatever had arrived when it started,
    /// and reports a complete answer over a partial input.
    /// </summary>
    long AvailableLength { get; }

    /// <summary>
    /// True once <see cref="AvailableLength"/> will not grow again, so a read that reaches it has
    /// genuinely reached the end. True from birth for any input whose bytes are all present when
    /// it is made. Read this <b>before</b> <see cref="AvailableLength"/> and use the two values
    /// together: the other way round, an input that receives its last bytes and settles between
    /// the reads hands the caller an old length with a settled flag.
    /// </summary>
    bool LengthSettled => true;

    /// <summary>
    /// A zero-copy view of <b>up to</b> <paramref name="maxLength"/> bytes from
    /// <paramref name="offset"/>, truncated at the first internal boundary - a span is a pointer
    /// and a length, so it can describe only one contiguous run of memory. Empty at or past
    /// <see cref="AvailableLength"/>, which is also a scan's termination signal. A caller that
    /// needs the whole range advances by the length returned, or uses <see cref="CopyTo"/>.
    /// </summary>
    ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength);

    /// <summary>
    /// Copies up to <paramref name="destination"/>.Length bytes from <paramref name="offset"/>,
    /// crossing internal boundaries as needed. Returns the number copied, which is short only at
    /// the end of what is currently available.
    /// </summary>
    int CopyTo(long offset, Span<byte> destination);
}
