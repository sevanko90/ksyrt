using System;
using Ksyrt.Specs;

namespace Ksyrt.Expressions;

/// <summary>
/// A problem found parsing or checking an expression: what kind, where in the expression's text
/// (<see cref="Offset"/> and <see cref="Length"/>, in UTF-16 characters), and a sentence. Never
/// thrown; collected, like a spec's diagnostics. <see cref="PositionIn"/> maps it to the
/// <c>.ksy</c> file through the scalar the expression was written in.
/// </summary>
/// <param name="Problem">What kind of problem it is, for a host or a test to match on.</param>
/// <param name="Offset">Where the problem starts in the expression's text (0-based).</param>
/// <param name="Length">How many characters it spans; 0 at the end of the text.</param>
/// <param name="Message">A sentence describing it.</param>
public sealed record ExpressionDiagnostic(ExpressionProblem Problem, int Offset, int Length, string Message)
{
    /// <summary>
    /// Where the problem is in the file, given the scalar the expression's text is the
    /// <see cref="SpecScalar.Text"/> of. Exact for a plain or single-quoted scalar on one line,
    /// and for a double-quoted one without escapes; for a block scalar it is the line the
    /// problem is on with the scalar's column, and otherwise the scalar's own position.
    /// </summary>
    /// <param name="scalar">The scalar the expression came from.</param>
    public SpecPosition PositionIn(SpecScalar scalar) => MapOffset(scalar, this.Offset);

    /// <summary>The diagnostic as <c>offset: message</c>.</summary>
    public override string ToString() => $"{this.Offset}: {this.Message}";

    /// <summary>What a spec's diagnostic calls this kind of problem when it is found in the spec's expression.</summary>
    internal SpecProblem AsSpecProblem() => this.Problem switch
    {
        ExpressionProblem.Syntax or ExpressionProblem.InvalidLiteral => SpecProblem.ExpressionSyntax,
        ExpressionProblem.InvalidName => SpecProblem.InvalidName,
        ExpressionProblem.UnknownName or ExpressionProblem.UnknownMember => SpecProblem.UnknownName,
        ExpressionProblem.WrongArguments => SpecProblem.WrongArguments,
        ExpressionProblem.TypeMismatch => SpecProblem.TypeMismatch,
        ExpressionProblem.UnknownEnum or ExpressionProblem.UnknownEnumMember => SpecProblem.UnknownEnum,
        ExpressionProblem.UnknownType => SpecProblem.UnknownType,
        ExpressionProblem.NoStaticSize => SpecProblem.NoStaticSize,
        _ => SpecProblem.UnknownEncoding,
    };

    /// <summary>
    /// Where <paramref name="offset"/> of <paramref name="scalar"/>'s text is in the file (see
    /// <see cref="PositionIn"/> for how exact that is).
    /// </summary>
    /// <param name="scalar">The scalar the text came from.</param>
    /// <param name="offset">The offset in its text.</param>
    public static SpecPosition MapOffset(SpecScalar scalar, int offset)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        var start = scalar.Position;
        var text = scalar.Text;
        if (!start.IsKnown)
        {
            return start;
        }

        offset = Math.Clamp(offset, 0, text.Length);
        var before = text.AsSpan(0, offset);
        switch (scalar.Style)
        {
            case SpecScalarStyle.Plain when !text.Contains('\n', StringComparison.Ordinal):
                return new SpecPosition(start.Line, start.Column + offset);
            case SpecScalarStyle.SingleQuoted when !text.Contains('\n', StringComparison.Ordinal):
                // Each ' in the text is '' in the file.
                return new SpecPosition(start.Line, start.Column + 1 + offset + before.Count('\''));
            case SpecScalarStyle.DoubleQuoted when text.AsSpan().IndexOfAny("\\\"\n\t") < 0:
                return new SpecPosition(start.Line, start.Column + 1 + offset);
            case SpecScalarStyle.Literal or SpecScalarStyle.Folded:
                return new SpecPosition(start.Line + 1 + before.Count('\n'), start.Column);
            default:
                return start;
        }
    }
}

/// <summary>The kinds of problem an expression can have.</summary>
public enum ExpressionProblem
{
    /// <summary>The text is not an expression: a missing operand, an unclosed bracket or string, a stray character.</summary>
    Syntax,

    /// <summary>A name that is not a Kaitai identifier: lower-case letters, digits and <c>_</c>.</summary>
    InvalidName,

    /// <summary>An integer literal above 2^64-1, or a malformed number or escape.</summary>
    InvalidLiteral,

    /// <summary>A name with no meaning where the expression is.</summary>
    UnknownName,

    /// <summary>A method or member the receiver's type does not have.</summary>
    UnknownMember,

    /// <summary>A method called with the wrong number or types of arguments.</summary>
    WrongArguments,

    /// <summary>An operator applied to types it does not take, or operands whose types cannot be combined.</summary>
    TypeMismatch,

    /// <summary>An enum literal naming an enum there is none of.</summary>
    UnknownEnum,

    /// <summary>An enum literal naming a member the enum does not have.</summary>
    UnknownEnumMember,

    /// <summary>A cast or <c>sizeof</c> naming a type there is none of.</summary>
    UnknownType,

    /// <summary><c>sizeof</c> of a type, or <c>_sizeof</c> of a value, whose size is not static.</summary>
    NoStaticSize,

    /// <summary>A <c>to_s</c> naming an encoding .NET cannot decode, or an encoding that is not a string literal.</summary>
    UnknownEncoding,
}
