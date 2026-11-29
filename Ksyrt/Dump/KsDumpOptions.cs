namespace Ksyrt.Dump;

/// <summary>How a dumped byte array is written.</summary>
public enum KsDumpBytes
{
    /// <summary>A JSON array of the bytes as numbers, written as they are read: nothing is built in memory, however long the bytes.</summary>
    Numbers,

    /// <summary>One string of hexadecimal digits, two to a byte, in lower case. The whole string is built before it is written.</summary>
    Hexadecimal,
}

/// <summary>What <see cref="KsDump"/> writes where a node has no value, and how it writes bytes.</summary>
public sealed class KsDumpOptions
{
    /// <summary>The string written for a node whose value is not worked out yet because a budget stopped it. Default <c>&lt;pending&gt;</c>.</summary>
    public string PendingMarker { get; init; } = "<pending>";

    /// <summary>The string written for a node whose bytes have not arrived yet. Default <c>&lt;incomplete&gt;</c>.</summary>
    public string IncompleteMarker { get; init; } = "<incomplete>";

    /// <summary>The text a failed node's error follows, in a string: <c>&lt;error&gt; ValidationNotEqualError: ...</c>. Default <c>&lt;error&gt;</c>.</summary>
    public string ErrorPrefix { get; init; } = "<error>";

    /// <summary>How byte arrays are written. Default <see cref="KsDumpBytes.Numbers"/>.</summary>
    public KsDumpBytes Bytes { get; init; } = KsDumpBytes.Numbers;
}
