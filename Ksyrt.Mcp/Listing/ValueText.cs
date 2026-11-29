using System.Globalization;
using System.Text;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Tree;

namespace Ksyrt.Mcp.Listing;

/// <summary>A value as the text of a listing: shortened in a line, whole in <c>get</c>.</summary>
internal static class ValueText
{
    /// <summary>A string longer than this is cut in a listing, and says how much more there is.</summary>
    public const int StringCut = 64;

    /// <summary>Bytes past this many are cut in a listing.</summary>
    public const int BytesCut = 16;

    /// <summary>
    /// Appends the value for a line: numbers, booleans and enums whole, a string quoted and cut at
    /// <see cref="StringCut"/> characters, bytes cut at <see cref="BytesCut"/>; an object has no text.
    /// </summary>
    /// <param name="to">Where to append.</param>
    /// <param name="value">The value read.</param>
    /// <param name="node">The node it was read from, which knows an enum's member names.</param>
    public static void AppendShort(StringBuilder to, KsValue value, KsNode node)
    {
        switch (value.Kind)
        {
            case KsValueKind.Integer:
                to.Append(value.AsInt128().ToString(CultureInfo.InvariantCulture));
                break;
            case KsValueKind.Enum:
                to.Append(value.AsInt128().ToString(CultureInfo.InvariantCulture));
                if (node.EnumName is { } member)
                {
                    to.Append(" (").Append(member).Append(')');
                }

                break;
            case KsValueKind.Float:
                to.Append(value.AsDouble().ToString("R", CultureInfo.InvariantCulture));
                break;
            case KsValueKind.Boolean:
                to.Append(value.AsBoolean() ? "true" : "false");
                break;
            case KsValueKind.String:
                var text = value.AsString();
                var cut = CutPoint(text, StringCut);
                AppendQuoted(to, text.AsSpan(0, cut), ellipsis: cut < text.Length);
                if (cut < text.Length)
                {
                    to.Append(" (+").Append(text.Length - cut).Append(" chars)");
                }

                break;
            case KsValueKind.Bytes:
                AppendBytes(to, value);
                break;
            case KsValueKind.Array:
                to.Append("array");
                break;
            case KsValueKind.Stream:
                to.Append("stream");
                break;
        }
    }

    /// <summary>Appends a string as JSON quotes it, so a control character or a quote cannot break the line.</summary>
    /// <param name="to">Where to append.</param>
    /// <param name="text">The text.</param>
    /// <param name="ellipsis">Whether to end it with <c>...</c> inside the quotes, to show it was cut.</param>
    public static void AppendQuoted(StringBuilder to, ReadOnlySpan<char> text, bool ellipsis = false)
    {
        to.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"':
                    to.Append("\\\"");
                    break;
                case '\\':
                    to.Append("\\\\");
                    break;
                case '\n':
                    to.Append("\\n");
                    break;
                case '\r':
                    to.Append("\\r");
                    break;
                case '\t':
                    to.Append("\\t");
                    break;
                case < ' ':
                    to.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    to.Append(c);
                    break;
            }
        }

        if (ellipsis)
        {
            to.Append("...");
        }

        to.Append('"');
    }

    /// <summary>
    /// Appends a byte value's first <see cref="BytesCut"/> bytes as pairs, and how many more there are.
    /// Reads only those bytes from the input.
    /// </summary>
    /// <param name="to">Where to append.</param>
    /// <param name="value">A bytes value.</param>
    public static void AppendBytes(StringBuilder to, KsValue value)
    {
        if (!value.TryGetByteRange(out var input, out var range))
        {
            // Bytes an expression built have no place in an input; they are small by nature.
            var built = value.ToByteArray();
            HexRows.AppendPairs(to, built.AsSpan(0, Math.Min(BytesCut, built.Length)));
            AppendMore(to, built.Length - BytesCut);
            return;
        }

        var shown = (int)Math.Min(BytesCut, range.Length);
        Span<byte> head = stackalloc byte[BytesCut];
        var filled = 0;
        while (filled < shown)
        {
            var copied = input!.CopyTo(range.Offset + filled, head[filled..shown]);
            if (copied <= 0)
            {
                break;
            }

            filled += copied;
        }

        HexRows.AppendPairs(to, head[..filled]);
        AppendMore(to, range.Length - shown);
    }

    private static void AppendMore(StringBuilder to, long more)
    {
        if (more > 0)
        {
            to.Append(" ... (+").Append(more.ToString(CultureInfo.InvariantCulture)).Append(" bytes)");
        }
    }

    /// <summary>Where to cut <paramref name="text"/> to at most <paramref name="limit"/> characters without splitting a surrogate pair.</summary>
    public static int CutPoint(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text.Length;
        }

        return char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
    }
}
