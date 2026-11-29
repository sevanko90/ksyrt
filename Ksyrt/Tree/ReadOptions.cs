using Ksyrt.Processing;

namespace Ksyrt.Tree;

/// <summary>
/// What belongs to one read of one input, passed where the spec meets the input
/// (<see cref="KsySpecOpening.Open(Specs.KsySpec, Input.IBinaryInput, ReadOptions)"/>): a loaded
/// spec is reused across inputs, but how much a decoded attribute may take, where it spills and which
/// custom processors exist are about this read. Immutable, so one instance may be shared by any number of opens.
/// </summary>
public sealed class ReadOptions
{
    /// <summary>
    /// The most one processed attribute's decoded bytes may take in memory, per attribute and
    /// whatever else has been decoded (so whether a node fails never depends on what was read
    /// before it). Past it the bytes go to <see cref="SpillStore"/>, or the node fails. 64 MB by default.
    /// </summary>
    public long DecodedMemoryCap { get; init; } = 64 << 20;

    /// <summary>
    /// How many times larger than its encoded bytes a decoded attribute may be before decoding
    /// stops and the node fails: a guard against decompression bombs. A decode of at most 1 MB is never refused. 1000 by default.
    /// </summary>
    public int MaxDecodedRatio { get; init; } = 1000;

    /// <summary>
    /// Where decoded bytes go once they pass <see cref="DecodedMemoryCap"/>. The host's, borrowed and
    /// never closed by Ksyrt; the host disposes it after the trees that used it. By default
    /// <see cref="NoSpillStore.Instance"/>, which declines, so an over-large attribute fails.
    /// </summary>
    public ISpillStore SpillStore { get; init; } = NoSpillStore.Instance;

    /// <summary>The custom processors a spec may name after <c>process:</c>; null for none.</summary>
    public KsProcessorRegistry? Processors { get; init; }

    /// <summary>The walks an earlier tree over the same bytes kept (<see cref="KsTree.DetachIndex"/>), taken up so this tree does not walk again; null for none.</summary>
    public KsIndexSnapshot? KeptIndex { get; init; }
}
