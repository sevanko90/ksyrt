using System.Globalization;
using System.Text;
using Ksyrt.Tree;

namespace Ksyrt.Mcp.Listing;

/// <summary>
/// A node and what is under it to a depth, one line each, indented two spaces a level. Objects show their
/// <c>seq</c> attributes then instances (as <see cref="KsNode.Children"/> gives them); an array shows a
/// window of its elements, and says how many more there are.
/// </summary>
internal sealed class NodeListing(ListingWriter writer, int take)
{
    private readonly StringBuilder line = new();

    /// <summary>Writes <paramref name="node"/> and, <paramref name="depth"/> levels down, what is under it, until the writer is full.</summary>
    /// <param name="node">The node, carrying the call's budget.</param>
    /// <param name="label">What to call it.</param>
    /// <param name="showType">Whether its line gives its type.</param>
    /// <param name="indent">How many levels the node is indented.</param>
    /// <param name="depth">How many levels under it to list; 0 for the node alone.</param>
    /// <param name="skip">For an array, the first element to show; arrays deeper down always start at 0.</param>
    public void Write(KsNode node, string label, bool showType, int indent, int depth, long skip)
    {
        if (writer.IsFull)
        {
            return;
        }

        var isArray = node.Kind == KsNodeKind.Array;
        var window = isArray && depth > 0 ? WindowOf(node, skip) : default;
        this.line.Clear();
        NodeLine.Append(this.line, node, label, showType, window.Shown > 0 ? window.ToString() : null);
        if (!writer.TryWrite(indent, this.line.ToString()) || depth <= 0)
        {
            return;
        }

        if (isArray)
        {
            for (var i = window.Start; i < window.Start + window.Shown && !writer.IsFull; i++)
            {
                this.Write(node[i], $"[{i.ToString(CultureInfo.InvariantCulture)}]", true, indent + 1, depth - 1, 0);
            }

            if (window.More > 0)
            {
                writer.TryWrite(indent + 1, $"... {window.More.ToString(CultureInfo.InvariantCulture)} more");
            }
        }
        else if (node.Status == KsNodeStatus.Ready)
        {
            foreach (var child in node.Children)
            {
                this.Write(child, child.Name, true, indent + 1, depth - 1, 0);
            }
        }
    }

    /// <summary>Which elements of an array to show: <see cref="take"/> from <paramref name="skip"/>, of those found.</summary>
    private ArrayWindow WindowOf(KsNode array, long skip)
    {
        if (array.Status is KsNodeStatus.Failed or KsNodeStatus.Absent)
        {
            return default;
        }

        var known = array.TryGetCount(out var count);
        var available = known ? count : array.ElementsFound.Found;
        var end = Math.Min(available, skip + take);
        return new ArrayWindow(skip, Math.Max(0, end - skip), known ? Math.Max(0, count - Math.Max(end, skip)) : 0);
    }

    /// <summary>The elements of an array a listing shows.</summary>
    /// <param name="Start">The first element shown.</param>
    /// <param name="Shown">How many are shown.</param>
    /// <param name="More">How many follow the window; 0 when that is not known.</param>
    private readonly record struct ArrayWindow(long Start, long Shown, long More)
    {
        /// <summary>The window as <c>[first..last]</c>.</summary>
        public override string ToString()
            => $"[{this.Start.ToString(CultureInfo.InvariantCulture)}..{(this.Start + this.Shown - 1).ToString(CultureInfo.InvariantCulture)}]";
    }
}
