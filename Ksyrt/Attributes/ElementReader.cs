using System;
using System.Buffers;
using System.Linq;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Attributes;

/// <summary>
/// Places and reads one element of an attribute: the code that knows what each shape is made of.
/// Placing finds where an element ends from its start, asking of its bytes only that they are
/// there (and, for a terminated string or an unsized user type, scanning to find the end); reading
/// decodes a placed element's value. Both are pure functions of the bytes and the spec - an element
/// placed twice is placed identically - and neither throws: a result is a placement or value state
/// (final) or incomplete (not yet, ask again after the input grows).
/// </summary>
internal static class ElementReader
{
    /// <summary>One-byte terminators, so comparing against one is a span over a shared array.</summary>
    private static readonly byte[][] SingleBytes = Enumerable.Range(0, 256).Select(value => new[] { (byte)value }).ToArray();

    private static readonly Shape RawBytes = new() { Kind = ShapeKind.Bytes, Type = KsType.Bytes, Text = "bytes" };

    /// <summary>The first bit at or after <paramref name="bits"/> that starts a byte.</summary>
    public static long AlignUp(long bits) => (bits + 7) & ~7L;

    /// <summary>
    /// Whether an element that failed to place can still be read as the object it is: it is a user
    /// type read from where it starts (not sized, so not a window that is not there), and it failed
    /// somewhere inside, not because the attributes before it did. What the way Kaitai's own web IDE
    /// shows a partial parse needs: the attributes of the object that did read.
    /// </summary>
    public static bool IsPartiallyReadable(ElementPlan element, Placement failed)
        => failed.State == PlacementState.Failed
           && failed.FailedInside
           && element is { Switch: null, Shape.Kind: ShapeKind.User, SizeMode: SizeMode.None, Terminator: < 0 };

    /// <summary>
    /// Evaluates an <c>if</c>: null when it came out, with <paramref name="holds"/> its answer;
    /// otherwise the placement to give instead (not arrived, or failed).
    /// </summary>
    public static Placement? CheckCondition(KsExpression condition, EvaluationContext context, long atBits, out bool holds)
    {
        holds = false;
        var evaluation = context.Evaluate(condition);
        switch (evaluation.Status)
        {
            case ExpressionStatus.Done:
                holds = evaluation.Result.AsBoolean();
                return null;
            case ExpressionStatus.Incomplete or ExpressionStatus.Pending:
                return Placement.Waiting(evaluation.Status);
            default:
                return Placement.Failed(atBits, KsObject.ErrorOf(evaluation, "The 'if' could not be evaluated."));
        }
    }

    /// <summary>Whether a switch on <paramref name="on"/> takes the case keyed <paramref name="key"/>: equal values, an enum value equal to its number.</summary>
    public static bool SwitchMatches(KsValue on, KsValue key)
    {
        if (on.Kind == KsValueKind.Enum != (key.Kind == KsValueKind.Enum)
            && on.Kind is KsValueKind.Enum or KsValueKind.Integer && key.Kind is KsValueKind.Enum or KsValueKind.Integer)
        {
            return on.AsInt128() == key.AsInt128();
        }

        return on.Equals(key);
    }

    /// <summary>
    /// Places one element that starts at <paramref name="startBits"/> (bits from the start of the
    /// input) in <paramref name="io"/>.
    /// </summary>
    /// <param name="owner">The object the attribute belongs to.</param>
    /// <param name="plan">The attribute.</param>
    /// <param name="element">How its elements are placed.</param>
    /// <param name="io">The stream it is read from.</param>
    /// <param name="startBits">Where the element starts.</param>
    /// <param name="context">Where its expressions are evaluated; its <see cref="EvaluationContext.Index"/> is the element's.</param>
    /// <param name="children">Where the user-type object of the element is kept.</param>
    /// <param name="index">The element's number (0 for an attribute that does not repeat).</param>
    public static Placement Place(KsObject owner, AttributePlan plan, ElementPlan element, KsStream io, long startBits, EvaluationContext? context, IChildCache children, long index)
    {
        var shape = element.Shape;
        if (element.Switch is { } choice)
        {
            var stopped = ChooseShape(choice, context!, startBits, out shape);
            if (stopped is { } stoppedPlacement)
            {
                return stoppedPlacement;
            }

            if (shape is null)
            {
                if (element.SizeMode == SizeMode.None && element.Contents is null)
                {
                    return Placement.Absent(startBits);
                }

                shape = RawBytes;
            }
        }

        switch (shape!.Kind)
        {
            case ShapeKind.Integer or ShapeKind.Float:
                var aligned = AlignUp(startBits);
                return Require(io, aligned >> 3, shape.Width, aligned) ?? Placement.Placed(aligned, aligned + (shape.Width * 8L), -1, shape);
            case ShapeKind.Bits:
                var endBits = startBits + shape.Bits;
                return Require(io, startBits >> 3, ((endBits + 7) >> 3) - (startBits >> 3), startBits) ?? Placement.Placed(startBits, endBits, -1, shape);
            case ShapeKind.User:
                return PlaceUser(owner, plan, element, shape, io, startBits, context!, children, index);
            default:
                return PlaceBytes(element, shape, io, startBits, context!);
        }
    }

    /// <summary>Reads the value of an element that has been placed, and checks it against the attribute's <c>valid</c>.</summary>
    public static ValueState ReadValidated(KsObject owner, AttributePlan plan, ElementPlan element, KsStream io, in Placement placement, EvaluationContext? context, IChildCache children, long index, out KsValue value, out KsError? error)
    {
        context?.Index = index >= 0 && plan.Repeat != RepeatKind.None ? index : -1;
        var state = Read(owner, plan, element, io, placement, context, children, index, out value, out error);
        if (state != ValueState.Done)
        {
            return state;
        }

        if (plan.Enum is not null && value.Kind == KsValueKind.Integer)
        {
            value = KsValue.FromEnum(plan.Enum, value);
        }

        if (element.Contents is { } contents && !ContentsMatch(io.Input, placement, contents))
        {
            error = ValidationPlan.Failure(ValidKind.Equal, "bytes", $"the bytes at {placement.StartByte} are not the expected contents ({contents.Length} bytes).");
            value = default;
            return ValueState.Failed;
        }

        if (plan.Valid is { } valid)
        {
            var checkedState = Validate(plan, valid, value, context!, out error);
            if (checkedState != ValueState.Done)
            {
                value = default;
            }

            return checkedState;
        }

        return ValueState.Done;
    }

    /// <summary>Reads the value of an element that has been placed.</summary>
    public static ValueState Read(KsObject owner, AttributePlan plan, ElementPlan element, KsStream io, in Placement placement, EvaluationContext? context, IChildCache children, long index, out KsValue value, out KsError? error)
    {
        value = default;
        error = null;
        var shape = placement.Shape ?? element.Shape;
        if (shape is null)
        {
            error = KsError.Spec("The element has no type to read.");
            return ValueState.Failed;
        }

        switch (shape.Kind)
        {
            case ShapeKind.Integer:
                return ReadInteger(owner, shape, io, placement, out value, out error);
            case ShapeKind.Float:
                return ReadFloat(owner, shape, io, placement, out value, out error);
            case ShapeKind.Bits:
                return ReadBits(owner, shape, io, placement, plan.Enum is null, out value, out error);
            case ShapeKind.User:
                var child = GetChild(owner, element, shape, io, placement, context!, children, index, out var stopped);
                if (child is null)
                {
                    error = stopped?.Error;
                    return stopped?.State switch
                    {
                        PlacementState.Incomplete => ValueState.Incomplete,
                        PlacementState.Pending => ValueState.Pending,
                        _ => ValueState.Failed,
                    };
                }

                value = KsValue.FromObject(child);
                return ValueState.Done;
            default:
                return ReadBytesOrString(owner, plan, element, shape, io, placement, context, children, index, out value, out error);
        }
    }

    private static Placement? ChooseShape(SwitchPlan plan, EvaluationContext context, long atBits, out Shape? shape)
    {
        shape = null;
        var on = context.Evaluate(plan.On);
        if (!on.IsDone)
        {
            return StopFor(on, atBits, "The 'switch-on' could not be evaluated.");
        }

        var before = context.On;
        context.On = on.Result;
        try
        {
            for (var i = 0; i < plan.Keys.Length; i++)
            {
                var key = context.Evaluate(plan.Keys[i]);
                if (!key.IsDone)
                {
                    return StopFor(key, atBits, "A case of the switch could not be evaluated.");
                }

                if (SwitchMatches(on.Result, key.Result))
                {
                    shape = plan.Shapes[i];
                    return null;
                }
            }
        }
        finally
        {
            context.On = before;
        }

        shape = plan.Else;
        return null;
    }

    private static Placement StopFor(KsEvaluation evaluation, long atBits, string fallback)
        => evaluation.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending
            ? Placement.Waiting(evaluation.Status)
            : Placement.Failed(atBits, KsObject.ErrorOf(evaluation, fallback));

    /// <summary>Null when the bytes are there; otherwise the placement to give: not arrived, or the end of stream.</summary>
    private static Placement? Require(KsStream io, long byteOffset, long count, long atBits)
    {
        switch (io.CanRead(byteOffset, count))
        {
            case ReadStatus.Done:
                return null;
            case ReadStatus.Incomplete:
                return Placement.NotArrived;
            default:
                return Placement.Failed(atBits, EndOfStream(io, byteOffset, count));
        }
    }

    private static KsError EndOfStream(KsStream io, long byteOffset, long count)
    {
        if (io.Input is ProcessedInput { Fault: { } fault })
        {
            return ProcessPlan.Failed(fault);
        }

        var limit = io.Size(out var size) == ReadStatus.Done ? io.Start + size : io.Input.AvailableLength;
        var available = Math.Max(0, Math.Min(limit, io.Input.AvailableLength) - byteOffset);
        return KsError.EndOfStream($"requested {count} bytes, but only {available} bytes available");
    }

    private static Placement PlaceBytes(ElementPlan element, Shape shape, KsStream io, long startBits, EvaluationContext context)
    {
        if (element.Contents is { } contents)
        {
            return PlaceSized(shape, io, startBits, contents.Length);
        }

        switch (element.SizeMode)
        {
            case SizeMode.Expression:
                var stopped = EvaluateSize(element, context, startBits, out var size);
                return stopped ?? PlaceSized(shape, io, startBits, size);
            case SizeMode.ToEnd:
                return PlaceToEnd(shape, io, startBits);
        }

        return PlaceTerminated(element, shape, io, startBits);
    }

    /// <summary>Places bytes that run to a terminator (or a <c>strz</c>'s zero) with no size to say where.</summary>
    private static Placement PlaceTerminated(ElementPlan element, Shape shape, KsStream io, long startBits)
    {
        var aligned = AlignUp(startBits);
        var stream = io;
        stream.Seek((aligned >> 3) - io.Start);
        ReadStatus status;
        ByteRange range;
        if (shape.Kind == ShapeKind.Strz && element.Terminator < 0)
        {
            if (element.Encoding is null)
            {
                return Placement.Failed(aligned, KsError.Spec(element.EncodingProblem ?? "A string needs an encoding."));
            }

            status = stream.ReadStrz(element.Encoding, element.IncludeTerminator, element.ConsumeTerminator, element.EndOfStreamIsError, out range);
        }
        else if (element.Terminator >= 0 || shape.Kind == ShapeKind.Strz)
        {
            status = stream.ReadBytesTerm((byte)Math.Max(element.Terminator, 0), element.IncludeTerminator, element.ConsumeTerminator, element.EndOfStreamIsError, out range);
        }
        else
        {
            return Placement.Failed(aligned, KsError.Spec("The attribute has no size, no 'size-eos' and no terminator."));
        }

        return status switch
        {
            ReadStatus.Done => Placement.Placed(aligned, stream.Offset * 8, range.Length, shape),
            ReadStatus.Incomplete => Placement.NotArrived,
            ReadStatus.Pending => Placement.Deferred,
            _ => Placement.Failed(aligned, KsError.EndOfStream("the terminator was not found before the end of the stream")),
        };
    }

    private static Placement PlaceSized(Shape shape, KsStream io, long startBits, long size)
    {
        var aligned = AlignUp(startBits);
        if (size > long.MaxValue / 16)
        {
            return Placement.Failed(aligned, KsError.Expression($"The size {size} is not a size anything has."));
        }

        return Require(io, aligned >> 3, size, aligned) ?? Placement.Placed(aligned, aligned + (size * 8), size, shape);
    }

    private static Placement PlaceToEnd(Shape shape, KsStream io, long startBits)
    {
        var aligned = AlignUp(startBits);
        var stream = io;
        stream.Seek((aligned >> 3) - io.Start);
        return stream.ReadBytesFull(out var range) switch
        {
            ReadStatus.Done => Placement.Placed(aligned, range.End * 8, range.Length, shape),
            ReadStatus.Incomplete => Placement.NotArrived,
            ReadStatus.Pending => Placement.Deferred,
            _ => Placement.Failed(aligned, KsError.EndOfStream("the stream ends before the position the attribute starts at")),
        };
    }

    /// <summary>Evaluates a <c>size</c>: null when it came out in <paramref name="size"/>; otherwise the placement to give.</summary>
    private static Placement? EvaluateSize(ElementPlan element, EvaluationContext context, long atBits, out long size)
    {
        size = 0;
        var evaluation = context.Evaluate(element.SizeExpression!);
        if (!evaluation.IsDone)
        {
            return StopFor(evaluation, atBits, "The 'size' could not be evaluated.");
        }

        if (!evaluation.Result.TryGetInt64(out size) || size < 0)
        {
            return Placement.Failed(atBits, KsError.Expression($"The 'size' ({evaluation.Result}) is not a size."));
        }

        return null;
    }

    private static Placement PlaceUser(KsObject owner, AttributePlan plan, ElementPlan element, Shape shape, KsStream io, long startBits, EvaluationContext context, IChildCache children, long index)
    {
        switch (element.SizeMode)
        {
            case SizeMode.Expression:
                var stopped = EvaluateSize(element, context, startBits, out var size);
                return stopped ?? PlaceSized(shape, io, startBits, size);
            case SizeMode.ToEnd:
                return PlaceToEnd(shape, io, startBits);
        }

        if (element.Terminator >= 0)
        {
            // Bytes up to a terminator, parsed as the type in a stream of their own.
            return PlaceTerminated(element, shape, io, startBits);
        }

        var provisional = Placement.Placed(startBits, startBits, -1, shape);
        var child = GetChild(owner, element, shape, io, provisional, context, children, index, out var stop);
        if (child is null)
        {
            return stop!.Value;
        }

        var end = child.PlaceAll();
        return end.State switch
        {
            PlacementState.Incomplete => Placement.NotArrived,
            PlacementState.Pending => Placement.Deferred,
            PlacementState.Failed => Placement.FailedWithin(startBits, end.Error!),
            _ => Placement.Placed(startBits, end.EndBits, -1, shape),
        };
    }

    /// <summary>
    /// The object of a user-typed element, made when first asked for and kept: over a window of the
    /// stream when the attribute has a size, over the stream itself from where the element starts
    /// when it has not. Null with <paramref name="stopped"/> when its arguments could not be evaluated.
    /// </summary>
    internal static KsObject? GetChild(KsObject owner, ElementPlan element, Shape shape, KsStream io, in Placement placement, EvaluationContext context, IChildCache children, long index, out Placement? stopped)
    {
        stopped = null;
        var existing = children.FindChild(index);
        if (existing is not null)
        {
            return existing;
        }

        var user = shape.User!;
        var arguments = shape.Arguments.Length == 0 ? [] : new KsValue[shape.Arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            var evaluation = context.Evaluate(shape.Arguments[i]);
            if (!evaluation.IsDone)
            {
                stopped = StopFor(evaluation, placement.StartBits, "An argument of the type could not be evaluated.");
                return null;
            }

            arguments[i] = evaluation.Result;
        }

        // _parent and _root are passed between the types of one spec, never into another spec's.
        var crossesSpecs = !ReferenceEquals(user.Compiled, owner.Definition.Compiled);
        KsObject? parent = crossesSpecs ? null : owner;
        if (element.HasNoParent)
        {
            parent = null;
        }
        else if (element.ParentExpression is { } parentExpression)
        {
            var evaluation = context.Evaluate(parentExpression);
            if (!evaluation.IsDone)
            {
                stopped = StopFor(evaluation, placement.StartBits, "The 'parent' could not be evaluated.");
                return null;
            }

            parent = evaluation.Result.Kind == KsValueKind.Object ? evaluation.Result.AsObject() as KsObject : null;
        }

        var attributePlan = children.Attribute.GetPlan();
        var elementIndex = attributePlan.Repeat == RepeatKind.None ? -1 : index;
        var scratch = children is TransientChildren or ScratchMemo;
        var childIo = io;
        var startBits = placement.StartBits;
        if (attributePlan.Process is not null)
        {
            // The object reads what the processor made of the raw bytes, from their first byte.
            var state = ProcessedStreams.Resolve(owner, attributePlan, element, shape, io, placement, context, children, index, out var decoded, out var processError);
            if (state != ValueState.Done)
            {
                stopped = state switch
                {
                    ValueState.Incomplete => Placement.NotArrived,
                    ValueState.Pending => Placement.Deferred,
                    _ => Placement.Failed(placement.StartBits, processError ?? KsError.Spec("The bytes could not be decoded.")),
                };
                return null;
            }

            childIo = new KsStream(decoded!);
            startBits = 0;
        }
        else if (element.SizeMode != SizeMode.None || element.Terminator >= 0)
        {
            var length = ValueLengthOf(element, shape, io.Input, placement);
            childIo = io.Window(new ByteRange(placement.StartBits >> 3, length));
        }

        if (scratch)
        {
            // A walk moves one object per level from element to element, rather than making one for each.
            var recycled = children is TransientChildren transient ? transient.Element : ((ScratchMemo)children).Spare;
            if (recycled is not null && ReferenceEquals(recycled.Definition, user))
            {
                recycled.ResetTo(parent, childIo, startBits, arguments, elementIndex);
                return children.AddChild(index, recycled);
            }
        }

        var made = new KsObject(user, owner.Tree, parent, childIo, startBits, arguments, owner, children.Attribute, elementIndex, scratch, crossesSpecs ? null : owner.Root, isRoot: crossesSpecs && user.LexicalParent is null);
        return children.AddChild(index, made);
    }

    private static ValueState ReadInteger(KsObject owner, Shape shape, KsStream io, in Placement placement, out KsValue value, out KsError? error)
    {
        value = default;
        error = null;
        var little = shape.Endian == Endian.Little;
        if (shape.Width > 1 && shape.Endian == Endian.Inherit)
        {
            var state = owner.GetEndian(out little, out error);
            if (state != ValueState.Done)
            {
                return state;
            }
        }

        var stream = owner.StreamAt(io, placement.StartBits);
        ReadStatus status;
        switch (shape.Width, shape.Signed)
        {
            case (1, false):
                status = stream.ReadU1(out var u1);
                value = KsValue.FromUInt64(u1);
                break;
            case (1, true):
                status = stream.ReadS1(out var s1);
                value = KsValue.FromInt64(s1);
                break;
            case (2, false):
                status = little ? stream.ReadU2Le(out var u2) : stream.ReadU2Be(out u2);
                value = KsValue.FromUInt64(u2);
                break;
            case (2, true):
                status = little ? stream.ReadS2Le(out var s2) : stream.ReadS2Be(out s2);
                value = KsValue.FromInt64(s2);
                break;
            case (4, false):
                status = little ? stream.ReadU4Le(out var u4) : stream.ReadU4Be(out u4);
                value = KsValue.FromUInt64(u4);
                break;
            case (4, true):
                status = little ? stream.ReadS4Le(out var s4) : stream.ReadS4Be(out s4);
                value = KsValue.FromInt64(s4);
                break;
            case (8, false):
                status = little ? stream.ReadU8Le(out var u8) : stream.ReadU8Be(out u8);
                value = KsValue.FromUInt64(u8);
                break;
            default:
                status = little ? stream.ReadS8Le(out var s8) : stream.ReadS8Be(out s8);
                value = KsValue.FromInt64(s8);
                break;
        }

        return Finish(status, ref value, ref error, io, placement);
    }

    private static ValueState ReadFloat(KsObject owner, Shape shape, KsStream io, in Placement placement, out KsValue value, out KsError? error)
    {
        value = default;
        error = null;
        var state = owner.GetEndian(out var little, out error);
        if (shape.Endian != Endian.Inherit)
        {
            little = shape.Endian == Endian.Little;
        }
        else if (state != ValueState.Done)
        {
            return state;
        }

        error = null;
        var stream = owner.StreamAt(io, placement.StartBits);
        ReadStatus status;
        if (shape.Width == 4)
        {
            status = little ? stream.ReadF4Le(out var f4) : stream.ReadF4Be(out f4);
            value = KsValue.FromDouble(f4);
        }
        else
        {
            status = little ? stream.ReadF8Le(out var f8) : stream.ReadF8Be(out f8);
            value = KsValue.FromDouble(f8);
        }

        return Finish(status, ref value, ref error, io, placement);
    }

    private static ValueState ReadBits(KsObject owner, Shape shape, KsStream io, in Placement placement, bool allowBoolean, out KsValue value, out KsError? error)
    {
        value = default;
        error = null;
        var stream = owner.StreamAt(io, placement.StartBits, shape.BitsLittleEndian);
        var status = shape.BitsLittleEndian ? stream.ReadBitsIntLe(shape.Bits, out var bits) : stream.ReadBitsIntBe(shape.Bits, out bits);
        value = allowBoolean && shape.Type.Kind == KsTypeKind.Boolean ? KsValue.FromBoolean(bits != 0) : KsValue.FromUInt64(bits);
        return Finish(status, ref value, ref error, io, placement);
    }

    private static ValueState Finish(ReadStatus status, ref KsValue value, ref KsError? error, KsStream io, in Placement placement)
    {
        switch (status)
        {
            case ReadStatus.Done:
                return ValueState.Done;
            case ReadStatus.Incomplete:
                value = default;
                return ValueState.Incomplete;
            case ReadStatus.Pending:
                value = default;
                return ValueState.Pending;
            default:
                value = default;
                error = EndOfStream(io, placement.StartByte, placement.EndByte - placement.StartByte);
                return ValueState.Failed;
        }
    }

    private static ValueState ReadBytesOrString(KsObject owner, AttributePlan plan, ElementPlan element, Shape shape, KsStream io, in Placement placement, EvaluationContext? context, IChildCache children, long index, out KsValue value, out KsError? error)
    {
        value = default;
        error = null;
        var input = io.Input;
        var offset = placement.StartByte;
        long length;
        if (plan.Process is not null)
        {
            // What is read is what the processor made of the raw bytes, which are the decoded input's own.
            var state = ProcessedStreams.Resolve(owner, plan, element, shape, io, placement, context!, children, index, out var decoded, out error);
            if (state != ValueState.Done)
            {
                return state;
            }

            input = decoded!;
            offset = 0;
            length = input.AvailableLength;
        }
        else
        {
            length = ValueLengthOf(element, shape, input, placement);
        }

        var range = new ByteRange(offset, length);
        if (shape.Kind is ShapeKind.Bytes)
        {
            value = KsValue.FromByteRange(input, range);
            return ValueState.Done;
        }

        if (element.Encoding is null)
        {
            error = KsError.Spec(element.EncodingProblem ?? "A string needs an encoding.");
            return ValueState.Failed;
        }

        if (length > int.MaxValue)
        {
            error = KsError.Expression("The string is longer than a string can be.");
            return ValueState.Failed;
        }

        if (!KsBudget.TrySpendBytes(length))
        {
            return ValueState.Pending;
        }

        value = KsValue.FromString(element.Encoding.Decode(input, range));
        return ValueState.Done;
    }

    /// <summary>
    /// The length of the value of a sized element after <c>pad-right</c> and <c>terminator</c> have
    /// trimmed it: what Kaitai's <c>bytes_strip_right</c> and then <c>bytes_terminate</c> leave of
    /// the bytes, as the length of the prefix that remains. With <c>include</c> and a pad equal to
    /// the terminator, the padding is not stripped first: it would strip the terminator the value is
    /// to include.
    /// </summary>
    internal static long ValueLengthOf(ElementPlan element, Shape shape, IBinaryInput input, in Placement placement)
    {
        var length = placement.ValueLength;
        if (element.SizeMode == SizeMode.None && element.Contents is null)
        {
            return length;
        }

        ReadOnlySpan<byte> terminator = default;
        if (element.Terminator >= 0)
        {
            terminator = SingleBytes[element.Terminator];
        }
        else if (shape.Kind == ShapeKind.Strz)
        {
            terminator = element.Encoding is { } encoding ? encoding.Terminator : SingleBytes[0];
        }

        if (element.PadRight < 0 && terminator.IsEmpty)
        {
            return length;
        }

        var offset = placement.StartByte;
        if (element.PadRight >= 0 && !(element.IncludeTerminator && terminator.Length == 1 && terminator[0] == element.PadRight))
        {
            length = StripRight(input, offset, length, (byte)element.PadRight);
        }

        return terminator.IsEmpty ? length : Terminate(input, offset, length, terminator, element.IncludeTerminator);
    }

    private static long StripRight(IBinaryInput input, long offset, long length, byte pad)
    {
        Span<byte> chunk = stackalloc byte[256];
        while (length > 0)
        {
            var take = (int)Math.Min(length, chunk.Length);
            if (input.CopyTo(offset + length - take, chunk[..take]) < take)
            {
                break;
            }

            var keep = take;
            while (keep > 0 && chunk[keep - 1] == pad)
            {
                keep--;
            }

            length -= take - keep;
            if (keep > 0)
            {
                break;
            }
        }

        return length;
    }

    /// <summary>Where the first whole unit of <paramref name="terminator"/> bytes equal to it starts, counted in units from the start, and the prefix up to there (with it when included).</summary>
    private static long Terminate(IBinaryInput input, long offset, long length, ReadOnlySpan<byte> terminator, bool include)
    {
        var unit = terminator.Length;
        if (unit == 1)
        {
            long scanned = 0;
            while (scanned < length)
            {
                var span = input.GetContiguousSpan(offset + scanned, (int)Math.Min(length - scanned, int.MaxValue));
                if (span.IsEmpty)
                {
                    break;
                }

                var found = span.IndexOf(terminator[0]);
                if (found >= 0)
                {
                    return scanned + found + (include ? 1 : 0);
                }

                scanned += span.Length;
            }

            return length;
        }

        Span<byte> candidate = stackalloc byte[KsStream.MaxTerminatorLength];
        for (long at = 0; at + unit <= length; at += unit)
        {
            if (input.CopyTo(offset + at, candidate[..unit]) == unit && candidate[..unit].SequenceEqual(terminator))
            {
                return at + (include ? unit : 0);
            }
        }

        return length;
    }

    private static bool ContentsMatch(IBinaryInput input, in Placement placement, byte[] expected)
    {
        if (placement.EndBits - placement.StartBits != expected.Length * 8L)
        {
            return false;
        }

        var actual = ArrayPool<byte>.Shared.Rent(expected.Length);
        try
        {
            return input.CopyTo(placement.StartByte, actual.AsSpan(0, expected.Length)) == expected.Length
                && actual.AsSpan(0, expected.Length).SequenceEqual(expected);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(actual);
        }
    }

    private static ValueState Validate(AttributePlan plan, ValidationPlan valid, KsValue value, EvaluationContext context, out KsError? error)
    {
        error = null;
        var before = context.Current;
        context.Current = value;
        try
        {
            foreach (var check in valid.Checks)
            {
                if (check.Kind == ValidKind.InEnum)
                {
                    var known = value.Kind is KsValueKind.Enum or KsValueKind.Integer && valid.InEnum!.NameOf(value.AsInt128()) is not null;
                    if (!known)
                    {
                        error = ValidationPlan.Failure(check.Kind, plan.ElementType.ToString(), $"{value} is not in the enum.");
                        return ValueState.Failed;
                    }

                    continue;
                }

                var evaluation = context.Evaluate(check.Holds!);
                if (!evaluation.IsDone)
                {
                    // Not yet is not a failure: the check is asked again when the bytes or the budget are there.
                    if (evaluation.Status == ExpressionStatus.Incomplete)
                    {
                        return ValueState.Incomplete;
                    }

                    if (evaluation.Status == ExpressionStatus.Pending)
                    {
                        return ValueState.Pending;
                    }

                    error = KsObject.ErrorOf(evaluation, "A 'valid' check could not be evaluated.");
                    return ValueState.Failed;
                }

                if (!evaluation.Result.AsBoolean())
                {
                    error = ValidationPlan.Failure(check.Kind, plan.ElementType.ToString(), $"{value} fails the check.");
                    return ValueState.Failed;
                }
            }

            return ValueState.Done;
        }
        finally
        {
            context.Current = before;
        }
    }
}
