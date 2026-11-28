using System;
using System.Globalization;
using Ksyrt.Input;
using Ksyrt.Streams;

namespace Ksyrt.Expressions;

/// <summary>
/// One value of Kaitai's expression language: an integer, a float, a boolean, a string, a byte
/// array, an array, an enum value, a user-type object or a stream. It is a struct, so arithmetic
/// on integers, floats and booleans never boxes or allocates; everything else is a reference.
///
/// <para><b>Integers</b> hold any value from -2^63 to 2^64-1: the union of <c>s8</c> and
/// <c>u8</c>, so every Kaitai integer type fits without a second representation. They are a
/// 64-bit pattern plus one flag saying the pattern is read as unsigned, and the flag is set only
/// for values of 2^63 and above, so each integer has exactly one representation. That is 9 bytes
/// of information in the 16 the struct carries anyway, where <see cref="Int128"/> would grow
/// every value and make every operation a software one.</para>
///
/// <para><b>Byte arrays</b> are either an array (a literal, or a result built by an expression)
/// or a <see cref="ByteRange"/> of an input - what a <c>bytes</c> attribute reads - so reading,
/// comparing and indexing an attribute's bytes reads them in place and copies nothing.</para>
///
/// <para><c>default(KsValue)</c> is <see cref="KsValueKind.None"/>: no value.</para>
/// </summary>
public readonly struct KsValue : IEquatable<KsValue>
{
    private readonly object? reference;
    private readonly long first;
    private readonly long second;
    private readonly KsValueKind kind;

    private KsValue(KsValueKind kind, object? reference, long first, long second)
    {
        this.kind = kind;
        this.reference = reference;
        this.first = first;
        this.second = second;
    }

    /// <summary>The boolean <c>true</c>.</summary>
    public static KsValue True { get; } = new(KsValueKind.Boolean, null, 1, 0);

    /// <summary>The boolean <c>false</c>.</summary>
    public static KsValue False { get; } = new(KsValueKind.Boolean, null, 0, 0);

    /// <summary>What kind of value this is.</summary>
    public KsValueKind Kind => this.kind;

    /// <summary>The 64-bit pattern of an integer or enum value (read as unsigned when <see cref="IsUnsignedLarge"/>).</summary>
    internal long Bits => this.first;

    /// <summary>Whether an integer or enum value is 2^63 or more, so <see cref="Bits"/> is read as unsigned.</summary>
    internal bool IsUnsignedLarge => this.second != 0;

    /// <summary>The integer <paramref name="number"/>.</summary>
    /// <param name="number">Any signed 64-bit integer.</param>
    public static KsValue FromInt64(long number) => new(KsValueKind.Integer, null, number, 0);

    /// <summary>The integer <paramref name="number"/>, which may be above <see cref="long.MaxValue"/>.</summary>
    /// <param name="number">Any unsigned 64-bit integer.</param>
    public static KsValue FromUInt64(ulong number)
        => new(KsValueKind.Integer, null, unchecked((long)number), number > long.MaxValue ? 1 : 0);

    /// <summary>
    /// The integer <paramref name="number"/>, when it is between -2^63 and 2^64-1; outside that range
    /// it wraps to its low 64 bits read as signed, which is the expression language's overflow rule.
    /// </summary>
    /// <param name="number">The exact integer.</param>
    public static KsValue FromInt128(Int128 number) => KsIntegers.Normalise(number);

    /// <summary>The float <paramref name="number"/>.</summary>
    /// <param name="number">Any double, including infinities and NaN.</param>
    public static KsValue FromDouble(double number) => new(KsValueKind.Float, null, BitConverter.DoubleToInt64Bits(number), 0);

    /// <summary>The boolean <paramref name="flag"/>.</summary>
    /// <param name="flag">True or false.</param>
    public static KsValue FromBoolean(bool flag) => flag ? True : False;

    /// <summary>The string <paramref name="text"/>.</summary>
    /// <param name="text">The string; not copied.</param>
    public static KsValue FromString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new(KsValueKind.String, text, 0, 0);
    }

    /// <summary>A byte array holding all of <paramref name="bytes"/>, which must not change afterwards.</summary>
    /// <param name="bytes">The bytes; not copied.</param>
    public static KsValue FromBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return new(KsValueKind.Bytes, bytes, 0, bytes.Length);
    }

    /// <summary>A byte array of <paramref name="length"/> bytes of <paramref name="bytes"/> from <paramref name="start"/>, not copied.</summary>
    /// <param name="bytes">The array holding them, which must not change afterwards.</param>
    /// <param name="start">Where they start in it.</param>
    /// <param name="length">How many there are.</param>
    public static KsValue FromBytes(byte[] bytes, int start, int length)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length - start);
        return new(KsValueKind.Bytes, bytes, start, length);
    }

    /// <summary>
    /// A byte array that is the bytes of <paramref name="range"/> in <paramref name="input"/>, read
    /// in place whenever they are looked at. The range must be one a read returned, so its bytes
    /// have arrived; the input is borrowed, never released.
    /// </summary>
    /// <param name="input">The input the bytes are in.</param>
    /// <param name="range">Where they are.</param>
    public static KsValue FromByteRange(IBinaryInput input, ByteRange range)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegative(range.Offset);
        ArgumentOutOfRangeException.ThrowIfNegative(range.Length);
        return new(KsValueKind.Bytes, input, range.Offset, range.Length);
    }

    /// <summary>The array <paramref name="elements"/>.</summary>
    /// <param name="elements">Its elements, read when asked for.</param>
    public static KsValue FromArray(IExpressionArray elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        return new(KsValueKind.Array, elements, 0, 0);
    }

    /// <summary>The value numbered <paramref name="number"/> of <paramref name="definition"/>, whether or not it names a member.</summary>
    /// <param name="definition">The enum.</param>
    /// <param name="number">The integer read; an <see cref="KsValueKind.Integer"/>.</param>
    public static KsValue FromEnum(IExpressionEnum definition, KsValue number)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (number.kind != KsValueKind.Integer)
        {
            throw new ArgumentException("An enum value's number is an integer.", nameof(number));
        }

        return new(KsValueKind.Enum, definition, number.first, number.second);
    }

    /// <summary>The user-type object <paramref name="instance"/>.</summary>
    /// <param name="instance">The object.</param>
    public static KsValue FromObject(IExpressionObject instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return new(KsValueKind.Object, instance, 0, 0);
    }

    /// <summary>The stream <paramref name="stream"/>, as <c>_io</c> evaluates to.</summary>
    /// <param name="stream">The stream.</param>
    public static KsValue FromStream(IExpressionStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new(KsValueKind.Stream, stream, 0, 0);
    }

    /// <summary>An integer or enum value's number, exactly.</summary>
    /// <exception cref="InvalidOperationException">This is not an integer or enum value.</exception>
    public Int128 AsInt128()
    {
        this.Expect(KsValueKind.Integer, KsValueKind.Enum);
        return this.IntegerOf();
    }

    /// <summary>An integer or enum value's number as a <see cref="long"/>, when it fits in one.</summary>
    /// <param name="number">The number, when it fits.</param>
    public bool TryGetInt64(out long number)
    {
        number = this.first;
        return this.kind is KsValueKind.Integer or KsValueKind.Enum && this.second == 0;
    }

    /// <summary>An integer or enum value's number as a <see cref="ulong"/>, when it is not negative.</summary>
    /// <param name="number">The number, when it is not negative.</param>
    public bool TryGetUInt64(out ulong number)
    {
        number = unchecked((ulong)this.first);
        return this.kind is KsValueKind.Integer or KsValueKind.Enum && (this.second != 0 || this.first >= 0);
    }

    /// <summary>A float value's number.</summary>
    /// <exception cref="InvalidOperationException">This is not a float.</exception>
    public double AsDouble()
    {
        this.Expect(KsValueKind.Float);
        return BitConverter.Int64BitsToDouble(this.first);
    }

    /// <summary>A boolean value's truth.</summary>
    /// <exception cref="InvalidOperationException">This is not a boolean.</exception>
    public bool AsBoolean()
    {
        this.Expect(KsValueKind.Boolean);
        return this.first != 0;
    }

    /// <summary>A string value's text.</summary>
    /// <exception cref="InvalidOperationException">This is not a string.</exception>
    public string AsString()
    {
        this.Expect(KsValueKind.String);
        return (string)this.reference!;
    }

    /// <summary>A byte array's length.</summary>
    /// <exception cref="InvalidOperationException">This is not a byte array.</exception>
    public long ByteLength
    {
        get
        {
            this.Expect(KsValueKind.Bytes);
            return this.second;
        }
    }

    /// <summary>
    /// The input and range of a byte array read in place, when it is one; false for a byte array an
    /// expression built, which has no place in an input.
    /// </summary>
    /// <param name="input">The input its bytes are in.</param>
    /// <param name="range">Where they are.</param>
    public bool TryGetByteRange(out IBinaryInput? input, out ByteRange range)
    {
        input = this.reference as IBinaryInput;
        range = new ByteRange(this.first, this.second);
        return this.kind == KsValueKind.Bytes && input is not null;
    }

    /// <summary>A byte array's bytes copied into a new array - for tests and callers that need one; the evaluator never does this.</summary>
    /// <exception cref="InvalidOperationException">This is not a byte array, or it is longer than an array can be.</exception>
    public byte[] ToByteArray()
    {
        this.Expect(KsValueKind.Bytes);
        if (this.second > Array.MaxLength)
        {
            throw new InvalidOperationException("The byte array is longer than an array can be.");
        }

        var copy = new byte[this.second];
        KsBytes.CopyTo(this, 0, copy);
        return copy;
    }

    /// <summary>An array value's elements.</summary>
    /// <exception cref="InvalidOperationException">This is not an array.</exception>
    public IExpressionArray AsArray()
    {
        this.Expect(KsValueKind.Array);
        return (IExpressionArray)this.reference!;
    }

    /// <summary>An enum value's enum.</summary>
    /// <exception cref="InvalidOperationException">This is not an enum value.</exception>
    public IExpressionEnum EnumDefinition
    {
        get
        {
            this.Expect(KsValueKind.Enum);
            return (IExpressionEnum)this.reference!;
        }
    }

    /// <summary>A user-type value's object.</summary>
    /// <exception cref="InvalidOperationException">This is not a user-type object.</exception>
    public IExpressionObject AsObject()
    {
        this.Expect(KsValueKind.Object);
        return (IExpressionObject)this.reference!;
    }

    /// <summary>A stream value's stream.</summary>
    /// <exception cref="InvalidOperationException">This is not a stream.</exception>
    public IExpressionStream AsStream()
    {
        this.Expect(KsValueKind.Stream);
        return (IExpressionStream)this.reference!;
    }

    /// <summary>
    /// Whether this is the same value as <paramref name="other"/>: the same kind and the same
    /// contents (byte arrays byte for byte, wherever their bytes are), the same number of the same
    /// enum, the same object or stream, the same array instance. Floats compare as IEEE does, so NaN
    /// is never equal.
    /// </summary>
    /// <param name="other">The value to compare with.</param>
    public bool Equals(KsValue other)
    {
        if (this.kind != other.kind)
        {
            return false;
        }

        return this.kind switch
        {
            KsValueKind.None => true,
            KsValueKind.Integer or KsValueKind.Boolean => this.first == other.first && this.second == other.second,
            KsValueKind.Float => BitConverter.Int64BitsToDouble(this.first) == BitConverter.Int64BitsToDouble(other.first),
            KsValueKind.String => string.Equals((string)this.reference!, (string)other.reference!, StringComparison.Ordinal),
            KsValueKind.Bytes => KsBytes.Compare(this, other) == 0,
            KsValueKind.Enum => ReferenceEquals(this.reference, other.reference) && this.first == other.first && this.second == other.second,
            _ => ReferenceEquals(this.reference, other.reference),
        };
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is KsValue other && this.Equals(other);

    /// <summary>A hash consistent with <see cref="Equals(KsValue)"/> for scalars; byte arrays hash by length only.</summary>
    public override int GetHashCode() => this.kind switch
    {
        KsValueKind.String => HashCode.Combine(this.kind, ((string)this.reference!).GetHashCode(StringComparison.Ordinal)),
        KsValueKind.Bytes => HashCode.Combine(this.kind, this.second),
        KsValueKind.Integer or KsValueKind.Boolean or KsValueKind.Float => HashCode.Combine(this.kind, this.first, this.second),
        _ => HashCode.Combine(this.kind, this.reference, this.first),
    };

    /// <summary>The value written as Kaitai would write it, for messages and debugging.</summary>
    public override string ToString() => this.kind switch
    {
        KsValueKind.None => "(none)",
        KsValueKind.Integer => this.IntegerOf().ToString(CultureInfo.InvariantCulture),
        KsValueKind.Float => BitConverter.Int64BitsToDouble(this.first).ToString("R", CultureInfo.InvariantCulture),
        KsValueKind.Boolean => this.first != 0 ? "true" : "false",
        KsValueKind.String => $"\"{this.reference}\"",
        KsValueKind.Bytes => KsBytes.Describe(this),
        KsValueKind.Enum => $"{((IExpressionEnum)this.reference!).Name}({this.IntegerOf().ToString(CultureInfo.InvariantCulture)})",
        KsValueKind.Array => "(array)",
        KsValueKind.Object => $"({((IExpressionObject)this.reference!).Type.Name})",
        _ => "(stream)",
    };

    /// <summary>Two values are equal as <see cref="Equals(KsValue)"/> says.</summary>
    /// <param name="left">One value.</param>
    /// <param name="right">The other.</param>
    public static bool operator ==(KsValue left, KsValue right) => left.Equals(right);

    /// <summary>Two values are not equal as <see cref="Equals(KsValue)"/> says.</summary>
    /// <param name="left">One value.</param>
    /// <param name="right">The other.</param>
    public static bool operator !=(KsValue left, KsValue right) => !left.Equals(right);

    /// <summary>An integer of a 64-bit pattern and its unsigned flag, as an enum value or another integer holds them.</summary>
    internal static KsValue IntegerOfBits(long bits, bool unsignedLarge) => new(KsValueKind.Integer, null, bits, unsignedLarge ? 1 : 0);

    /// <summary>An integer's number, exactly; no check of the kind.</summary>
    internal Int128 IntegerOf() => this.second != 0 ? (Int128)unchecked((ulong)this.first) : (Int128)this.first;

    /// <summary>A float's number; no check of the kind.</summary>
    internal double DoubleOf() => BitConverter.Int64BitsToDouble(this.first);

    /// <summary>A byte array's start (in its array or input) and length; no check of the kind.</summary>
    internal long ByteStart => this.first;

    /// <summary>A byte array's length; no check of the kind.</summary>
    internal long ByteCount => this.second;

    /// <summary>The reference: a string, a byte array's array or input, an array, enum, object or stream.</summary>
    internal object? Reference => this.reference;

    private void Expect(KsValueKind expected)
    {
        if (this.kind != expected)
        {
            throw new InvalidOperationException($"The value is {this.kind}, not {expected}.");
        }
    }

    private void Expect(KsValueKind expected, KsValueKind alternative)
    {
        if (this.kind != expected && this.kind != alternative)
        {
            throw new InvalidOperationException($"The value is {this.kind}, not {expected}.");
        }
    }
}

/// <summary>What a <see cref="KsValue"/> holds.</summary>
public enum KsValueKind : byte
{
    /// <summary>Nothing: <c>default(KsValue)</c>.</summary>
    None,

    /// <summary>An integer from -2^63 to 2^64-1.</summary>
    Integer,

    /// <summary>A double.</summary>
    Float,

    /// <summary>A boolean.</summary>
    Boolean,

    /// <summary>A string.</summary>
    String,

    /// <summary>A byte array, in an array or read in place from an input.</summary>
    Bytes,

    /// <summary>An array of values (<see cref="IExpressionArray"/>).</summary>
    Array,

    /// <summary>A number of an enum (<see cref="IExpressionEnum"/>).</summary>
    Enum,

    /// <summary>A user-type object (<see cref="IExpressionObject"/>).</summary>
    Object,

    /// <summary>A stream (<see cref="IExpressionStream"/>).</summary>
    Stream,
}
