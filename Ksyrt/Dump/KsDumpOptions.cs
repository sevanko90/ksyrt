namespace Ksyrt.Dump;

/// <summary>What <see cref="KsDump"/> writes where a node has no value yet: the strings for work a budget stopped, bytes not arrived, and an error.</summary>
public sealed class KsDumpOptions
{
    /// <summary>The string written for a node whose value is not worked out yet because a budget stopped it. Default <c>&lt;pending&gt;</c>.</summary>
    public string PendingMarker { get; init; } = "<pending>";

    /// <summary>The string written for a node whose bytes have not arrived yet. Default <c>&lt;incomplete&gt;</c>.</summary>
    public string IncompleteMarker { get; init; } = "<incomplete>";

    /// <summary>The text a failed node's error follows, in a string: <c>&lt;error&gt; ValidationNotEqualError: ...</c>. Default <c>&lt;error&gt;</c>.</summary>
    public string ErrorPrefix { get; init; } = "<error>";
}
