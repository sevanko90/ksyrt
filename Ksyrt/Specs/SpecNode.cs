namespace Ksyrt.Specs;

/// <summary>
/// One node of a <c>.ksy</c> file's YAML: a <see cref="SpecMap"/>, a <see cref="SpecList"/> or a
/// <see cref="SpecScalar"/>, with the position it was read from. Nodes are immutable, so a tree
/// can be read from any thread. Every feature of the language reads its own keys from these
/// nodes; the structure Specs resolves (<see cref="SpecType"/> and the rest) only says which map
/// is which.
/// </summary>
public abstract class SpecNode
{
    private protected SpecNode(SpecPosition position) => this.Position = position;

    /// <summary>Where the node starts in the file; unknown for a node built in code.</summary>
    public SpecPosition Position { get; }

    /// <summary>Which of the three YAML node kinds this is.</summary>
    public abstract SpecNodeKind Kind { get; }

    /// <summary>
    /// Whether this node says the same as <paramref name="other"/>: the same keys in the same
    /// order, the same elements, and scalars with the same text that YAML resolves the same way
    /// (<see cref="SpecScalar.Resolution"/>; every null is the same null). Positions, and a
    /// scalar's quoting style beyond what it changes about resolution, are ignored - which is
    /// what makes a written and reloaded spec, or a spec built in code, comparable with a loaded
    /// one.
    /// </summary>
    /// <param name="other">The node to compare with; null is never the same.</param>
    public abstract bool SameContent(SpecNode? other);
}

/// <summary>The three kinds of YAML node.</summary>
public enum SpecNodeKind
{
    /// <summary>A mapping of keys to nodes (<see cref="SpecMap"/>).</summary>
    Map,

    /// <summary>A sequence of nodes (<see cref="SpecList"/>).</summary>
    List,

    /// <summary>A single piece of text (<see cref="SpecScalar"/>).</summary>
    Scalar,
}
