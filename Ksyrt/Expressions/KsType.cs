using System;

namespace Ksyrt.Expressions;

/// <summary>
/// The static type of an expression, which the checker gives every node of it. Kaitai's
/// expressions are statically typed: an operator or method is resolved against its operands'
/// types once, at check time, so evaluation never decides what <c>+</c> means.
///
/// <para>Integers keep the width and signedness of what they were read as (<c>u1</c>..<c>u8</c>,
/// <c>s1</c>..<c>s8</c>, <c>b1</c>..<c>b64</c>), where that is known: a name bound to a <c>u4</c>
/// attribute is a <c>u4</c>. A literal and the result of any arithmetic is plain
/// <see cref="Integer"/>, as Kaitai's own calculated integers are - the value itself is exact
/// either way (see <see cref="KsValue"/>). Types are immutable and compare by value.</para>
/// </summary>
public sealed class KsType : IEquatable<KsType>
{
    private KsType(KsTypeKind kind, int bits = 0, bool isSigned = false, bool isBitField = false, KsType? element = null, IExpressionEnum? enumDefinition = null, IExpressionUserType? userType = null)
    {
        this.Kind = kind;
        this.Bits = bits;
        this.IsSigned = isSigned;
        this.IsBitField = isBitField;
        this.Element = element;
        this.EnumDefinition = enumDefinition;
        this.UserType = userType;
    }

    /// <summary>An integer of no particular width: a literal, or the result of arithmetic.</summary>
    public static KsType Integer { get; } = new(KsTypeKind.Integer, isSigned: true);

    /// <summary>A float of no particular width.</summary>
    public static KsType Float { get; } = new(KsTypeKind.Float);

    /// <summary>A boolean.</summary>
    public static KsType Boolean { get; } = new(KsTypeKind.Boolean);

    /// <summary>A string.</summary>
    public static KsType String { get; } = new(KsTypeKind.String);

    /// <summary>A byte array.</summary>
    public static KsType Bytes { get; } = new(KsTypeKind.Bytes);

    /// <summary>A stream: <c>_io</c>.</summary>
    public static KsType Stream { get; } = new(KsTypeKind.Stream);

    /// <summary>
    /// A value whose type is not known statically: a <c>_parent</c> with more than one possible
    /// type, a ternary between two user types. Only <c>.as&lt;T&gt;</c> applies to it.
    /// </summary>
    public static KsType Any { get; } = new(KsTypeKind.Any);

    /// <summary>What sort of type this is.</summary>
    public KsTypeKind Kind { get; }

    /// <summary>
    /// An integer's width in bits (8, 16, 32 or 64 for <c>uN</c>/<c>sN</c>, 1..64 for <c>bN</c>), or
    /// a float's (32 or 64); 0 when not known.
    /// </summary>
    public int Bits { get; }

    /// <summary>Whether an integer is signed: <c>sN</c> and <see cref="Integer"/> are, <c>uN</c> and <c>bN</c> are not.</summary>
    public bool IsSigned { get; }

    /// <summary>Whether an integer is a bit field (<c>bN</c>).</summary>
    public bool IsBitField { get; }

    /// <summary>An array's element type; null for anything else.</summary>
    public KsType? Element { get; }

    /// <summary>An enum type's enum; null for anything else.</summary>
    public IExpressionEnum? EnumDefinition { get; }

    /// <summary>A user type's definition; null for anything else.</summary>
    public IExpressionUserType? UserType { get; }

    /// <summary>Whether this is an integer or a float.</summary>
    public bool IsNumeric => this.Kind is KsTypeKind.Integer or KsTypeKind.Float;

    /// <summary>An unsigned integer of <paramref name="bytes"/> bytes: <c>u1</c>, <c>u2</c>, <c>u4</c> or <c>u8</c>.</summary>
    /// <param name="bytes">1, 2, 4 or 8.</param>
    public static KsType Unsigned(int bytes) => new(KsTypeKind.Integer, CheckWidth(bytes) * 8);

    /// <summary>A signed integer of <paramref name="bytes"/> bytes: <c>s1</c>, <c>s2</c>, <c>s4</c> or <c>s8</c>.</summary>
    /// <param name="bytes">1, 2, 4 or 8.</param>
    public static KsType Signed(int bytes) => new(KsTypeKind.Integer, CheckWidth(bytes) * 8, isSigned: true);

    /// <summary>
    /// A bit field of <paramref name="bits"/> bits, <c>b2</c>..<c>b64</c>. (<c>b1</c> is a boolean in
    /// Kaitai, so a <c>b1</c> attribute's type is <see cref="Boolean"/>; this accepts 1 for a caller
    /// that wants the integer anyway.)
    /// </summary>
    /// <param name="bits">1 to 64.</param>
    public static KsType BitField(int bits)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bits, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bits, 64);
        return new(KsTypeKind.Integer, bits, isBitField: true);
    }

    /// <summary>A float of <paramref name="bytes"/> bytes: <c>f4</c> or <c>f8</c>.</summary>
    /// <param name="bytes">4 or 8.</param>
    public static KsType FloatOf(int bytes)
    {
        if (bytes is not (4 or 8))
        {
            throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "A float is 4 or 8 bytes.");
        }

        return new(KsTypeKind.Float, bytes * 8);
    }

    /// <summary>An array of <paramref name="element"/>.</summary>
    /// <param name="element">The element type.</param>
    public static KsType ArrayOf(KsType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new(KsTypeKind.Array, element: element);
    }

    /// <summary>The enum type <paramref name="definition"/>.</summary>
    /// <param name="definition">The enum.</param>
    public static KsType EnumOf(IExpressionEnum definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new(KsTypeKind.Enum, enumDefinition: definition);
    }

    /// <summary>The user type <paramref name="definition"/>.</summary>
    /// <param name="definition">The type.</param>
    public static KsType UserTypeOf(IExpressionUserType definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new(KsTypeKind.UserType, userType: definition);
    }

    /// <summary>
    /// The built-in type <paramref name="name"/> names, as a <c>type:</c> key or a cast writes it:
    /// <c>u1</c>..<c>u8</c> and <c>s1</c>..<c>s8</c> (with or without <c>le</c>/<c>be</c>),
    /// <c>b1</c>..<c>b64</c> (with or without <c>le</c>/<c>be</c>; <c>b1</c> is a boolean),
    /// <c>f4</c>/<c>f8</c>, <c>str</c>, <c>strz</c>, <c>bytes</c> and <c>bool</c>. Null for any other
    /// name, which is a user type for the scope to resolve.
    /// </summary>
    /// <param name="name">The type's name.</param>
    public static KsType? FindBuiltIn(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        switch (name)
        {
            case "str" or "strz":
                return String;
            case "bytes":
                return Bytes;
            case "bool":
                return Boolean;
            case "io":
                return Stream;
        }

        var core = name.AsSpan();
        if (core.EndsWith("le", StringComparison.Ordinal) || core.EndsWith("be", StringComparison.Ordinal))
        {
            core = core[..^2];
        }

        if (core.Length < 2 || !int.TryParse(core[1..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var width) || core[1] == '0')
        {
            return null;
        }

        return core[0] switch
        {
            'u' when width is 1 or 2 or 4 or 8 => Unsigned(width),
            's' when width is 1 or 2 or 4 or 8 => Signed(width),
            'f' when width is 4 or 8 => FloatOf(width),
            'b' when width == 1 => Boolean,
            'b' when width is > 1 and <= 64 => BitField(width),
            _ => null,
        };
    }

    /// <inheritdoc/>
    public bool Equals(KsType? other)
        => other is not null
           && other.Kind == this.Kind
           && other.Bits == this.Bits
           && other.IsSigned == this.IsSigned
           && other.IsBitField == this.IsBitField
           && ReferenceEquals(other.EnumDefinition, this.EnumDefinition)
           && ReferenceEquals(other.UserType, this.UserType)
           && (other.Element is null ? this.Element is null : other.Element.Equals(this.Element));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => this.Equals(obj as KsType);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(this.Kind, this.Bits, this.IsSigned, this.EnumDefinition, this.UserType, this.Element);

    /// <summary>The type as Kaitai writes it: <c>u4</c>, <c>integer</c>, <c>str</c>, <c>bytes</c>, <c>animal</c> (an enum), <c>u1[]</c>.</summary>
    public override string ToString() => this.Kind switch
    {
        KsTypeKind.Integer when this.Bits == 0 => "integer",
        KsTypeKind.Integer when this.IsBitField => $"b{this.Bits}",
        KsTypeKind.Integer => $"{(this.IsSigned ? 's' : 'u')}{this.Bits / 8}",
        KsTypeKind.Float => this.Bits == 0 ? "float" : $"f{this.Bits / 8}",
        KsTypeKind.Boolean => "bool",
        KsTypeKind.String => "str",
        KsTypeKind.Bytes => "bytes",
        KsTypeKind.Enum => $"enum {this.EnumDefinition!.Name}",
        KsTypeKind.UserType => this.UserType!.Name,
        KsTypeKind.Array => $"{this.Element}[]",
        KsTypeKind.Stream => "io",
        _ => "any",
    };

    private static int CheckWidth(int bytes)
    {
        if (bytes is not (1 or 2 or 4 or 8))
        {
            throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "An integer is 1, 2, 4 or 8 bytes.");
        }

        return bytes;
    }
}

/// <summary>The sorts of <see cref="KsType"/>.</summary>
public enum KsTypeKind : byte
{
    /// <summary>Not known statically; only a cast applies.</summary>
    Any,

    /// <summary>An integer.</summary>
    Integer,

    /// <summary>A float.</summary>
    Float,

    /// <summary>A boolean.</summary>
    Boolean,

    /// <summary>A string.</summary>
    String,

    /// <summary>A byte array.</summary>
    Bytes,

    /// <summary>A number of a named enum.</summary>
    Enum,

    /// <summary>An object of a user type.</summary>
    UserType,

    /// <summary>An array.</summary>
    Array,

    /// <summary>A stream.</summary>
    Stream,
}
