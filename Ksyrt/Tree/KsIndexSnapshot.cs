using System.Collections.Generic;
using Ksyrt.Budgets;
using Ksyrt.Repeats;

namespace Ksyrt.Tree;

/// <summary>
/// What a tree's walks have found, kept as plain immutable data: the checkpoints of every walked
/// array on the tree's kept spine, and how each walk ended - complete, failed, or still open at a
/// count - so a host that opens the same spec over the same bytes again does not walk again
/// (<see cref="KsySpecOpening.Open(Specs.KsySpec, Input.IBinaryInput, long, KsIndexSnapshot?)"/>).
/// Nothing to dispose. Whether the bytes are the same is the host's to know; the snapshot only
/// knows which spec made it (<see cref="SpecFingerprint"/>) and where the format started
/// (<see cref="Start"/>). Recent blocks are a cache and are not kept.
/// </summary>
public sealed class KsIndexSnapshot
{
    internal KsIndexSnapshot(string specFingerprint, long start, Dictionary<string, WalkRecord> arrays)
    {
        this.SpecFingerprint = specFingerprint;
        this.Start = start;
        this.Arrays = arrays;
    }

    /// <summary>A SHA-256 of the spec as <c>ToYaml</c> writes it, in hex: which spec made this.</summary>
    public string SpecFingerprint { get; }

    /// <summary>Where in the input the top-level type started, from the start of the input.</summary>
    public long Start { get; }

    /// <summary>How many walked arrays the snapshot holds.</summary>
    public int ArrayCount => this.Arrays.Count;

    internal Dictionary<string, WalkRecord> Arrays { get; }

    /// <summary>One array's walk, copied out: the same fields a live walk has.</summary>
    internal sealed class WalkRecord(long[] checkpoints, long[] tail, long count, long nextStart, KsArray.ArrayWalkEnd end, KsError? error, bool failedInside)
    {
        public long[] Checkpoints { get; } = checkpoints;

        public long[] Tail { get; } = tail;

        public long Count { get; } = count;

        public long NextStart { get; } = nextStart;

        public KsArray.ArrayWalkEnd End { get; } = end;

        public KsError? Error { get; } = error;

        public bool FailedInside { get; } = failedInside;
    }
}
