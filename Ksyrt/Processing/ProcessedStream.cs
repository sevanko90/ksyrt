using Ksyrt.Budgets;
using Ksyrt.Input;

namespace Ksyrt.Processing;

/// <summary>
/// What decoding a processed attribute came to, kept with the attribute so asking again does not
/// decode again and every reader sees the same object: the decoded input, or the error that is the
/// attribute's answer. Immutable; published once by compare-and-swap.
/// </summary>
internal sealed class ProcessedStream
{
    private ProcessedStream(IBinaryInput? decoded, KsError? error)
    {
        this.Decoded = decoded;
        this.Error = error;
    }

    /// <summary>The decoded bytes; null when decoding failed.</summary>
    public IBinaryInput? Decoded { get; }

    /// <summary>Why decoding failed; null when it did not.</summary>
    public KsError? Error { get; }

    /// <summary>A decode that gave <paramref name="decoded"/>.</summary>
    public static ProcessedStream Of(IBinaryInput decoded) => new(decoded, null);

    /// <summary>A decode that failed for good.</summary>
    public static ProcessedStream Failed(KsError error) => new(null, error);
}

/// <summary>
/// Remembers the decoded bytes of the one element a walk last read, for the caches that hold one
/// element at a time (<see cref="Types.TransientChildren"/>, <see cref="Types.FreshChildren"/>):
/// kept only as long as that element is.
/// </summary>
internal struct LastProcessed
{
    private long index;
    private ProcessedStream? stream;

    /// <summary>What was kept for element <paramref name="wanted"/>, if it is the last one.</summary>
    public readonly ProcessedStream? Find(long wanted) => this.index == wanted ? this.stream : null;

    /// <summary>Keeps <paramref name="made"/> as the decoding of element <paramref name="at"/>, forgetting the last.</summary>
    public ProcessedStream Keep(long at, ProcessedStream made)
    {
        this.index = at;
        this.stream = made;
        return made;
    }
}
