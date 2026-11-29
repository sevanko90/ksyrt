using System.Globalization;
using System.Text;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Mcp.Sessions;
using Ksyrt.Specs;
using Ksyrt.Tree;

namespace Ksyrt.Mcp.Listing;

/// <summary>
/// What each tool answers, as text, over a session. The server's tools and the command line both call
/// these, so the two give the same answer: the same rendering, the same budgets, the same caps.
/// </summary>
internal static class Queries
{
    /// <summary>
    /// What <c>open</c> answers: the spec's problems, one line each, then the session's name and the root
    /// listed to depth 1.
    /// </summary>
    /// <param name="session">The session just opened.</param>
    /// <param name="stopping">Fires when the client cancels the call.</param>
    public static string Open(Session session, CancellationToken stopping)
    {
        var text = new StringBuilder();
        foreach (var problem in Problems(session.Problems))
        {
            text.Append(problem).Append('\n');
        }

        text.Append("handle ").Append(session.Name).Append('\n');
        return text.Append(List(session, null, 1, 0, Limits.DefaultTake, stopping)).ToString();
    }

    /// <summary>The spec's diagnostics as lines: <c>error 3:5: message</c>, led by the imported spec's name when it is in one.</summary>
    /// <param name="diagnostics">What loading and checking found.</param>
    public static IEnumerable<string> Problems(IReadOnlyList<SpecDiagnostic> diagnostics)
        => diagnostics.Select(d => $"{(d.Severity == SpecSeverity.Error ? "error" : "warning")} {NodeLine.OneLine(d.ToString())}");

    /// <summary>
    /// What <c>list</c> answers: the node at <paramref name="path"/> and what is under it to <paramref name="depth"/>.
    /// </summary>
    /// <param name="session">The session to read.</param>
    /// <param name="path">A node path; null or empty for the root.</param>
    /// <param name="depth">How many levels under the node to list.</param>
    /// <param name="skip">For an array at <paramref name="path"/>, the first element to show.</param>
    /// <param name="take">How many elements of an array to show.</param>
    /// <param name="stopping">Fires when the client cancels the call.</param>
    /// <param name="limits">What the call may spend; null for the standard allowance.</param>
    /// <exception cref="ModelContextProtocol.McpException">An argument is out of range, or the path names nothing.</exception>
    public static string List(Session session, string? path, int depth, long skip, int take, CancellationToken stopping, CallLimits? limits = null)
    {
        Limits.CheckListing(depth, skip, take);
        var call = new Call(session, limits);
        var node = call.Find(path);
        call.SettleAskedFor(node, stopping);
        var where = node.Path.Length == 0 ? "/" : node.Path;
        var writer = new ListingWriter($"... truncated: list {where} with a smaller depth or take");
        new NodeListing(writer, take).Write(node, NodeLine.Label(node), showType: node.Path.Length > 0, indent: 0, depth, skip);
        return writer.ToString();
    }

    /// <summary>
    /// What <c>get</c> answers: the node's line, then its <c>doc</c>, its value whole (bytes up to
    /// <paramref name="maxBytes"/>), its error and the cause of it, and the raw bytes a processed node was decoded from.
    /// </summary>
    /// <param name="session">The session to read.</param>
    /// <param name="path">A node path.</param>
    /// <param name="maxBytes">The most bytes of a bytes value to show.</param>
    /// <param name="stopping">Fires when the client cancels the call.</param>
    /// <param name="limits">What the call may spend; null for the standard allowance.</param>
    /// <exception cref="ModelContextProtocol.McpException">An argument is out of range, or the path names nothing.</exception>
    public static string Get(Session session, string? path, int maxBytes, CancellationToken stopping, CallLimits? limits = null)
    {
        Limits.CheckBytes(maxBytes, "max_bytes");
        var call = new Call(session, limits);
        var node = call.Find(path);
        call.SettleAskedFor(node, stopping);
        var writer = new ListingWriter("... truncated");
        var line = new StringBuilder();
        NodeLine.Append(line, node, node.Path.Length == 0 ? "/" : node.Path, showType: true);
        writer.TryWrite(0, line.ToString());
        if (node.Doc is { } doc)
        {
            writer.TryWrite(0, "doc: " + NodeLine.OneLine(doc.Trim()));
        }

        if (node.Status == KsNodeStatus.Failed && node.Error is { } error)
        {
            for (var cause = error.Cause; cause is not null; cause = cause.Cause)
            {
                writer.TryWrite(0, $"caused by: {NodeLine.OneLine(cause.ToString())}");
            }
        }

        WriteWhole(writer, node, maxBytes);
        if (node.DecodedFrom is { IsValid: true } raw && raw.Range is { HasPlace: true } rawRange)
        {
            writer.TryWrite(0, $"decoded from {raw.Path} @{rawRange.Offset.ToString(CultureInfo.InvariantCulture)}+{rawRange.Length.ToString(CultureInfo.InvariantCulture)}");
        }

        return writer.ToString();
    }

    /// <summary>
    /// What <c>locate</c> answers: the nodes holding the byte at <paramref name="offset"/>, outermost first, one line each.
    /// </summary>
    /// <param name="session">The session to read.</param>
    /// <param name="offset">The byte's offset: decimal, or <c>0x</c> and hexadecimal digits.</param>
    /// <param name="stopping">Fires when the client cancels the call.</param>
    /// <param name="limits">What the call may spend; null for the standard allowance.</param>
    /// <exception cref="ModelContextProtocol.McpException">The offset is not a number.</exception>
    public static string Locate(Session session, string? offset, CancellationToken stopping, CallLimits? limits = null)
    {
        var at = Limits.ParseOffset(offset, "offset");
        var call = new Call(session, limits);
        call.Settle(call.Root, stopping);
        var location = session.Tree.Locate(at, call.Budget);
        var text = new StringBuilder();
        var line = new StringBuilder();
        foreach (var node in location.Nodes)
        {
            line.Clear();
            NodeLine.Append(line, node, node.Path.Length == 0 ? "/" : node.Path, showType: true);
            text.Append(line).Append('\n');
        }

        var ending = location.Status switch
        {
            KsLocationStatus.Outside => $"offset {at.ToString(CultureInfo.InvariantCulture)} is outside the format: before where it starts or after where it ends. Use hex to read the bytes.",
            KsLocationStatus.Pending => "... pending: finding this offset took more than one call may spend; call locate again to carry on.",
            KsLocationStatus.Incomplete => "... incomplete: the bytes needed to find this offset have not arrived.",
            _ => string.Empty,
        };
        return text.Append(ending).ToString().TrimEnd('\n');
    }

    /// <summary>What <c>hex</c> answers: raw bytes of the input, 16 a row with the offset, for what the spec does not cover.</summary>
    /// <param name="input">The file's bytes.</param>
    /// <param name="offset">The first byte: decimal, or <c>0x</c> and hexadecimal digits.</param>
    /// <param name="length">How many bytes.</param>
    /// <exception cref="ModelContextProtocol.McpException">An argument is out of range.</exception>
    public static string Hex(IBinaryInput input, string? offset, int length)
    {
        var start = Limits.ParseOffset(offset, "offset");
        Limits.CheckBytes(length, "length");

        // The settled flag is read before the length, and the two used together (see IBinaryInput).
        var settled = input.LengthSettled;
        var available = input.AvailableLength;
        if (start >= available)
        {
            return settled
                ? $"offset {start.ToString(CultureInfo.InvariantCulture)} is at or past the end of the file, which is {available.ToString(CultureInfo.InvariantCulture)} bytes."
                : $"offset {start.ToString(CultureInfo.InvariantCulture)} has not arrived: {available.ToString(CultureInfo.InvariantCulture)} bytes so far.";
        }

        var text = new StringBuilder();
        HexRows.AppendRows(text, input, start, Math.Min(length, available - start), 16);
        return text.ToString().TrimEnd('\n');
    }

    private static void WriteWhole(ListingWriter writer, KsNode node, int maxBytes)
    {
        if (node.Status != KsNodeStatus.Ready || node.Kind is not (KsNodeKind.String or KsNodeKind.Bytes or KsNodeKind.Unknown))
        {
            return;
        }

        var evaluation = node.ReadValue();
        if (evaluation.Status != ExpressionStatus.Done)
        {
            return;
        }

        var value = evaluation.Result;
        if (value.Kind == KsValueKind.String)
        {
            var whole = value.AsString();
            var cut = ValueText.CutPoint(whole, ListingWriter.Cap / 2);
            var quoted = new StringBuilder("value: ");
            ValueText.AppendQuoted(quoted, whole.AsSpan(0, cut));
            if (cut < whole.Length)
            {
                quoted.Append(" (+").Append(whole.Length - cut).Append(" chars not shown)");
            }

            writer.TryWrite(0, quoted.ToString());
        }
        else if (value.Kind == KsValueKind.Bytes)
        {
            var length = value.ByteLength;
            var shown = Math.Min(length, maxBytes);
            writer.TryWrite(0, $"value: {length.ToString(CultureInfo.InvariantCulture)} bytes");
            var rows = new StringBuilder();
            if (value.TryGetByteRange(out var input, out var range))
            {
                HexRows.AppendRows(rows, input!, range.Offset, shown, 32);
            }
            else
            {
                var built = value.ToByteArray();
                HexRows.AppendRows(rows, new MemoryInput(built), 0, shown, 32);
            }

            writer.TryWriteBlock(rows.ToString());
            if (length > shown)
            {
                writer.TryWrite(0, $"... {(length - shown).ToString(CultureInfo.InvariantCulture)} more bytes: raise max_bytes (up to {Limits.MaxBytes}) or use hex");
            }
        }
    }
}
