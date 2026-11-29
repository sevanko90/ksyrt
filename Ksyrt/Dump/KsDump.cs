using System;
using System.Globalization;
using System.Text.Json;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Streams;
using Ksyrt.Tree;

namespace Ksyrt.Dump;

/// <summary>
/// Writes a node and everything under it as JSON in the shape of <c>ksdump --format json</c>, the
/// dump Kaitai's visualizer makes: an object is a JSON object with its <c>seq</c> attributes in order and then its
/// instances, an array is an array, an enum is its member's name (its number when it is no member's),
/// a string is a string, bytes are an array of numbers (<see cref="KsDumpOptions.Bytes"/>), and a node
/// with no value (a false <c>if</c>, no matching case) is <c>null</c>.
///
/// <para>It reads through the node it is given, so a node with a budget (<see cref="KsNode.Budgeted"/>) dumps
/// under that budget: what the budget stops is written as <see cref="KsDumpOptions.PendingMarker"/>, what has not
/// arrived as <see cref="KsDumpOptions.IncompleteMarker"/>, and a node that failed as its error, in a string led by
/// <see cref="KsDumpOptions.ErrorPrefix"/>. Nothing throws out of it for anything in the input or the spec.</para>
///
/// <para>It writes as it walks and builds nothing but what a value needs (a string, a hexadecimal byte string),
/// but a dump looks at everything: the objects and arrays it reaches are kept by the tree as for any
/// read, and an array's walk keeps eight bytes an element. Dumping a multi-gigabyte input is the host's choice.</para>
/// </summary>
public static class KsDump
{
    private const int ChunkSize = 8192;

    /// <summary>Writes <paramref name="node"/> to <paramref name="writer"/> as one JSON value; the writer is not flushed.</summary>
    /// <param name="node">The node to dump; usually a tree's root.</param>
    /// <param name="writer">Where to write.</param>
    /// <param name="options">What to write for nodes with no value and for bytes; null for the defaults.</param>
    public static void Write(KsNode node, Utf8JsonWriter writer, KsDumpOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteNode(node, writer, options ?? new KsDumpOptions());
    }

    /// <summary>Writes the node, and says what its status was: a failed element ends an array's walk, which the array must know.</summary>
    private static KsNodeStatus WriteNode(KsNode node, Utf8JsonWriter writer, KsDumpOptions options)
    {
        var status = node.Status;
        switch (status)
        {
            case KsNodeStatus.Absent:
                writer.WriteNullValue();
                return status;
            case KsNodeStatus.Failed:
                WriteError(node.Error, writer, options);
                return status;
            case KsNodeStatus.Incomplete:
                writer.WriteStringValue(options.IncompleteMarker);
                return status;
            case KsNodeStatus.Pending:
                writer.WriteStringValue(options.PendingMarker);
                return status;
        }

        switch (node.Kind)
        {
            case KsNodeKind.Object:
                WriteObject(node, writer, options);
                break;
            case KsNodeKind.Array:
                WriteArray(node, writer, options);
                break;
            default:
                WriteValue(node, writer, options);
                break;
        }

        return status;
    }

    private static void WriteObject(KsNode node, Utf8JsonWriter writer, KsDumpOptions options)
    {
        writer.WriteStartObject();
        foreach (var child in node.Children)
        {
            writer.WritePropertyName(child.Name);
            WriteNode(child, writer, options);
        }

        writer.WriteEndObject();
    }

    private static void WriteArray(KsNode node, Utf8JsonWriter writer, KsDumpOptions options)
    {
        writer.WriteStartArray();
        long written = 0;
        var failed = false;
        foreach (var element in node.Children)
        {
            failed = WriteNode(element, writer, options) == KsNodeStatus.Failed;
            written++;
        }

        // The enumeration ends where an element cannot be found now: after a failed element, which is the last it gives,
        // or before the first it cannot find. Unless that is the end of the array, that element says why - it is pending
        // or incomplete - and is written as the marker that says so.
        if (!failed && (!node.TryGetCount(out var count) || written < count))
        {
            WriteNode(node[written], writer, options);
        }

        writer.WriteEndArray();
    }

    private static void WriteValue(KsNode node, Utf8JsonWriter writer, KsDumpOptions options)
    {
        var evaluation = node.ReadValue();
        switch (evaluation.Status)
        {
            case ExpressionStatus.Failed:
                writer.WriteStringValue(options.ErrorPrefix + " " + evaluation.Failure);
                return;
            case ExpressionStatus.Incomplete:
                writer.WriteStringValue(options.IncompleteMarker);
                return;
            case ExpressionStatus.Pending:
                writer.WriteStringValue(options.PendingMarker);
                return;
        }

        var value = evaluation.Result;
        switch (value.Kind)
        {
            case KsValueKind.Integer:
                WriteInteger(value, writer);
                break;
            case KsValueKind.Enum:
                if (value.EnumDefinition is Attributes.EnumDefinition definition && definition.NameOf(value.AsInt128()) is { } name)
                {
                    writer.WriteStringValue(name);
                }
                else
                {
                    WriteInteger(value, writer);
                }

                break;
            case KsValueKind.Float:
                WriteFloat(value.AsDouble(), writer);
                break;
            case KsValueKind.Boolean:
                writer.WriteBooleanValue(value.AsBoolean());
                break;
            case KsValueKind.String:
                writer.WriteStringValue(value.AsString());
                break;
            case KsValueKind.Bytes:
                WriteBytes(value, writer, options);
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static void WriteInteger(KsValue value, Utf8JsonWriter writer)
    {
        if (value.TryGetInt64(out var signed))
        {
            writer.WriteNumberValue(signed);
        }
        else if (value.TryGetUInt64(out var unsigned))
        {
            writer.WriteNumberValue(unsigned);
        }
        else
        {
            writer.WriteRawValue(value.AsInt128().ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>A number, or for the values JSON has no number for, the strings Ruby's JSON and YAML give them.</summary>
    private static void WriteFloat(double number, Utf8JsonWriter writer)
    {
        if (double.IsNaN(number))
        {
            writer.WriteStringValue("NaN");
        }
        else if (double.IsPositiveInfinity(number))
        {
            writer.WriteStringValue("Infinity");
        }
        else if (double.IsNegativeInfinity(number))
        {
            writer.WriteStringValue("-Infinity");
        }
        else
        {
            writer.WriteNumberValue(number);
        }
    }

    private static void WriteBytes(KsValue value, Utf8JsonWriter writer, KsDumpOptions options)
    {
        if (!value.TryGetByteRange(out var input, out var range))
        {
            // Bytes that are not a range of an input: a computed array, small by nature.
            WriteBytes(value.ToByteArray(), writer, options);
            return;
        }

        if (options.Bytes == KsDumpBytes.Hexadecimal)
        {
            WriteBytes(Gather(input!, range), writer, options);
            return;
        }

        writer.WriteStartArray();
        var at = range.Offset;
        var end = range.Offset + range.Length;
        while (at < end)
        {
            var run = input!.GetContiguousSpan(at, (int)Math.Min(end - at, ChunkSize));
            if (run.IsEmpty)
            {
                break;
            }

            foreach (var one in run)
            {
                writer.WriteNumberValue(one);
            }

            at += run.Length;
        }

        writer.WriteEndArray();
    }

    private static void WriteBytes(byte[] bytes, Utf8JsonWriter writer, KsDumpOptions options)
    {
        if (options.Bytes == KsDumpBytes.Hexadecimal)
        {
            writer.WriteStringValue(Convert.ToHexStringLower(bytes));
            return;
        }

        writer.WriteStartArray();
        foreach (var one in bytes)
        {
            writer.WriteNumberValue(one);
        }

        writer.WriteEndArray();
    }

    private static byte[] Gather(IBinaryInput input, ByteRange range)
    {
        var bytes = new byte[range.Length];
        var got = 0;
        while (got < bytes.Length)
        {
            var copied = input.CopyTo(range.Offset + got, bytes.AsSpan(got));
            if (copied <= 0)
            {
                break;
            }

            got += copied;
        }

        return got == bytes.Length ? bytes : bytes[..got];
    }

    private static void WriteError(KsError? error, Utf8JsonWriter writer, KsDumpOptions options)
        => writer.WriteStringValue(error is null ? options.ErrorPrefix : $"{options.ErrorPrefix} {error.Code}: {error.Message}");
}
