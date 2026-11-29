using System;
using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Ksyrt.Budgets;
using Ksyrt.Types;
using Ksyrt.Expressions;
using Ksyrt.Tree;

namespace Ksyrt.Dump;

/// <summary>
/// Writes a node and everything under it as JSON in the shape of <c>ksdump --format json</c>, the dump
/// Kaitai's visualizer makes: an object is a JSON object whose members - <c>seq</c> attributes, instances and
/// the type's parameters together - are in alphabetical order by name, and a node with no value (a false <c>if</c>, no matching
/// case) is left out of its object (and is <c>null</c> as an element of an array). Integers and booleans
/// are numbers and booleans, a string is a string, an enum is its member's name written as the enum's name, an
/// underscore and the member's (<c>block_type_extension</c>), or the number when no member has it, and
/// bytes are one string of upper-case hexadecimal pairs separated by spaces (<c>"4D 5A"</c>, empty for no bytes).
/// A floating-point value that JSON has no number for is a string (<c>"NaN"</c>, <c>"Infinity"</c>,
/// <c>"-Infinity"</c>).
///
/// <para>It reads through the node it is given, so a node with a budget (<see cref="KsNode.Budgeted"/>) dumps
/// under that budget: what the budget stops is written as <see cref="KsDumpOptions.PendingMarker"/>, what has not
/// arrived as <see cref="KsDumpOptions.IncompleteMarker"/>, and a node that failed as its error, in a string led by
/// <see cref="KsDumpOptions.ErrorPrefix"/>. Nothing throws out of it for anything in the input or the spec.</para>
///
/// <para>It writes as it walks, and builds only what a value or an object needs: an object's members are sorted
/// before they are written, and bytes are made into one string, three characters a byte. A dump looks at
/// everything: the objects and arrays it reaches are kept by the tree as for any read, and an array's walk keeps eight
/// bytes an element. Dumping a multi-gigabyte input is the host's choice.</para>
/// </summary>
public static class KsDump
{
    private const int ChunkSize = 8192;
    private const string HexDigits = "0123456789ABCDEF";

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
        => WriteNode(node, node.Status, writer, options);

    private static KsNodeStatus WriteNode(KsNode node, KsNodeStatus status, Utf8JsonWriter writer, KsDumpOptions options)
    {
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
            case KsNodeKind.Object when node.TryGetObject() is { } owner:
                WriteObject(owner, node.Tree!, node.Budget, writer, options);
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

    /// <summary>One member of an object as it is written: a <c>seq</c> attribute or instance, or a parameter.</summary>
    private readonly record struct Member(int Place, int Parameter);

    private static void WriteObject(KsObject owner, KsTree tree, KsBudget? budget, Utf8JsonWriter writer, KsDumpOptions options)
    {
        // ksdump writes every member - seq attributes, instances and parameters - by name, in order.
        var definition = owner.Definition;
        var attributes = definition.Seq.Count + definition.Instances.Count;
        var count = attributes + definition.Params.Count;
        var members = ArrayPool<Member>.Shared.Rent(count);
        var names = ArrayPool<string>.Shared.Rent(count);
        try
        {
            for (var place = 0; place < attributes; place++)
            {
                members[place] = new Member(place, -1);
                names[place] = place < definition.Seq.Count ? definition.Seq[place].Name : definition.Instances[place - definition.Seq.Count].Name;
            }

            for (var parameter = 0; parameter < definition.Params.Count; parameter++)
            {
                members[attributes + parameter] = new Member(-1, parameter);
                names[attributes + parameter] = definition.Params[parameter].Name;
            }

            Array.Sort(names, members, 0, count, StringComparer.Ordinal);
            writer.WriteStartObject();
            for (var i = 0; i < count; i++)
            {
                if (members[i].Parameter >= 0)
                {
                    var evaluation = owner.ReadSlot(Slots.Make(Slots.Param, members[i].Parameter));
                    if (evaluation.IsDone && evaluation.Result.Kind == KsValueKind.None)
                    {
                        continue;
                    }

                    writer.WritePropertyName(names[i]);
                    WriteEvaluation(evaluation, tree, budget, writer, options);
                }
                else
                {
                    var child = new KsNode(tree, owner, members[i].Place, budget);
                    var status = child.Status;
                    if (status != KsNodeStatus.Absent)
                    {
                        writer.WritePropertyName(names[i]);
                        WriteNode(child, status, writer, options);
                    }
                }
            }

            writer.WriteEndObject();
        }
        finally
        {
            ArrayPool<Member>.Shared.Return(members);
            ArrayPool<string>.Shared.Return(names, clearArray: true);
        }
    }

    /// <summary>A value that is not a node's: a parameter's, which may be an object or an array of values.</summary>
    private static void WriteEvaluation(KsEvaluation evaluation, KsTree tree, KsBudget? budget, Utf8JsonWriter writer, KsDumpOptions options)
    {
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
            case KsValueKind.Object when value.AsObject() is KsObject owner:
                WriteObject(owner, tree, budget, writer, options);
                break;
            case KsValueKind.Array:
                var elements = value.AsArray();
                writer.WriteStartArray();
                for (long i = 0; ; i++)
                {
                    var element = elements.ElementAt(i);
                    if (element.Status == ExpressionStatus.Failed)
                    {
                        break;
                    }

                    WriteEvaluation(element, tree, budget, writer, options);
                    if (!element.IsDone)
                    {
                        break;
                    }
                }

                writer.WriteEndArray();
                break;
            default:
                WriteScalar(value, writer);
                break;
        }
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

        WriteScalar(evaluation.Result, writer);
    }

    private static void WriteScalar(KsValue value, Utf8JsonWriter writer)
    {
        switch (value.Kind)
        {
            case KsValueKind.Integer:
                WriteInteger(value, writer);
                break;
            case KsValueKind.Enum:
                if (value.EnumDefinition is Attributes.EnumDefinition definition && definition.NameOf(value.AsInt128()) is { } name)
                {
                    writer.WriteStringValue(definition.Name + "_" + name);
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
                WriteBytes(value, writer);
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

    /// <summary>Bytes as one string of hexadecimal pairs in upper case, separated by spaces, built in a pooled buffer.</summary>
    private static void WriteBytes(KsValue value, Utf8JsonWriter writer)
    {
        if (!value.TryGetByteRange(out var input, out var range))
        {
            // Bytes that are not a range of an input: a computed array, small by nature.
            WriteHexadecimal(value.ToByteArray(), writer);
            return;
        }

        var length = range.Length;
        if (length == 0)
        {
            writer.WriteStringValue(string.Empty);
            return;
        }

        var text = ArrayPool<char>.Shared.Rent(checked((int)(length * 3 - 1)));
        try
        {
            var chunk = ArrayPool<byte>.Shared.Rent(ChunkSize);
            try
            {
                long done = 0;
                var at = 0;
                while (done < length)
                {
                    var run = input!.GetContiguousSpan(range.Offset + done, (int)Math.Min(length - done, ChunkSize));
                    if (run.IsEmpty)
                    {
                        break;
                    }

                    foreach (var one in run)
                    {
                        if (at > 0)
                        {
                            text[at++] = ' ';
                        }

                        text[at++] = HexDigits[one >> 4];
                        text[at++] = HexDigits[one & 15];
                    }

                    done += run.Length;
                }

                writer.WriteStringValue(text.AsSpan(0, at));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(chunk);
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(text);
        }
    }

    private static void WriteHexadecimal(byte[] bytes, Utf8JsonWriter writer)
    {
        var text = new char[Math.Max(0, bytes.Length * 3 - 1)];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i > 0)
            {
                text[(i * 3) - 1] = ' ';
            }

            text[i * 3] = HexDigits[bytes[i] >> 4];
            text[(i * 3) + 1] = HexDigits[bytes[i] & 15];
        }

        writer.WriteStringValue(text);
    }

    private static void WriteError(KsError? error, Utf8JsonWriter writer, KsDumpOptions options)
        => writer.WriteStringValue(error is null ? options.ErrorPrefix : $"{options.ErrorPrefix} {error.Code}: {error.Message}");
}
