using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using Ksyrt.Input;
using Ksyrt.Streams;

namespace Ksyrt.Expressions;

/// <summary>
/// A checked node: its static type, where it is in the text, and how to evaluate it. The checker
/// resolves every operator and method to a node specialised for its operands' types, so
/// evaluation is a walk of virtual calls that never looks at a name's text, never boxes, and
/// allocates only when its result is a new string or array.
/// </summary>
internal abstract class BoundNode(KsType type, int offset, int length)
{
    public KsType Type { get; } = type;

    public int Offset { get; } = offset;

    public int Length { get; } = length;

    public abstract KsEvaluation Evaluate(IExpressionRuntime runtime);

    /// <summary>The nodes this one evaluates, for the analyses that look at an expression's shape; none for a leaf.</summary>
    public virtual IEnumerable<BoundNode> Children => [];

    /// <summary>This node and every node under it.</summary>
    public IEnumerable<BoundNode> Descendants()
    {
        yield return this;
        foreach (var child in this.Children)
        {
            foreach (var inner in child.Descendants())
            {
                yield return inner;
            }
        }
    }

    /// <summary>Adds the slot of every bare name this node reads, in whatever scope the expression was checked in.</summary>
    public virtual void CollectNames(List<int> into)
    {
    }

    protected KsEvaluation Fail(string message) => KsEvaluation.Failed(new ExpressionFailure(message, this.Offset, this.Length));

    /// <summary>Whether a value a runtime gave is of the kind the static type promises.</summary>
    public static bool Fits(KsType type, KsValue value) => type.Kind switch
    {
        KsTypeKind.Integer => value.Kind == KsValueKind.Integer,
        KsTypeKind.Float => value.Kind == KsValueKind.Float,
        KsTypeKind.Boolean => value.Kind == KsValueKind.Boolean,
        KsTypeKind.String => value.Kind == KsValueKind.String,
        KsTypeKind.Bytes => value.Kind == KsValueKind.Bytes,
        KsTypeKind.Enum => value.Kind == KsValueKind.Enum && ReferenceEquals(value.EnumDefinition, type.EnumDefinition),
        KsTypeKind.UserType => value.Kind == KsValueKind.Object && ReferenceEquals(value.AsObject().Type, type.UserType),
        KsTypeKind.Array => value.Kind == KsValueKind.Array,
        KsTypeKind.Stream => value.Kind == KsValueKind.Stream,
        _ => value.Kind != KsValueKind.None,
    };

    /// <summary>The runtime's answer for <paramref name="name"/> (null for an element), checked against the static type; the message is built only on failure.</summary>
    protected KsEvaluation Checked(KsEvaluation read, string? name)
    {
        if (read.Status != ExpressionStatus.Done || Fits(this.Type, read.Result))
        {
            return read;
        }

        var what = name is null ? "The element" : $"'{name}'";
        return this.Fail($"{what} was expected to be {Describe(this.Type)} but the runtime gave {read.Result.Kind}.");
    }

    public static string Describe(KsType type) => type.Kind switch
    {
        KsTypeKind.Integer => type.Bits == 0 ? "an integer" : $"an integer ({type})",
        KsTypeKind.Float => "a float",
        KsTypeKind.Boolean => "a boolean",
        KsTypeKind.String => "a string",
        KsTypeKind.Bytes => "a byte array",
        KsTypeKind.Enum => $"an enum value of '{type.EnumDefinition!.Name}'",
        KsTypeKind.UserType => $"a '{type.UserType!.Name}'",
        KsTypeKind.Array => $"an array of {type.Element}",
        KsTypeKind.Stream => "a stream",
        _ => "a value of unknown type",
    };
}

internal sealed class ConstantNode(KsType type, int offset, int length, KsValue constant) : BoundNode(type, offset, length)
{
    private readonly KsEvaluation evaluation = KsEvaluation.Done(constant);

    public KsValue Constant { get; } = constant;

    public override KsEvaluation Evaluate(IExpressionRuntime runtime) => this.evaluation;
}

/// <summary>A bare name, read by its slot; <see cref="SizeSlot"/> is its <c>_sizeof</c>'s.</summary>
internal sealed class NameNode(KsType type, int offset, int length, string name, int slot, int sizeSlot) : BoundNode(type, offset, length)
{
    public int Slot => slot;

    public override void CollectNames(List<int> into)
    {
        into.Add(slot);
    }

    public int SizeSlot { get; } = sizeSlot;

    public override KsEvaluation Evaluate(IExpressionRuntime runtime) => this.Checked(runtime.ReadName(slot), name);
}

/// <summary><c>target.member</c> of a user-type object, read by its slot.</summary>
internal sealed class MemberNode(KsType type, int offset, int length, BoundNode target, string name, int slot, int sizeSlot) : BoundNode(type, offset, length)
{
    public int Slot => slot;

    public override IEnumerable<BoundNode> Children => [this.Target];

    public override void CollectNames(List<int> into)
    {
        this.Target.CollectNames(into);
    }

    public BoundNode Target { get; } = target;

    public int SizeSlot { get; } = sizeSlot;

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var owner = this.Target.Evaluate(runtime);
        if (!owner.IsDone)
        {
            return owner;
        }

        if (owner.Result.Kind != KsValueKind.Object)
        {
            return this.Fail($"'{name}' was read from {owner.Result.Kind}, not an object.");
        }

        return this.Checked(owner.Result.AsObject().ReadMember(slot), name);
    }
}

internal sealed class ArrayLiteralNode(KsType type, int offset, int length, BoundNode[] elements) : BoundNode(type, offset, length)
{
    public override IEnumerable<BoundNode> Children => elements;

    public override void CollectNames(List<int> into)
    {
        foreach (var element in elements)
        {
            element.CollectNames(into);
        }
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var values = new KsValue[elements.Length];
        for (var i = 0; i < elements.Length; i++)
        {
            var element = elements[i].Evaluate(runtime);
            if (!element.IsDone)
            {
                return element;
            }

            values[i] = element.Result;
        }

        return KsEvaluation.Done(KsValue.FromArray(new KsValueArray(values)));
    }
}

internal sealed class InterpolatedNode(int offset, int length, BoundNode[] parts) : BoundNode(KsType.String, offset, length)
{
    public override IEnumerable<BoundNode> Children => parts;

    public override void CollectNames(List<int> into)
    {
        foreach (var part in parts)
        {
            part.CollectNames(into);
        }
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var built = new DefaultInterpolatedStringHandler(0, parts.Length, CultureInfo.InvariantCulture);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i].Evaluate(runtime);
            if (!part.IsDone)
            {
                built.ToStringAndClear();
                return part;
            }

            var shown = part.Result;
            switch (shown.Kind)
            {
                case KsValueKind.String:
                    built.AppendFormatted(shown.AsString());
                    break;
                case KsValueKind.Boolean:
                    built.AppendFormatted(shown.AsBoolean() ? "true" : "false");
                    break;
                case KsValueKind.Integer when !shown.IsUnsignedLarge:
                    built.AppendFormatted(shown.Bits);
                    break;
                default:
                    built.AppendFormatted(unchecked((ulong)shown.Bits));
                    break;
            }
        }

        return KsEvaluation.Done(KsValue.FromString(built.ToStringAndClear()));
    }
}

internal enum UnaryKind
{
    NegateInteger,
    NegateFloat,
    Complement,
    Not,
    IntegerToFloat,
}

internal sealed class UnaryNode(KsType type, int offset, int length, UnaryKind kind, BoundNode operand) : BoundNode(type, offset, length)
{
    public override IEnumerable<BoundNode> Children => [operand];

    public override void CollectNames(List<int> into)
    {
        operand.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var read = operand.Evaluate(runtime);
        if (!read.IsDone)
        {
            return read;
        }

        var x = read.Result;
        return KsEvaluation.Done(kind switch
        {
            UnaryKind.NegateInteger => KsIntegers.Negate(x),
            UnaryKind.NegateFloat => KsValue.FromDouble(-x.DoubleOf()),
            UnaryKind.Complement => KsIntegers.Complement(x),
            UnaryKind.Not => KsValue.FromBoolean(x.Bits == 0),
            _ => KsValue.FromDouble(KsIntegers.ToDouble(x)),
        });
    }
}

/// <summary>Arithmetic, shifts and bitwise operators over two integers, or arithmetic over two floats.</summary>
internal sealed class ArithmeticNode(KsType type, int offset, int length, BinaryOperator op, BoundNode left, BoundNode right) : BoundNode(type, offset, length)
{
    public BinaryOperator Operator => op;

    public BoundNode Left => left;

    public BoundNode Right => right;

    public override IEnumerable<BoundNode> Children => [left, right];

    public override void CollectNames(List<int> into)
    {
        left.CollectNames(into);
        right.CollectNames(into);
    }

    private readonly bool onFloats = type.Kind == KsTypeKind.Float;

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var a = left.Evaluate(runtime);
        if (!a.IsDone)
        {
            return a;
        }

        var b = right.Evaluate(runtime);
        if (!b.IsDone)
        {
            return b;
        }

        return this.onFloats ? this.OnFloats(Number(a.Result), Number(b.Result)) : this.OnIntegers(a.Result, b.Result);
    }

    private static double Number(KsValue value) => value.Kind == KsValueKind.Float ? value.DoubleOf() : KsIntegers.ToDouble(value);

    private KsEvaluation OnFloats(double x, double y) => KsEvaluation.Done(KsValue.FromDouble(op switch
    {
        BinaryOperator.Add => x + y,
        BinaryOperator.Subtract => x - y,
        BinaryOperator.Multiply => x * y,
        BinaryOperator.Divide => x / y,
        _ => x - (y * Math.Floor(x / y)),
    }));

    private KsEvaluation OnIntegers(KsValue x, KsValue y)
    {
        KsValue result;
        switch (op)
        {
            case BinaryOperator.Add:
                return KsEvaluation.Done(KsIntegers.Add(x, y));
            case BinaryOperator.Subtract:
                return KsEvaluation.Done(KsIntegers.Subtract(x, y));
            case BinaryOperator.Multiply:
                return KsEvaluation.Done(KsIntegers.Multiply(x, y));
            case BinaryOperator.Divide:
                return KsIntegers.TryDivide(x, y, out result) ? KsEvaluation.Done(result) : this.Fail("Division by zero.");
            case BinaryOperator.Modulo:
                return KsIntegers.TryModulo(x, y, out result) switch
                {
                    0 => KsEvaluation.Done(result),
                    1 => this.Fail("Modulo by zero."),
                    _ => this.Fail($"The divisor of '%' must be positive; it is {y}."),
                };
            case BinaryOperator.ShiftLeft:
                return KsIntegers.TryShiftLeft(x, y, out result) ? KsEvaluation.Done(result) : this.Fail($"A shift count cannot be negative; it is {y}.");
            case BinaryOperator.ShiftRight:
                return KsIntegers.TryShiftRight(x, y, out result) ? KsEvaluation.Done(result) : this.Fail($"A shift count cannot be negative; it is {y}.");
            case BinaryOperator.BitAnd:
                return KsEvaluation.Done(KsIntegers.And(x, y));
            case BinaryOperator.BitOr:
                return KsEvaluation.Done(KsIntegers.Or(x, y));
            default:
                return KsEvaluation.Done(KsIntegers.Xor(x, y));
        }
    }
}

/// <summary><c>+</c> joining two strings, two byte arrays or two arrays: the result is new.</summary>
internal sealed class ConcatenationNode(KsType type, int offset, int length, BoundNode left, BoundNode right) : BoundNode(type, offset, length)
{
    public override IEnumerable<BoundNode> Children => [left, right];

    public override void CollectNames(List<int> into)
    {
        left.CollectNames(into);
        right.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var a = left.Evaluate(runtime);
        if (!a.IsDone)
        {
            return a;
        }

        var b = right.Evaluate(runtime);
        if (!b.IsDone)
        {
            return b;
        }

        switch (this.Type.Kind)
        {
            case KsTypeKind.String:
                return KsEvaluation.Done(KsValue.FromString(string.Concat(a.Result.AsString(), b.Result.AsString())));
            case KsTypeKind.Bytes:
                var total = a.Result.ByteCount + b.Result.ByteCount;
                if (total > Array.MaxLength)
                {
                    return this.Fail($"Joined, the byte arrays would be {total} bytes, more than an array can hold.");
                }

                var joined = new byte[total];
                KsBytes.CopyTo(a.Result, 0, joined.AsSpan(0, (int)a.Result.ByteCount));
                KsBytes.CopyTo(b.Result, 0, joined.AsSpan((int)a.Result.ByteCount));
                return KsEvaluation.Done(KsValue.FromBytes(joined));
            default:
                return this.JoinArrays(a.Result.AsArray(), b.Result.AsArray());
        }
    }

    private KsEvaluation JoinArrays(IExpressionArray first, IExpressionArray second)
    {
        var firstCount = first.Count();
        if (!firstCount.IsDone)
        {
            return firstCount;
        }

        var secondCount = second.Count();
        if (!secondCount.IsDone)
        {
            return secondCount;
        }

        var n = firstCount.Result.Bits;
        var total = n + secondCount.Result.Bits;
        if (total > Array.MaxLength)
        {
            return this.Fail($"Joined, the arrays would have {total} elements, more than an array can hold.");
        }

        var values = new KsValue[total];
        for (long i = 0; i < total; i++)
        {
            var element = i < n ? first.ElementAt(i) : second.ElementAt(i - n);
            if (!element.IsDone)
            {
                return element;
            }

            values[i] = element.Result;
        }

        return KsEvaluation.Done(KsValue.FromArray(new KsValueArray(values)));
    }
}

/// <summary>How two operands are compared, fixed by their static types.</summary>
internal enum ComparisonDomain
{
    Integers,
    Floats,
    Booleans,
    Strings,
    Bytes,
    Enums,
}

internal sealed class ComparisonNode(int offset, int length, BinaryOperator op, ComparisonDomain domain, BoundNode left, BoundNode right) : BoundNode(KsType.Boolean, offset, length)
{
    public override IEnumerable<BoundNode> Children => [left, right];

    public override void CollectNames(List<int> into)
    {
        left.CollectNames(into);
        right.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var a = left.Evaluate(runtime);
        if (!a.IsDone)
        {
            return a;
        }

        var b = right.Evaluate(runtime);
        if (!b.IsDone)
        {
            return b;
        }

        var x = a.Result;
        var y = b.Result;
        if (domain == ComparisonDomain.Floats)
        {
            var p = x.Kind == KsValueKind.Float ? x.DoubleOf() : KsIntegers.ToDouble(x);
            var q = y.Kind == KsValueKind.Float ? y.DoubleOf() : KsIntegers.ToDouble(y);
            return KsEvaluation.Done(KsValue.FromBoolean(op switch
            {
                BinaryOperator.Equal => p == q,
                BinaryOperator.NotEqual => p != q,
                BinaryOperator.Less => p < q,
                BinaryOperator.LessOrEqual => p <= q,
                BinaryOperator.Greater => p > q,
                _ => p >= q,
            }));
        }

        var order = domain switch
        {
            ComparisonDomain.Integers or ComparisonDomain.Enums => KsIntegers.Compare(x, y),
            ComparisonDomain.Booleans => x.Bits.CompareTo(y.Bits),
            ComparisonDomain.Strings => KsStrings.Compare(x.AsString(), y.AsString()),
            _ => KsBytes.Compare(x, y),
        };

        return KsEvaluation.Done(KsValue.FromBoolean(op switch
        {
            BinaryOperator.Equal => order == 0,
            BinaryOperator.NotEqual => order != 0,
            BinaryOperator.Less => order < 0,
            BinaryOperator.LessOrEqual => order <= 0,
            BinaryOperator.Greater => order > 0,
            _ => order >= 0,
        }));
    }
}

/// <summary><c>and</c> and <c>or</c>, which evaluate their right operand only when it decides the result.</summary>
internal sealed class LogicalNode(int offset, int length, bool isAnd, BoundNode left, BoundNode right) : BoundNode(KsType.Boolean, offset, length)
{
    public override IEnumerable<BoundNode> Children => [left, right];

    public override void CollectNames(List<int> into)
    {
        left.CollectNames(into);
        right.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var a = left.Evaluate(runtime);
        if (!a.IsDone || (a.Result.Bits != 0) != isAnd)
        {
            return a;
        }

        return right.Evaluate(runtime);
    }
}

internal sealed class ConditionalNode(KsType type, int offset, int length, BoundNode condition, BoundNode whenTrue, BoundNode whenFalse) : BoundNode(type, offset, length)
{
    public override IEnumerable<BoundNode> Children => [condition, whenTrue, whenFalse];

    public override void CollectNames(List<int> into)
    {
        condition.CollectNames(into);
        whenTrue.CollectNames(into);
        whenFalse.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var decided = condition.Evaluate(runtime);
        if (!decided.IsDone)
        {
            return decided;
        }

        return decided.Result.Bits != 0 ? whenTrue.Evaluate(runtime) : whenFalse.Evaluate(runtime);
    }
}

/// <summary><c>target[index]</c> of a byte array (a byte, as an integer) or an array.</summary>
internal sealed class SubscriptNode(KsType type, int offset, int length, BoundNode target, BoundNode index) : BoundNode(type, offset, length)
{
    public BoundNode Target => target;

    public BoundNode Index => index;

    public override IEnumerable<BoundNode> Children => [target, index];

    public override void CollectNames(List<int> into)
    {
        target.CollectNames(into);
        index.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var owner = target.Evaluate(runtime);
        if (!owner.IsDone)
        {
            return owner;
        }

        var at = index.Evaluate(runtime);
        if (!at.IsDone)
        {
            return at;
        }

        var i = at.Result;
        if (owner.Result.Kind == KsValueKind.Bytes)
        {
            var bytes = owner.Result;
            if (i.IsUnsignedLarge || i.Bits < 0 || i.Bits >= bytes.ByteCount)
            {
                return this.Fail($"Index {i} is outside a byte array of {bytes.ByteCount}.");
            }

            return KsEvaluation.Done(KsValue.FromInt64(KsBytes.ByteAt(bytes, i.Bits)));
        }

        if (i.IsUnsignedLarge || i.Bits < 0)
        {
            return this.Fail($"Index {i} is outside the array.");
        }

        var element = owner.Result.AsArray().ElementAt(i.Bits);
        return element.Status == ExpressionStatus.Failed
            ? KsEvaluation.Failed(new ExpressionFailure(element.Failure!.Message, this.Offset, this.Length))
            : this.Checked(element, null);
    }
}

/// <summary>The built-in methods, each for the receiver type the checker matched it to.</summary>
internal enum BuiltInMethod
{
    IntegerToString,
    FloatToInteger,
    BooleanToInteger,
    EnumToInteger,
    StringLength,
    StringReverse,
    StringSubstring,
    StringToInteger,
    BytesLength,
    BytesFirst,
    BytesLast,
    BytesMin,
    BytesMax,
    BytesToString,
    ArraySize,
    ArrayFirst,
    ArrayLast,
    ArrayMin,
    ArrayMax,
    StreamPos,
    StreamSize,
    StreamEof,
}

internal sealed class MethodNode(KsType type, int offset, int length, BuiltInMethod method, BoundNode target, BoundNode? first = null, BoundNode? second = null, KsEncoding? encoding = null) : BoundNode(type, offset, length)
{
    public override IEnumerable<BoundNode> Children => first is null ? [target] : second is null ? [target, first] : [target, first, second];

    public override void CollectNames(List<int> into)
    {
        target.CollectNames(into);
        first?.CollectNames(into);
        second?.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var read = target.Evaluate(runtime);
        if (!read.IsDone)
        {
            return read;
        }

        var x = read.Result;
        switch (method)
        {
            case BuiltInMethod.IntegerToString:
                return KsEvaluation.Done(KsValue.FromString(x.IsUnsignedLarge
                    ? unchecked((ulong)x.Bits).ToString(CultureInfo.InvariantCulture)
                    : x.Bits.ToString(CultureInfo.InvariantCulture)));
            case BuiltInMethod.FloatToInteger:
                return this.Truncate(x.DoubleOf());
            case BuiltInMethod.BooleanToInteger:
                return KsEvaluation.Done(KsValue.FromInt64(x.Bits));
            case BuiltInMethod.EnumToInteger:
                return KsEvaluation.Done(KsValue.IntegerOfBits(x.Bits, x.IsUnsignedLarge));
            case BuiltInMethod.StringLength:
                return KsEvaluation.Done(KsValue.FromInt64(KsStrings.CodePointCount(x.AsString())));
            case BuiltInMethod.StringReverse:
                return KsEvaluation.Done(KsValue.FromString(KsStrings.Reverse(x.AsString())));
            case BuiltInMethod.StringSubstring:
                return this.Substring(runtime, x.AsString());
            case BuiltInMethod.StringToInteger:
                return this.ParseInteger(runtime, x.AsString());
            case BuiltInMethod.BytesLength:
                return KsEvaluation.Done(KsValue.FromInt64(x.ByteCount));
            case BuiltInMethod.BytesFirst or BuiltInMethod.BytesLast or BuiltInMethod.BytesMin or BuiltInMethod.BytesMax:
                if (x.ByteCount == 0)
                {
                    return this.Fail("The byte array is empty.");
                }

                return KsEvaluation.Done(KsValue.FromInt64(method switch
                {
                    BuiltInMethod.BytesFirst => KsBytes.ByteAt(x, 0),
                    BuiltInMethod.BytesLast => KsBytes.ByteAt(x, x.ByteCount - 1),
                    BuiltInMethod.BytesMin => KsBytes.Extreme(x, largest: false),
                    _ => KsBytes.Extreme(x, largest: true),
                }));
            case BuiltInMethod.BytesToString:
                return this.Decode(x);
            case BuiltInMethod.ArraySize:
                return x.AsArray().Count();
            case BuiltInMethod.ArrayFirst:
                return this.Element(x.AsArray(), 0);
            case BuiltInMethod.ArrayLast:
                var count = x.AsArray().Count();
                if (!count.IsDone)
                {
                    return count;
                }

                return count.Result.Bits == 0 ? this.Fail("The array is empty.") : this.Element(x.AsArray(), count.Result.Bits - 1);
            case BuiltInMethod.ArrayMin or BuiltInMethod.ArrayMax:
                return this.Extreme(x.AsArray(), method == BuiltInMethod.ArrayMax);
            case BuiltInMethod.StreamPos:
                return x.AsStream().Pos();
            case BuiltInMethod.StreamSize:
                return x.AsStream().Size();
            default:
                return x.AsStream().IsEof();
        }
    }

    private KsEvaluation Truncate(double number)
    {
        var whole = Math.Truncate(number);
        if (double.IsNaN(whole) || whole < -9223372036854775808.0 || whole >= 18446744073709551616.0)
        {
            return this.Fail($"{number.ToString("R", CultureInfo.InvariantCulture)} has no integer value.");
        }

        return KsEvaluation.Done(whole >= 9223372036854775808.0 ? KsValue.FromUInt64((ulong)whole) : KsValue.FromInt64((long)whole));
    }

    private KsEvaluation Substring(IExpressionRuntime runtime, string text)
    {
        var from = first!.Evaluate(runtime);
        if (!from.IsDone)
        {
            return from;
        }

        var to = second!.Evaluate(runtime);
        if (!to.IsDone)
        {
            return to;
        }

        if (from.Result.IsUnsignedLarge || to.Result.IsUnsignedLarge || !KsStrings.TrySubstring(text, from.Result.Bits, to.Result.Bits, out var part))
        {
            return this.Fail($"substring({from.Result}, {to.Result}) is outside a string of {KsStrings.CodePointCount(text)} characters.");
        }

        return KsEvaluation.Done(KsValue.FromString(part));
    }

    private KsEvaluation ParseInteger(IExpressionRuntime runtime, string text)
    {
        var radix = 10L;
        if (first is not null)
        {
            var given = first.Evaluate(runtime);
            if (!given.IsDone)
            {
                return given;
            }

            radix = given.Result.IsUnsignedLarge ? 0 : given.Result.Bits;
            if (radix is < 2 or > 36)
            {
                return this.Fail($"A radix is 2 to 36; this one is {given.Result}.");
            }
        }

        return KsStrings.TryParseInteger(text, (int)radix, out var number)
            ? KsEvaluation.Done(number)
            : this.Fail($"{KsStrings.Quote(text)} is not an integer in base {radix}.");
    }

    private KsEvaluation Decode(KsValue bytes)
    {
        if (bytes.ByteCount > int.MaxValue)
        {
            return this.Fail($"A string is at most {int.MaxValue} bytes; this one is {bytes.ByteCount}.");
        }

        if (bytes.Reference is byte[] array)
        {
            return KsEvaluation.Done(KsValue.FromString(encoding!.Encoding.GetString(array, (int)bytes.ByteStart, (int)bytes.ByteCount)));
        }

        return KsEvaluation.Done(KsValue.FromString(encoding!.Decode((IBinaryInput)bytes.Reference!, new ByteRange(bytes.ByteStart, bytes.ByteCount))));
    }

    private KsEvaluation Element(IExpressionArray array, long index)
    {
        var element = array.ElementAt(index);
        return element.Status == ExpressionStatus.Failed ? this.Fail("The array is empty.") : this.Checked(element, null);
    }

    private KsEvaluation Extreme(IExpressionArray array, bool largest)
    {
        var count = array.Count();
        if (!count.IsDone)
        {
            return count;
        }

        if (count.Result.Bits == 0)
        {
            return this.Fail("The array is empty.");
        }

        var best = array.ElementAt(0);
        if (!best.IsDone)
        {
            return best;
        }

        for (long i = 1; i < count.Result.Bits; i++)
        {
            var element = array.ElementAt(i);
            if (!element.IsDone)
            {
                return element;
            }

            var order = Order(element.Result, best.Result);
            if (largest ? order > 0 : order < 0)
            {
                best = element;
            }
        }

        return best;
    }

    private static int Order(KsValue x, KsValue y) => x.Kind switch
    {
        KsValueKind.Integer => KsIntegers.Compare(x, y),
        KsValueKind.Float => x.DoubleOf().CompareTo(y.DoubleOf()),
        KsValueKind.String => KsStrings.Compare(x.AsString(), y.AsString()),
        _ => KsBytes.Compare(x, y),
    };
}

/// <summary>How a cast changes a value, fixed by the static types.</summary>
internal enum CastKind
{
    /// <summary>No change, only a check that the value is of the target type (from <c>any</c> or another user type).</summary>
    Check,

    /// <summary>An integer wrapped to the target's width and signedness, as a target language's cast truncates.</summary>
    WrapInteger,

    /// <summary>An array of integers, each 0..255, made a byte array.</summary>
    ArrayToBytes,
}

internal sealed class CastNode(KsType type, int offset, int length, CastKind kind, BoundNode operand) : BoundNode(type, offset, length)
{
    public override IEnumerable<BoundNode> Children => [operand];

    public override void CollectNames(List<int> into)
    {
        operand.CollectNames(into);
    }

    public override KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        var read = operand.Evaluate(runtime);
        if (!read.IsDone)
        {
            return read;
        }

        var x = read.Result;
        switch (kind)
        {
            case CastKind.WrapInteger:
                return KsEvaluation.Done(Wrap(x, this.Type.Bits, this.Type.IsSigned));
            case CastKind.ArrayToBytes:
                return this.ToBytes(x.AsArray());
            default:
                if (Fits(this.Type, x))
                {
                    return read;
                }

                return this.Fail($"The value is {Describe(x)}, so it cannot be cast to {this.Type}.");
        }
    }

    private static string Describe(KsValue value) => value.Kind == KsValueKind.Object ? $"a '{value.AsObject().Type.Name}'" : value.Kind.ToString();

    private static KsValue Wrap(KsValue x, int bits, bool signed)
    {
        if (bits == 64)
        {
            return signed ? KsValue.FromInt64(x.Bits) : KsValue.FromUInt64(unchecked((ulong)x.Bits));
        }

        var kept = unchecked((ulong)x.Bits) & ((1UL << bits) - 1);
        return signed
            ? KsValue.FromInt64(unchecked((long)(kept << (64 - bits))) >> (64 - bits))
            : KsValue.FromUInt64(kept);
    }

    private KsEvaluation ToBytes(IExpressionArray array)
    {
        var count = array.Count();
        if (!count.IsDone)
        {
            return count;
        }

        if (count.Result.Bits > Array.MaxLength)
        {
            return this.Fail($"An array of {count.Result} elements is more than a byte array can hold.");
        }

        var bytes = new byte[count.Result.Bits];
        for (long i = 0; i < bytes.Length; i++)
        {
            var element = array.ElementAt(i);
            if (!element.IsDone)
            {
                return element;
            }

            var number = element.Result;
            if (number.IsUnsignedLarge || number.Bits is < 0 or > 255)
            {
                return this.Fail($"Element {i} is {number}, which is not a byte (0 to 255).");
            }

            bytes[i] = (byte)number.Bits;
        }

        return KsEvaluation.Done(KsValue.FromBytes(bytes));
    }
}
