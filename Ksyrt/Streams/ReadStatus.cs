namespace Ksyrt.Streams;

/// <summary>
/// How a read on a <see cref="KsStream"/> came out. A read that does not come back
/// <see cref="Done"/> leaves the stream exactly as it was - position and pending bits - so the
/// same read can be tried again once an input has grown.
/// </summary>
public enum ReadStatus : byte
{
    /// <summary>The read succeeded: its result is valid and the stream has moved past it.</summary>
    Done = 0,

    /// <summary>
    /// The read needs bytes past the end of the stream's window, or past the end of an input
    /// that has settled - Kaitai's end-of-stream error. Final: reading again gives the same
    /// answer. A terminator not found before the end, with <c>eos-error</c> on, is this too.
    /// </summary>
    EndOfStream = 1,

    /// <summary>
    /// The read needs bytes that have not arrived yet: the input is not settled and is shorter
    /// than the read requires. Not an error, and not final - the host decides whether to wait,
    /// and reads again when its input grows.
    /// </summary>
    Incomplete = 2,

    /// <summary>
    /// The read would go past the <see cref="Budgets.KsBudget"/> the calling thread is working
    /// under: nothing was read and the stream is as it was, so the same read can be tried again
    /// with a refilled budget. Only ever seen by a caller that installed one; never final.
    /// </summary>
    Pending = 3,
}
