using System.Globalization;
using System.Text;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Tree;

namespace Ksyrt.Mcp.Listing;

/// <summary>
/// One node as one line - name, type, range, value - the format a listing is made of. Fields are
/// separated by two spaces; a node with no value says why in a word (<c>absent</c>, <c>pending</c>,
/// <c>incomplete</c>) or as <c>! code: message</c>.
/// </summary>
internal static class NodeLine
{
    private const string Gap = "  ";

    /// <summary>What a node is called in a listing: an element is its number in brackets, the root its type's name, anything else its name.</summary>
    /// <param name="node">The node.</param>
    public static string Label(KsNode node) => node.Index >= 0 ? $"[{node.Index.ToString(CultureInfo.InvariantCulture)}]" : node.Name;

    /// <summary>
    /// Appends the line for <paramref name="node"/>: reading what it needs through the node's own budget, so a
    /// node the budget stops is <c>pending</c> and the rest of the listing goes on.
    /// </summary>
    /// <param name="to">Where to append; no newline is added.</param>
    /// <param name="node">The node to describe.</param>
    /// <param name="label">What to call it.</param>
    /// <param name="showType">Whether to give its type: the root's is its name, so a listing leaves it out.</param>
    /// <param name="tail">Text to end the line with after two spaces, such as an array's window; null for none.</param>
    public static void Append(StringBuilder to, KsNode node, string label, bool showType, string? tail = null)
    {
        to.Append(label);
        if (showType)
        {
            to.Append(Gap).Append(node.TypeText);
        }

        var range = node.Range;
        if (range.HasPlace)
        {
            AppendRange(to, range);
        }

        if (node.Kind == KsNodeKind.Array)
        {
            AppendArray(to, node);
        }
        else
        {
            AppendState(to, node);
        }

        if (tail is not null)
        {
            to.Append(Gap).Append(tail);
        }
    }

    /// <summary>Appends <c>! code: message</c> for an error, on one line.</summary>
    /// <param name="to">Where to append.</param>
    /// <param name="error">The error; null gives a bare <c>!</c>.</param>
    public static void AppendError(StringBuilder to, KsError? error)
    {
        to.Append("! ");
        if (error is not null)
        {
            to.Append(error.Code).Append(": ").Append(OneLine(error.Message));
        }
    }

    /// <summary>The text with its line breaks as spaces, so a message cannot break the line it is on.</summary>
    /// <param name="text">The text.</param>
    public static string OneLine(string text)
        => text.Contains('\n') || text.Contains('\r') ? text.ReplaceLineEndings(" ") : text;

    private static void AppendRange(StringBuilder to, KsRange range)
    {
        to.Append(Gap).Append('@').Append(range.Offset.ToString(CultureInfo.InvariantCulture));
        if (!range.HasEnd)
        {
            return;
        }

        if (range.BitOffset != 0 || range.BitLength % 8 != 0)
        {
            to.Append('.').Append(range.BitOffset).Append('+').Append(range.BitLength.ToString(CultureInfo.InvariantCulture)).Append('b');
        }
        else
        {
            to.Append('+').Append(range.Length.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void AppendArray(StringBuilder to, KsNode array)
    {
        var status = array.Status;
        switch (status)
        {
            case KsNodeStatus.Absent:
                to.Append(Gap).Append("absent");
                return;
            case KsNodeStatus.Failed:
                to.Append(Gap);
                AppendError(to, array.Error);
                return;
        }

        if (array.TryGetCount(out var count))
        {
            to.Append(Gap).Append("count ").Append(count.ToString(CultureInfo.InvariantCulture));
            return;
        }

        var (found, _) = array.ElementsFound;
        to.Append(Gap).Append("count ≥ ").Append(found.ToString(CultureInfo.InvariantCulture))
            .Append(status == KsNodeStatus.Incomplete ? ", incomplete" : ", pending");
    }

    private static void AppendState(StringBuilder to, KsNode node)
    {
        switch (node.Status)
        {
            case KsNodeStatus.Absent:
                to.Append(Gap).Append("absent");
                return;
            case KsNodeStatus.Pending:
                to.Append(Gap).Append("pending");
                return;
            case KsNodeStatus.Incomplete:
                to.Append(Gap).Append("incomplete");
                return;
            case KsNodeStatus.Failed:
                to.Append(Gap);
                AppendError(to, node.Error);
                return;
        }

        if (node.Kind == KsNodeKind.Object)
        {
            return;
        }

        var evaluation = node.ReadValue();
        switch (evaluation.Status)
        {
            case ExpressionStatus.Done:
                if (evaluation.Result.Kind is not (KsValueKind.None or KsValueKind.Object))
                {
                    to.Append(Gap).Append("= ");
                    ValueText.AppendShort(to, evaluation.Result, node);
                }

                break;
            case ExpressionStatus.Pending:
                to.Append(Gap).Append("pending");
                break;
            case ExpressionStatus.Incomplete:
                to.Append(Gap).Append("incomplete");
                break;
            default:
                to.Append(Gap);
                AppendError(to, node.Error ?? new KsError(KsErrorKind.Expression, "ExpressionError", evaluation.Failure?.Message ?? "the value cannot be read"));
                break;
        }
    }
}
