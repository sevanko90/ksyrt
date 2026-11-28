using Ksyrt.Expressions;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Attributes;

/// <summary>What one element of an attribute is read as.</summary>
internal enum ShapeKind : byte
{
    /// <summary><c>u1</c>..<c>u8</c>, <c>s1</c>..<c>s8</c>: a whole number of bytes.</summary>
    Integer,

    /// <summary><c>f4</c>, <c>f8</c>.</summary>
    Float,

    /// <summary><c>b1</c>..<c>b64</c>: a number of bits, <c>b1</c> being a boolean.</summary>
    Bits,

    /// <summary><c>bytes</c>, or an attribute with no type: bytes by size, to the end, or to a terminator.</summary>
    Bytes,

    /// <summary><c>str</c>: bytes decoded as text.</summary>
    Str,

    /// <summary><c>strz</c>: text up to a zero terminator.</summary>
    Strz,

    /// <summary>A user type of the spec.</summary>
    User,
}

/// <summary>Which byte order a number is written with.</summary>
internal enum Endian : byte
{
    /// <summary>The type's: <c>meta/endian</c>, possibly switched at run time.</summary>
    Inherit,

    /// <summary>Little-endian, by <c>le</c> in the type's name.</summary>
    Little,

    /// <summary>Big-endian, by <c>be</c> in the type's name.</summary>
    Big,
}

/// <summary>One thing an element can be read as: a number, a string, a user type. A switch has several.</summary>
internal sealed class Shape
{
    /// <summary>What it is.</summary>
    public ShapeKind Kind { get; init; }

    /// <summary>The type as expressions see it (before an <c>enum</c> is applied).</summary>
    public KsType Type { get; init; } = KsType.Any;

    /// <summary>The width in bytes of an <see cref="ShapeKind.Integer"/> or <see cref="ShapeKind.Float"/>.</summary>
    public int Width { get; init; }

    /// <summary>Whether an <see cref="ShapeKind.Integer"/> is signed.</summary>
    public bool Signed { get; init; }

    /// <summary>The byte order of a number.</summary>
    public Endian Endian { get; init; }

    /// <summary>The width in bits of a <see cref="ShapeKind.Bits"/> number.</summary>
    public int Bits { get; init; }

    /// <summary>Whether a <see cref="ShapeKind.Bits"/> number is read least significant bit first.</summary>
    public bool BitsLittleEndian { get; init; }

    /// <summary>The user type of a <see cref="ShapeKind.User"/>.</summary>
    public TypeDefinition? User { get; init; }

    /// <summary>The arguments given to a user type's parameters, compiled in the attribute's scope.</summary>
    public KsExpression[] Arguments { get; init; } = [];

    /// <summary>The text of the type as written, for messages.</summary>
    public string Text { get; init; } = string.Empty;
}

/// <summary>A <c>type: {switch-on, cases}</c>: which shape an element has depends on a value.</summary>
internal sealed class SwitchPlan
{
    /// <summary>The expression the switch is on.</summary>
    public required KsExpression On { get; init; }

    /// <summary>The case keys, each paired with the entry of <see cref="Shapes"/> at the same place.</summary>
    public required KsExpression[] Keys { get; init; }

    /// <summary>What each case reads as.</summary>
    public required Shape[] Shapes { get; init; }

    /// <summary>The <c>_</c> case; null when there is none.</summary>
    public Shape? Else { get; init; }
}

/// <summary>
/// How one element of an attribute is placed and read: its shape (or a switch of shapes), and
/// what <c>size</c>, <c>size-eos</c>, <c>terminator</c>, <c>pad-right</c>, <c>encoding</c> and
/// <c>contents</c> say about its bytes.
/// </summary>
internal sealed class ElementPlan
{
    /// <summary>The shape; null when <see cref="Switch"/> is set.</summary>
    public Shape? Shape { get; init; }

    /// <summary>The switch; null when there is a single <see cref="Shape"/>.</summary>
    public SwitchPlan? Switch { get; init; }

    /// <summary>How the element's length is given.</summary>
    public SizeMode SizeMode { get; init; }

    /// <summary>The <c>size</c> expression, when <see cref="SizeMode"/> is <see cref="SizeMode.Expression"/>.</summary>
    public KsExpression? SizeExpression { get; init; }

    /// <summary>The <c>size</c> in bytes when it is a constant; -1 otherwise.</summary>
    public long StaticSize { get; init; } = -1;

    /// <summary>The <c>terminator</c> byte; -1 when there is none.</summary>
    public int Terminator { get; init; } = -1;

    /// <summary>Whether the terminator is part of the value (<c>include</c>).</summary>
    public bool IncludeTerminator { get; init; }

    /// <summary>Whether a read with no size moves past the terminator (<c>consume</c>, true by default).</summary>
    public bool ConsumeTerminator { get; init; } = true;

    /// <summary>Whether a terminator that is never found is an error (<c>eos-error</c>, true by default).</summary>
    public bool EndOfStreamIsError { get; init; } = true;

    /// <summary>The <c>pad-right</c> byte; -1 when there is none.</summary>
    public int PadRight { get; init; } = -1;

    /// <summary>The text encoding of a string; null when none was given and none was inherited.</summary>
    public KsEncoding? Encoding { get; init; }

    /// <summary>Why <see cref="Encoding"/> is null, when it is.</summary>
    public string? EncodingProblem { get; init; }

    /// <summary>The bytes <c>contents</c> says the attribute holds; null when it does not say.</summary>
    public byte[]? Contents { get; init; }

    /// <summary>The element's size in bits when it is the same for every element and known from the spec alone; -1 otherwise. What makes an array of them arithmetic.</summary>
    public long FixedBits { get; set; } = -1;

    /// <summary>The <c>parent</c> expression, when the attribute names its element's parent.</summary>
    public KsExpression? ParentExpression { get; init; }

    /// <summary>Whether <c>parent: false</c> says the element has no parent.</summary>
    public bool HasNoParent { get; init; }
}

/// <summary>How an element's length is given.</summary>
internal enum SizeMode : byte
{
    /// <summary>Not given: the type's own (a number's width, a user type's parse, a terminator).</summary>
    None,

    /// <summary><c>size: expression</c>.</summary>
    Expression,

    /// <summary><c>size-eos: true</c>: to the end of the stream.</summary>
    ToEnd,
}

/// <summary>Whether an attribute repeats, and how its count is found.</summary>
internal enum RepeatKind : byte
{
    /// <summary>It does not.</summary>
    None,

    /// <summary><c>repeat: expr</c>: a count.</summary>
    Count,

    /// <summary><c>repeat: until</c>: up to and including the first element the condition holds for.</summary>
    Until,

    /// <summary><c>repeat: eos</c>: to the end of the stream.</summary>
    ToEnd,
}
