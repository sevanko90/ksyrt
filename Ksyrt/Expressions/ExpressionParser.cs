using System;
using System.Collections.Generic;

namespace Ksyrt.Expressions;

/// <summary>
/// Parses Kaitai's expression language to a syntax tree. A malformed expression is a result with
/// diagnostics at their offsets, never an exception.
///
/// <para>Precedence, loosest first, as Kaitai's grammar has it (derived from Python's, so the
/// bitwise operators bind tighter than comparisons, and <c>not</c> looser): the ternary
/// <c>c ? a : b</c> (right-associative); <c>or</c>; <c>and</c>; <c>not</c>; one comparison
/// (<c>== != &lt; &lt;= &gt; &gt;=</c>, which do not chain); <c>|</c>; <c>^</c>; <c>&amp;</c>;
/// <c>&lt;&lt; &gt;&gt;</c>; <c>+ -</c>; <c>* / %</c>; unary <c>-</c> and <c>~</c>; then member
/// access, calls, indexing and <c>.as&lt;&gt;</c>. Every binary operator is left-associative.</para>
/// </summary>
public static class ExpressionParser
{
    /// <summary>Parses <paramref name="text"/> as one expression.</summary>
    /// <param name="text">The expression, as the <c>.ksy</c> scalar's text holds it.</param>
    public static ParsedExpression Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var diagnostics = new List<ExpressionDiagnostic>();
        var syntax = Parser.ParseWhole(text, 0, text.Length, diagnostics);
        return new ParsedExpression(text, diagnostics.Count == 0 ? syntax : null, diagnostics);
    }

    /// <summary>
    /// Parses <paramref name="text"/> as a reference with optional arguments, the way a
    /// <c>type:</c> (<c>my_type(1, x + 2)</c>, <c>outer::inner</c>, <c>u4le</c>) or a
    /// <c>process:</c> (<c>xor(key)</c>, <c>zlib</c>, a custom <c>my.pkg.custom_fx(7)</c>) writes
    /// one: names joined by <c>::</c> or <c>.</c>, then the arguments, which are expressions. What
    /// the names mean is the reader's business; so is which separator a key allows.
    /// </summary>
    /// <param name="text">The reference.</param>
    public static ParsedReference ParseReference(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var diagnostics = new List<ExpressionDiagnostic>();
        var parser = new Parser(text, new ExpressionLexer(text, 0, text.Length, diagnostics), diagnostics);
        var reference = parser.ParseReference();
        return reference is null
            ? new ParsedReference(text, [], null, diagnostics)
            : new ParsedReference(text, reference.Value.Path, reference.Value.Arguments, diagnostics);
    }

    private sealed class Parser(string text, ExpressionLexer lexer, List<ExpressionDiagnostic> diagnostics)
    {
        private readonly List<Lexeme> lexemes = [];
        private int next;

        private Lexeme Current
        {
            get
            {
                if (this.next == this.lexemes.Count)
                {
                    this.lexemes.Add(lexer.Next());
                }

                return this.lexemes[this.next];
            }
        }

        public static ExpressionSyntax? ParseWhole(string text, int start, int end, List<ExpressionDiagnostic> diagnostics)
        {
            var parser = new Parser(text, new ExpressionLexer(text, start, end, diagnostics), diagnostics);
            if (parser.Current.Kind == LexemeKind.End)
            {
                diagnostics.Add(new(ExpressionProblem.Syntax, start, end - start, "The expression is empty."));
                return null;
            }

            var syntax = parser.ParseTernary();
            if (syntax is null)
            {
                return null;
            }

            if (parser.Current.Kind != LexemeKind.End)
            {
                return parser.Fail(parser.Current, $"Expected the end of the expression, found {parser.Describe(parser.Current)}.");
            }

            return syntax;
        }

        public (IReadOnlyList<string> Path, IReadOnlyList<ExpressionSyntax>? Arguments)? ParseReference()
        {
            if (!IsWord(this.Current.Kind))
            {
                this.Fail(this.Current, $"Expected a name, found {this.Describe(this.Current)}.");
                return null;
            }

            var path = new List<string> { this.Take().Text! };
            while (this.Current.Kind is LexemeKind.DoubleColon or LexemeKind.Dot)
            {
                var separator = this.Take();
                if (!IsWord(this.Current.Kind))
                {
                    this.Fail(separator, $"Expected a name after '{text.Substring(separator.Offset, separator.Length)}'.");
                    return null;
                }

                path.Add(this.Take().Text!);
            }

            List<ExpressionSyntax>? arguments = null;
            if (this.Current.Kind == LexemeKind.OpenParen)
            {
                arguments = this.ParseArguments(this.Take());
                if (arguments is null)
                {
                    return null;
                }
            }

            if (this.Current.Kind != LexemeKind.End)
            {
                this.Fail(this.Current, $"Expected the end of the reference, found {this.Describe(this.Current)}.");
                return null;
            }

            return (path, arguments);
        }

        private ExpressionSyntax? ParseTernary()
        {
            var start = this.Current.Offset;
            var condition = this.ParseOr();
            if (condition is null || this.Current.Kind != LexemeKind.Question)
            {
                return condition;
            }

            var question = this.Take();
            var whenTrue = this.ParseOperand(question, this.ParseTernary);
            if (whenTrue is null)
            {
                return null;
            }

            if (this.Current.Kind != LexemeKind.Colon)
            {
                return this.Fail(this.Current.Kind == LexemeKind.End ? question : this.Current, "Expected ':' and the value when the condition is false.");
            }

            var colon = this.Take();
            var whenFalse = this.ParseOperand(colon, this.ParseTernary);
            return whenFalse is null ? null : new ConditionalSyntax(start, this.LastEnd - start, condition, whenTrue, whenFalse);
        }

        private ExpressionSyntax? ParseOr() => this.ParseLeftAssociative(this.ParseAnd, static kind => kind == LexemeKind.Or ? BinaryOperator.Or : null);

        private ExpressionSyntax? ParseAnd() => this.ParseLeftAssociative(this.ParseNot, static kind => kind == LexemeKind.And ? BinaryOperator.And : null);

        private ExpressionSyntax? ParseNot()
        {
            if (this.Current.Kind != LexemeKind.Not)
            {
                return this.ParseComparison();
            }

            var not = this.Take();
            var operand = this.ParseOperand(not, this.ParseNot);
            return operand is null ? null : new UnarySyntax(not.Offset, this.LastEnd - not.Offset, UnaryOperator.Not, operand);
        }

        private ExpressionSyntax? ParseComparison()
        {
            var start = this.Current.Offset;
            var left = this.ParseBitOr();
            if (left is null || ComparisonOf(this.Current.Kind) is not { } op)
            {
                return left;
            }

            var operatorLexeme = this.Take();
            var right = this.ParseOperand(operatorLexeme, this.ParseBitOr);
            if (right is null)
            {
                return null;
            }

            if (ComparisonOf(this.Current.Kind) is not null)
            {
                return this.Fail(this.Current, "Comparisons do not chain: write 'a < b and b < c'.");
            }

            return new BinarySyntax(start, this.LastEnd - start, op, operatorLexeme.Offset, left, right);
        }

        private ExpressionSyntax? ParseBitOr() => this.ParseLeftAssociative(this.ParseBitXor, static kind => kind == LexemeKind.Pipe ? BinaryOperator.BitOr : null);

        private ExpressionSyntax? ParseBitXor() => this.ParseLeftAssociative(this.ParseBitAnd, static kind => kind == LexemeKind.Caret ? BinaryOperator.BitXor : null);

        private ExpressionSyntax? ParseBitAnd() => this.ParseLeftAssociative(this.ParseShift, static kind => kind == LexemeKind.Ampersand ? BinaryOperator.BitAnd : null);

        private ExpressionSyntax? ParseShift() => this.ParseLeftAssociative(this.ParseAdditive, static kind => kind switch
        {
            LexemeKind.ShiftLeft => BinaryOperator.ShiftLeft,
            LexemeKind.ShiftRight => BinaryOperator.ShiftRight,
            _ => null,
        });

        private ExpressionSyntax? ParseAdditive() => this.ParseLeftAssociative(this.ParseMultiplicative, static kind => kind switch
        {
            LexemeKind.Plus => BinaryOperator.Add,
            LexemeKind.Minus => BinaryOperator.Subtract,
            _ => null,
        });

        private ExpressionSyntax? ParseMultiplicative() => this.ParseLeftAssociative(this.ParseUnary, static kind => kind switch
        {
            LexemeKind.Star => BinaryOperator.Multiply,
            LexemeKind.Slash => BinaryOperator.Divide,
            LexemeKind.Percent => BinaryOperator.Modulo,
            _ => null,
        });

        private ExpressionSyntax? ParseLeftAssociative(Func<ExpressionSyntax?> operand, Func<LexemeKind, BinaryOperator?> operatorOf)
        {
            var start = this.Current.Offset;
            var left = operand();
            while (left is not null && operatorOf(this.Current.Kind) is { } op)
            {
                var operatorLexeme = this.Take();
                var right = this.ParseOperand(operatorLexeme, operand);
                if (right is null)
                {
                    return null;
                }

                left = new BinarySyntax(start, this.LastEnd - start, op, operatorLexeme.Offset, left, right);
            }

            return left;
        }

        private ExpressionSyntax? ParseUnary()
        {
            var op = this.Current.Kind switch
            {
                LexemeKind.Minus => UnaryOperator.Negate,
                LexemeKind.Tilde => UnaryOperator.Complement,
                _ => (UnaryOperator?)null,
            };

            if (op is null)
            {
                return this.ParsePostfix();
            }

            var operatorLexeme = this.Take();
            var operand = this.ParseOperand(operatorLexeme, this.ParseUnary);
            return operand is null ? null : new UnarySyntax(operatorLexeme.Offset, this.LastEnd - operatorLexeme.Offset, op.Value, operand);
        }

        private ExpressionSyntax? ParsePostfix()
        {
            var start = this.Current.Offset;
            var target = this.ParsePrimary();
            while (target is not null)
            {
                if (this.Current.Kind == LexemeKind.Dot)
                {
                    var dot = this.Take();
                    if (this.Current.Kind != LexemeKind.Name)
                    {
                        return this.Fail(this.Current.Kind == LexemeKind.End ? dot : this.Current, "Expected a member or method name after '.'.");
                    }

                    var name = this.Take();
                    if (name.Text == "as" && this.Current.Kind == LexemeKind.Less)
                    {
                        var targetType = this.ParseTypeArgument(name);
                        if (targetType is null)
                        {
                            return null;
                        }

                        target = new CastSyntax(start, this.LastEnd - start, target, targetType);
                    }
                    else if (this.Current.Kind == LexemeKind.OpenParen)
                    {
                        var arguments = this.ParseArguments(this.Take());
                        if (arguments is null)
                        {
                            return null;
                        }

                        target = new CallSyntax(start, this.LastEnd - start, target, name.Text!, name.Offset, arguments);
                    }
                    else
                    {
                        target = new MemberSyntax(start, this.LastEnd - start, target, name.Text!, name.Offset);
                    }
                }
                else if (this.Current.Kind == LexemeKind.OpenBracket)
                {
                    var open = this.Take();
                    var index = this.ParseOperand(open, this.ParseTernary);
                    if (index is null)
                    {
                        return null;
                    }

                    if (this.Current.Kind != LexemeKind.CloseBracket)
                    {
                        return this.Fail(open, "This '[' is not closed.");
                    }

                    this.Take();
                    target = new SubscriptSyntax(start, this.LastEnd - start, target, index);
                }
                else
                {
                    break;
                }
            }

            return target;
        }

        private ExpressionSyntax? ParsePrimary()
        {
            var lexeme = this.Current;
            switch (lexeme.Kind)
            {
                case LexemeKind.Integer:
                    this.Take();
                    return new IntegerLiteralSyntax(lexeme.Offset, lexeme.Length, lexeme.Integer);
                case LexemeKind.Float:
                    this.Take();
                    return new FloatLiteralSyntax(lexeme.Offset, lexeme.Length, lexeme.Float);
                case LexemeKind.String:
                    this.Take();
                    return new StringLiteralSyntax(lexeme.Offset, lexeme.Length, lexeme.Text!);
                case LexemeKind.True or LexemeKind.False:
                    this.Take();
                    return new BooleanLiteralSyntax(lexeme.Offset, lexeme.Length, lexeme.Kind == LexemeKind.True);
                case LexemeKind.InterpolatedString:
                    this.Take();
                    return this.ParseInterpolated(lexeme);
                case LexemeKind.OpenParen:
                    var open = this.Take();
                    var inner = this.ParseOperand(open, this.ParseTernary);
                    if (inner is null)
                    {
                        return null;
                    }

                    if (this.Current.Kind != LexemeKind.CloseParen)
                    {
                        return this.Current.Kind == LexemeKind.End
                            ? this.Fail(open, "This '(' is not closed.")
                            : this.Fail(this.Current, $"Expected ')', found {this.Describe(this.Current)}.");
                    }

                    this.Take();
                    return inner;
                case LexemeKind.OpenBracket:
                    return this.ParseArrayLiteral();
                case LexemeKind.Name:
                    return this.ParseNamed();
                default:
                    return this.Fail(lexeme, $"Expected a value, found {this.Describe(lexeme)}.");
            }
        }

        private ExpressionSyntax? ParseNamed()
        {
            var first = this.Take();
            if (first.Text is "sizeof" or "bitsizeof" && this.Current.Kind == LexemeKind.Less)
            {
                var measured = this.ParseTypeArgument(first);
                return measured is null
                    ? null
                    : new SizeOfSyntax(first.Offset, this.lexemes[this.next - 1].End - first.Offset, measured, first.Text == "bitsizeof");
            }

            if (this.Current.Kind != LexemeKind.DoubleColon)
            {
                return new NameSyntax(first.Offset, first.Length, first.Text!);
            }

            var path = new List<string> { first.Text! };
            var last = first;
            while (this.Current.Kind == LexemeKind.DoubleColon)
            {
                var separator = this.Take();
                if (this.Current.Kind != LexemeKind.Name)
                {
                    return this.Fail(separator, "Expected a name after '::'.");
                }

                last = this.Take();
                path.Add(last.Text!);
            }

            var member = path[^1];
            path.RemoveAt(path.Count - 1);
            return new EnumLiteralSyntax(first.Offset, last.End - first.Offset, path, member);
        }

        private ExpressionSyntax? ParseArrayLiteral()
        {
            var open = this.Take();
            var elements = new List<ExpressionSyntax>();
            if (this.Current.Kind == LexemeKind.CloseBracket)
            {
                var empty = this.Take();
                return new ArrayLiteralSyntax(open.Offset, empty.End - open.Offset, elements);
            }

            var after = open;
            while (true)
            {
                var element = this.ParseOperand(after, this.ParseTernary);
                if (element is null)
                {
                    return null;
                }

                elements.Add(element);
                if (this.Current.Kind == LexemeKind.CloseBracket)
                {
                    var close = this.Take();
                    return new ArrayLiteralSyntax(open.Offset, close.End - open.Offset, elements);
                }

                if (this.Current.Kind != LexemeKind.Comma)
                {
                    return this.Current.Kind == LexemeKind.End
                        ? this.Fail(open, "This '[' is not closed.")
                        : this.Fail(this.Current, $"Expected ',' or ']', found {this.Describe(this.Current)}.");
                }

                after = this.Take();
            }
        }

        /// <summary>The arguments after an opening parenthesis, through the closing one.</summary>
        private List<ExpressionSyntax>? ParseArguments(Lexeme open)
        {
            var arguments = new List<ExpressionSyntax>();
            if (this.Current.Kind == LexemeKind.CloseParen)
            {
                this.Take();
                return arguments;
            }

            var after = open;
            while (true)
            {
                if (this.Current.Kind == LexemeKind.End)
                {
                    this.Fail(open, "This '(' is not closed.");
                    return null;
                }

                if (after.Kind == LexemeKind.Comma && this.Current.Kind == LexemeKind.CloseParen)
                {
                    this.Fail(after, "Expected an argument after ','.");
                    return null;
                }

                var argument = this.ParseOperand(after, this.ParseTernary);
                if (argument is null)
                {
                    return null;
                }

                arguments.Add(argument);
                if (this.Current.Kind == LexemeKind.CloseParen)
                {
                    this.Take();
                    return arguments;
                }

                if (this.Current.Kind != LexemeKind.Comma)
                {
                    this.Fail(this.Current.Kind == LexemeKind.End ? open : this.Current, this.Current.Kind == LexemeKind.End
                        ? "This '(' is not closed."
                        : $"Expected ',' or ')', found {this.Describe(this.Current)}.");
                    return null;
                }

                after = this.Take();
            }
        }

        /// <summary><c>&lt;type&gt;</c> after <c>as</c>, <c>sizeof</c> or <c>bitsizeof</c>: a path, and <c>[]</c> for an array.</summary>
        private TypeReferenceSyntax? ParseTypeArgument(Lexeme keyword)
        {
            var open = this.Take();
            if (this.Current.Kind != LexemeKind.Name)
            {
                this.Fail(this.Current.Kind == LexemeKind.End ? open : this.Current, $"Expected a type after '{keyword.Text}<'.");
                return null;
            }

            var first = this.Current;
            var path = new List<string> { this.Take().Text! };
            while (this.Current.Kind == LexemeKind.DoubleColon)
            {
                var separator = this.Take();
                if (this.Current.Kind != LexemeKind.Name)
                {
                    this.Fail(separator, "Expected a name after '::'.");
                    return null;
                }

                path.Add(this.Take().Text!);
            }

            var isArray = false;
            if (this.Current.Kind == LexemeKind.OpenBracket)
            {
                var bracket = this.Take();
                if (this.Current.Kind != LexemeKind.CloseBracket)
                {
                    this.Fail(bracket, "An array type is written 'type[]'.");
                    return null;
                }

                this.Take();
                isArray = true;
            }

            var typeEnd = this.lexemes[this.next - 1].End;
            if (this.Current.Kind != LexemeKind.Greater)
            {
                this.Fail(this.Current.Kind == LexemeKind.End ? open : this.Current, $"Expected '>' to end the type of '{keyword.Text}<'.");
                return null;
            }

            this.Take();
            return new TypeReferenceSyntax(first.Offset, typeEnd - first.Offset, path, isArray);
        }

        private InterpolatedStringSyntax? ParseInterpolated(Lexeme lexeme)
        {
            var parts = new List<ExpressionSyntax>();
            var contentEnd = lexeme.End - 1;
            var literalStart = lexeme.Offset + 2;
            var i = literalStart;
            var finder = new ExpressionLexer(text, i, contentEnd, diagnostics);
            while (i < contentEnd)
            {
                if (text[i] == '\\')
                {
                    i += 2;
                    continue;
                }

                if (text[i] != '{')
                {
                    i++;
                    continue;
                }

                if (!this.AddLiteralPart(parts, literalStart, i))
                {
                    return null;
                }

                var closing = finder.FindClosingBrace(i + 1);
                var part = ParseWhole(text, i + 1, closing, diagnostics);
                if (part is null)
                {
                    return null;
                }

                parts.Add(part);
                i = closing + 1;
                literalStart = i;
            }

            return this.AddLiteralPart(parts, literalStart, contentEnd)
                ? new InterpolatedStringSyntax(lexeme.Offset, lexeme.Length, parts)
                : null;
        }

        private bool AddLiteralPart(List<ExpressionSyntax> parts, int from, int to)
        {
            if (to == from)
            {
                return true;
            }

            var literal = ExpressionLexer.Unescape(text, from, to, diagnostics);
            if (literal is null)
            {
                return false;
            }

            parts.Add(new StringLiteralSyntax(from, to - from, literal));
            return true;
        }

        /// <summary>An operand after <paramref name="after"/>: a missing one is reported at that operator.</summary>
        private ExpressionSyntax? ParseOperand(Lexeme after, Func<ExpressionSyntax?> operand)
        {
            if (this.Current.Kind == LexemeKind.End)
            {
                return this.Fail(after, $"Expected a value after {this.Describe(after)}.");
            }

            return operand();
        }

        /// <summary>Where the last lexeme taken ends: a node ends there, closing parenthesis included.</summary>
        private int LastEnd => this.lexemes[this.next - 1].End;

        private Lexeme Take()
        {
            var taken = this.Current;
            this.next++;
            return taken;
        }

        private ExpressionSyntax? Fail(Lexeme at, string message)
        {
            if (this.Current.Kind == LexemeKind.Malformed || at.Kind == LexemeKind.Malformed)
            {
                // The lexer has said what is wrong with it.
                return null;
            }

            diagnostics.Add(new ExpressionDiagnostic(ExpressionProblem.Syntax, at.Offset, at.Length, message));
            return null;
        }

        private string Describe(Lexeme lexeme) => lexeme.Kind switch
        {
            LexemeKind.End => "the end of the expression",
            LexemeKind.Integer or LexemeKind.Float => $"the number '{text.Substring(lexeme.Offset, lexeme.Length)}'",
            LexemeKind.String or LexemeKind.InterpolatedString => "a string",
            LexemeKind.Name => $"the name '{lexeme.Text}'",
            _ => $"'{text.Substring(lexeme.Offset, lexeme.Length)}'",
        };

        /// <summary>A name, or a keyword, which in a reference is only a name: what it names is the reader's to judge.</summary>
        private static bool IsWord(LexemeKind kind) => kind is LexemeKind.Name or LexemeKind.True or LexemeKind.False or LexemeKind.And or LexemeKind.Or or LexemeKind.Not;

        private static BinaryOperator? ComparisonOf(LexemeKind kind) => kind switch
        {
            LexemeKind.EqualEqual => BinaryOperator.Equal,
            LexemeKind.NotEqual => BinaryOperator.NotEqual,
            LexemeKind.Less => BinaryOperator.Less,
            LexemeKind.LessOrEqual => BinaryOperator.LessOrEqual,
            LexemeKind.Greater => BinaryOperator.Greater,
            LexemeKind.GreaterOrEqual => BinaryOperator.GreaterOrEqual,
            _ => null,
        };

    }
}

/// <summary>An expression parsed: the tree, or the diagnostics saying why there is none.</summary>
public sealed class ParsedExpression
{
    internal ParsedExpression(string text, ExpressionSyntax? syntax, IReadOnlyList<ExpressionDiagnostic> diagnostics)
    {
        this.Text = text;
        this.Syntax = syntax;
        this.Diagnostics = diagnostics;
    }

    /// <summary>The expression's text, which every offset is into.</summary>
    public string Text { get; }

    /// <summary>The tree; null when the text did not parse.</summary>
    public ExpressionSyntax? Syntax { get; }

    /// <summary>The problems found; empty when the text parsed.</summary>
    public IReadOnlyList<ExpressionDiagnostic> Diagnostics { get; }

    /// <summary>Whether the text parsed.</summary>
    public bool Succeeded => this.Syntax is not null;
}

/// <summary>A reference with optional arguments parsed (<c>my_type(1, x)</c>, <c>xor(key)</c>, <c>zlib</c>).</summary>
public sealed class ParsedReference
{
    internal ParsedReference(string text, IReadOnlyList<string> path, IReadOnlyList<ExpressionSyntax>? arguments, IReadOnlyList<ExpressionDiagnostic> diagnostics)
    {
        this.Text = text;
        this.Path = path;
        this.Arguments = arguments;
        this.Diagnostics = diagnostics;
    }

    /// <summary>The reference's text, which every offset is into.</summary>
    public string Text { get; }

    /// <summary>The name's path: <c>outer::inner</c> is two names; empty when it did not parse.</summary>
    public IReadOnlyList<string> Path { get; }

    /// <summary>The arguments in parentheses; null when there were no parentheses, empty for <c>()</c>.</summary>
    public IReadOnlyList<ExpressionSyntax>? Arguments { get; }

    /// <summary>The problems found; empty when the text parsed.</summary>
    public IReadOnlyList<ExpressionDiagnostic> Diagnostics { get; }

    /// <summary>Whether the text parsed.</summary>
    public bool Succeeded => this.Diagnostics.Count == 0;
}
