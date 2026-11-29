using Ksyrt.Budgets;

namespace Ksyrt.Tree;

/// <summary>What shape of thing a node is.</summary>
public enum KsNodeKind
{
    /// <summary>A number, a boolean or an enum value.</summary>
    Scalar,

    /// <summary>Text.</summary>
    String,

    /// <summary>A run of bytes, read in place: its value is a range of the input, never a copy.</summary>
    Bytes,

    /// <summary>An instance of a user type, with children.</summary>
    Object,

    /// <summary>The elements of a repeated attribute, indexable and enumerable.</summary>
    Array,

    /// <summary>It depends on what is read (a switch whose cases have different kinds), or the node is not a real one.</summary>
    Unknown,
}

/// <summary>Whether a node has a value, as far as can be told now.</summary>
public enum KsNodeStatus
{
    /// <summary>It has: placed in the input, and what is checkable about its value passes.</summary>
    Ready,

    /// <summary>It has none and never will: its <c>if</c> is false, or no case of its switch matched. Kaitai's null.</summary>
    Absent,

    /// <summary>It cannot be read, ever; <see cref="KsNode.Error"/> says why. Everything else in the tree stays readable.</summary>
    Failed,

    /// <summary>It needs bytes that have not arrived yet: not an error. Ask again when the input grows.</summary>
    Incomplete,

    /// <summary>
    /// Finding out needs more work than the node's <see cref="KsBudget"/> allowed: not an error.
    /// What was done is kept, so ask again after <see cref="KsBudget.Refill"/> or a settle.
    /// </summary>
    Pending,
}

/// <summary>
/// Where a node lies in the input: the byte holding its first bit, how many bytes it touches, and
/// which bits of the first it uses - for a bit-sized field, an offset into the byte and a width
/// in bits. <see cref="Offset"/> is from the start of the input, not of the window the format was
/// opened at.
/// </summary>
/// <param name="Offset">The offset of the byte holding the node's first bit; -1 when the node has no place in the input (a value instance, an absent node).</param>
/// <param name="Length">How many bytes it touches, counting a partly used first and last byte whole; -1 when not known.</param>
/// <param name="BitOffset">How many bits of the first byte come before the node's first bit (0..7).</param>
/// <param name="BitLength">How many bits it covers; -1 when not known.</param>
public readonly record struct KsRange(long Offset, long Length, int BitOffset, long BitLength)
{
    /// <summary>A node with no place in the input.</summary>
    public static KsRange None { get; } = new(-1, -1, 0, -1);

    /// <summary>Whether the node has a place in the input.</summary>
    public bool HasPlace => this.Offset >= 0;

    /// <summary>Whether the end is known: false for an array whose walk has not reached its end.</summary>
    public bool HasEnd => this.BitLength >= 0;
}

/// <summary>How <see cref="KsTree.Settle"/> ended.</summary>
public enum SettleStatus
{
    /// <summary>The node's pending work is finished: asking about it again gives its final answer (ready, absent or failed) at no cost.</summary>
    Done,

    /// <summary>The input has not arrived far enough. Nothing was waited for; the host waits, if it wishes, and calls again.</summary>
    Incomplete,

    /// <summary>The <c>stopping</c> token fired first. Everything finished before it is kept, nothing half-done is; calling again carries on.</summary>
    Stopped,
}
