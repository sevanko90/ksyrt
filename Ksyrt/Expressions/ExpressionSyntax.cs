using System;
using System.Collections.Generic;

namespace Ksyrt.Expressions;

/// <summary>
/// A node of a parsed expression. Every node records where it is in the expression's text
/// (<see cref="Offset"/> and <see cref="Length"/>, in UTF-16 characters), so a problem found in it
/// later - a type error, a failure at run time - points at the right characters, and through the
/// <c>SpecScalar</c> the text came from, at the right place in the <c>.ksy</c> file. Nodes are
/// immutable.
/// </summary>
public abstract class ExpressionSyntax
{
    private protected ExpressionSyntax(int offset, int length)
    {
        this.Offset = offset;
        this.Length = length;
    }

    /// <summary>Where the node starts in the expression's text.</summary>
    public int Offset { get; }

    /// <summary>How many characters of the text the node spans.</summary>
    public int Length { get; }

    /// <summary>Which kind of node this is.</summary>
    public abstract ExpressionSyntaxKind Kind { get; }
}

/// <summary>The kinds of <see cref="ExpressionSyntax"/>.</summary>
public enum ExpressionSyntaxKind
{
    /// <summary><see cref="IntegerLiteralSyntax"/>.</summary>
    IntegerLiteral,

    /// <summary><see cref="FloatLiteralSyntax"/>.</summary>
    FloatLiteral,

    /// <summary><see cref="StringLiteralSyntax"/>.</summary>
    StringLiteral,

    /// <summary><see cref="BooleanLiteralSyntax"/>.</summary>
    BooleanLiteral,

    /// <summary><see cref="ArrayLiteralSyntax"/>.</summary>
    ArrayLiteral,

    /// <summary><see cref="EnumLiteralSyntax"/>.</summary>
    EnumLiteral,

    /// <summary><see cref="InterpolatedStringSyntax"/>.</summary>
    InterpolatedString,

    /// <summary><see cref="NameSyntax"/>.</summary>
    Name,

    /// <summary><see cref="MemberSyntax"/>.</summary>
    Member,

    /// <summary><see cref="CallSyntax"/>.</summary>
    Call,

    /// <summary><see cref="SubscriptSyntax"/>.</summary>
    Subscript,

    /// <summary><see cref="CastSyntax"/>.</summary>
    Cast,

    /// <summary><see cref="SizeOfSyntax"/>.</summary>
    SizeOf,

    /// <summary><see cref="UnarySyntax"/>.</summary>
    Unary,

    /// <summary><see cref="BinarySyntax"/>.</summary>
    Binary,

    /// <summary><see cref="ConditionalSyntax"/>.</summary>
    Conditional,
}

/// <summary>An integer literal - decimal, <c>0x</c>, <c>0o</c> or <c>0b</c>, with <c>_</c> between digits - from 0 to 2^64-1. A minus sign is a <see cref="UnarySyntax"/>.</summary>
public sealed class IntegerLiteralSyntax : ExpressionSyntax
{
    internal IntegerLiteralSyntax(int offset, int length, Int128 number)
        : base(offset, length) => this.Number = number;

    /// <summary>The literal's number.</summary>
    public Int128 Number { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.IntegerLiteral;
}

/// <summary>A float literal: digits with a fraction (<c>1.5</c>), an exponent (<c>1e-3</c>) or both.</summary>
public sealed class FloatLiteralSyntax : ExpressionSyntax
{
    internal FloatLiteralSyntax(int offset, int length, double number)
        : base(offset, length) => this.Number = number;

    /// <summary>The literal's number.</summary>
    public double Number { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.FloatLiteral;
}

/// <summary>A string literal: <c>'raw'</c>, or <c>"escaped\n"</c> with its escapes undone.</summary>
public sealed class StringLiteralSyntax : ExpressionSyntax
{
    internal StringLiteralSyntax(int offset, int length, string text)
        : base(offset, length) => this.Text = text;

    /// <summary>The string the literal stands for.</summary>
    public string Text { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.StringLiteral;
}

/// <summary><c>true</c> or <c>false</c>.</summary>
public sealed class BooleanLiteralSyntax : ExpressionSyntax
{
    internal BooleanLiteralSyntax(int offset, int length, bool isTrue)
        : base(offset, length) => this.IsTrue = isTrue;

    /// <summary>Whether the literal is <c>true</c>.</summary>
    public bool IsTrue { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.BooleanLiteral;
}

/// <summary><c>[a, b, c]</c>: a byte array when every element is an integer literal from 0 to 255, otherwise an array.</summary>
public sealed class ArrayLiteralSyntax : ExpressionSyntax
{
    internal ArrayLiteralSyntax(int offset, int length, IReadOnlyList<ExpressionSyntax> elements)
        : base(offset, length) => this.Elements = elements;

    /// <summary>The elements, in order.</summary>
    public IReadOnlyList<ExpressionSyntax> Elements { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.ArrayLiteral;
}

/// <summary><c>animal::cat</c>, or with the types the enum is nested in, <c>outer::inner::animal::cat</c>.</summary>
public sealed class EnumLiteralSyntax : ExpressionSyntax
{
    internal EnumLiteralSyntax(int offset, int length, IReadOnlyList<string> enumPath, string memberName)
        : base(offset, length)
    {
        this.EnumPath = enumPath;
        this.MemberName = memberName;
    }

    /// <summary>The enum's path: any types it is nested in, then its name.</summary>
    public IReadOnlyList<string> EnumPath { get; }

    /// <summary>The member's name.</summary>
    public string MemberName { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.EnumLiteral;
}

/// <summary><c>f"abc={x}"</c>: literal text and <c>{expression}</c>s, joined into one string.</summary>
public sealed class InterpolatedStringSyntax : ExpressionSyntax
{
    internal InterpolatedStringSyntax(int offset, int length, IReadOnlyList<ExpressionSyntax> parts)
        : base(offset, length) => this.Parts = parts;

    /// <summary>The parts in order: <see cref="StringLiteralSyntax"/> for literal text, any other node for an interpolated expression.</summary>
    public IReadOnlyList<ExpressionSyntax> Parts { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.InterpolatedString;
}

/// <summary>A bare name: an attribute, instance, parameter, or a special name such as <c>_io</c>, <c>_parent</c> or <c>_</c>.</summary>
public sealed class NameSyntax : ExpressionSyntax
{
    internal NameSyntax(int offset, int length, string name)
        : base(offset, length) => this.Name = name;

    /// <summary>The name.</summary>
    public string Name { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Name;
}

/// <summary><c>target.name</c>: a member of a user type, or a method written without parentheses (<c>.length</c>, <c>.to_i</c>).</summary>
public sealed class MemberSyntax : ExpressionSyntax
{
    internal MemberSyntax(int offset, int length, ExpressionSyntax target, string memberName, int memberOffset)
        : base(offset, length)
    {
        this.Target = target;
        this.MemberName = memberName;
        this.MemberOffset = memberOffset;
    }

    /// <summary>What the member is of.</summary>
    public ExpressionSyntax Target { get; }

    /// <summary>The member's name.</summary>
    public string MemberName { get; }

    /// <summary>Where the member's name starts in the text.</summary>
    public int MemberOffset { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Member;
}

/// <summary><c>target.method(arguments)</c>: <c>.to_s('UTF-8')</c>, <c>.substring(1, 3)</c>, <c>.to_i(16)</c>.</summary>
public sealed class CallSyntax : ExpressionSyntax
{
    internal CallSyntax(int offset, int length, ExpressionSyntax target, string methodName, int methodOffset, IReadOnlyList<ExpressionSyntax> arguments)
        : base(offset, length)
    {
        this.Target = target;
        this.MethodName = methodName;
        this.MethodOffset = methodOffset;
        this.Arguments = arguments;
    }

    /// <summary>What the method is called on.</summary>
    public ExpressionSyntax Target { get; }

    /// <summary>The method's name.</summary>
    public string MethodName { get; }

    /// <summary>Where the method's name starts in the text.</summary>
    public int MethodOffset { get; }

    /// <summary>The arguments, in order; empty for <c>m()</c>.</summary>
    public IReadOnlyList<ExpressionSyntax> Arguments { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Call;
}

/// <summary><c>target[index]</c>: an element of an array or a byte of a byte array.</summary>
public sealed class SubscriptSyntax : ExpressionSyntax
{
    internal SubscriptSyntax(int offset, int length, ExpressionSyntax target, ExpressionSyntax index)
        : base(offset, length)
    {
        this.Target = target;
        this.Index = index;
    }

    /// <summary>The array.</summary>
    public ExpressionSyntax Target { get; }

    /// <summary>The element's index.</summary>
    public ExpressionSyntax Index { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Subscript;
}

/// <summary><c>target.as&lt;type&gt;</c>: the value read as another type.</summary>
public sealed class CastSyntax : ExpressionSyntax
{
    internal CastSyntax(int offset, int length, ExpressionSyntax target, TypeReferenceSyntax targetType)
        : base(offset, length)
    {
        this.Target = target;
        this.TargetType = targetType;
    }

    /// <summary>What is cast.</summary>
    public ExpressionSyntax Target { get; }

    /// <summary>The type it is cast to.</summary>
    public TypeReferenceSyntax TargetType { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Cast;
}

/// <summary><c>sizeof&lt;type&gt;</c> or <c>bitsizeof&lt;type&gt;</c>: a type's static size, in bytes or bits.</summary>
public sealed class SizeOfSyntax : ExpressionSyntax
{
    internal SizeOfSyntax(int offset, int length, TypeReferenceSyntax measured, bool inBits)
        : base(offset, length)
    {
        this.Measured = measured;
        this.InBits = inBits;
    }

    /// <summary>The type whose size is meant.</summary>
    public TypeReferenceSyntax Measured { get; }

    /// <summary>True for <c>bitsizeof</c>, false for <c>sizeof</c>.</summary>
    public bool InBits { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.SizeOf;
}

/// <summary>A prefix operator and its operand: <c>-x</c>, <c>~x</c>, <c>not x</c>.</summary>
public sealed class UnarySyntax : ExpressionSyntax
{
    internal UnarySyntax(int offset, int length, UnaryOperator op, ExpressionSyntax operand)
        : base(offset, length)
    {
        this.Operator = op;
        this.Operand = operand;
    }

    /// <summary>The operator.</summary>
    public UnaryOperator Operator { get; }

    /// <summary>What it applies to.</summary>
    public ExpressionSyntax Operand { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Unary;
}

/// <summary>An infix operator and its two operands.</summary>
public sealed class BinarySyntax : ExpressionSyntax
{
    internal BinarySyntax(int offset, int length, BinaryOperator op, int operatorOffset, ExpressionSyntax left, ExpressionSyntax right)
        : base(offset, length)
    {
        this.Operator = op;
        this.OperatorOffset = operatorOffset;
        this.Left = left;
        this.Right = right;
    }

    /// <summary>The operator.</summary>
    public BinaryOperator Operator { get; }

    /// <summary>Where the operator is in the text.</summary>
    public int OperatorOffset { get; }

    /// <summary>The left operand.</summary>
    public ExpressionSyntax Left { get; }

    /// <summary>The right operand.</summary>
    public ExpressionSyntax Right { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Binary;
}

/// <summary><c>condition ? whenTrue : whenFalse</c>; only the branch chosen is evaluated.</summary>
public sealed class ConditionalSyntax : ExpressionSyntax
{
    internal ConditionalSyntax(int offset, int length, ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse)
        : base(offset, length)
    {
        this.Condition = condition;
        this.WhenTrue = whenTrue;
        this.WhenFalse = whenFalse;
    }

    /// <summary>The condition, a boolean.</summary>
    public ExpressionSyntax Condition { get; }

    /// <summary>The result when the condition holds.</summary>
    public ExpressionSyntax WhenTrue { get; }

    /// <summary>The result when it does not.</summary>
    public ExpressionSyntax WhenFalse { get; }

    /// <inheritdoc/>
    public override ExpressionSyntaxKind Kind => ExpressionSyntaxKind.Conditional;
}

/// <summary>
/// A type as a cast or <c>sizeof</c> names it: a path (<c>u4</c>, <c>bytes</c>, <c>foo</c>,
/// <c>outer::inner</c>) and whether it is an array of that (<c>u1[]</c>).
/// </summary>
public sealed class TypeReferenceSyntax
{
    internal TypeReferenceSyntax(int offset, int length, IReadOnlyList<string> path, bool isArray)
    {
        this.Offset = offset;
        this.Length = length;
        this.Path = path;
        this.IsArray = isArray;
    }

    /// <summary>Where the reference starts in the text.</summary>
    public int Offset { get; }

    /// <summary>How many characters it spans.</summary>
    public int Length { get; }

    /// <summary>The type's path: any types it is nested in, then its name.</summary>
    public IReadOnlyList<string> Path { get; }

    /// <summary>Whether it is an array of the type.</summary>
    public bool IsArray { get; }

    /// <summary>The reference as written, without spaces: <c>outer::inner[]</c>.</summary>
    public override string ToString() => string.Join("::", this.Path) + (this.IsArray ? "[]" : string.Empty);
}

/// <summary>The prefix operators.</summary>
public enum UnaryOperator
{
    /// <summary><c>-</c>: negation, of an integer or a float.</summary>
    Negate,

    /// <summary><c>~</c>: bitwise complement, of an integer.</summary>
    Complement,

    /// <summary><c>not</c>: logical negation, of a boolean.</summary>
    Not,
}

/// <summary>The infix operators, from the tightest binding to the loosest.</summary>
public enum BinaryOperator
{
    /// <summary><c>*</c>.</summary>
    Multiply,

    /// <summary><c>/</c>: for integers, division rounding down (towards negative infinity).</summary>
    Divide,

    /// <summary><c>%</c>: for integers, the modulo, never negative for a positive divisor.</summary>
    Modulo,

    /// <summary><c>+</c>: addition, or concatenation of strings, byte arrays and arrays.</summary>
    Add,

    /// <summary><c>-</c>.</summary>
    Subtract,

    /// <summary><c>&lt;&lt;</c>.</summary>
    ShiftLeft,

    /// <summary><c>&gt;&gt;</c>: an arithmetic shift, rounding down.</summary>
    ShiftRight,

    /// <summary><c>&amp;</c>.</summary>
    BitAnd,

    /// <summary><c>^</c>.</summary>
    BitXor,

    /// <summary><c>|</c>.</summary>
    BitOr,

    /// <summary><c>==</c>.</summary>
    Equal,

    /// <summary><c>!=</c>.</summary>
    NotEqual,

    /// <summary><c>&lt;</c>.</summary>
    Less,

    /// <summary><c>&lt;=</c>.</summary>
    LessOrEqual,

    /// <summary><c>&gt;</c>.</summary>
    Greater,

    /// <summary><c>&gt;=</c>.</summary>
    GreaterOrEqual,

    /// <summary><c>and</c>: evaluates its right operand only when the left is true.</summary>
    And,

    /// <summary><c>or</c>: evaluates its right operand only when the left is false.</summary>
    Or,
}
