using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Ksyrt.Specs;

namespace Ksyrt.Expressions;

/// <summary>The kinds of <see cref="Lexeme"/>.</summary>
internal enum LexemeKind : byte
{
    End,
    Malformed,
    Integer,
    Float,
    String,
    InterpolatedString,
    Name,
    And,
    Or,
    Not,
    True,
    False,
    OpenParen,
    CloseParen,
    OpenBracket,
    CloseBracket,
    Comma,
    Dot,
    Question,
    Colon,
    DoubleColon,
    Plus,
    Minus,
    Star,
    Slash,
    Percent,
    ShiftLeft,
    ShiftRight,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    EqualEqual,
    NotEqual,
    Ampersand,
    Pipe,
    Caret,
    Tilde,
}

/// <summary>
/// One lexeme of an expression: its kind and place, and for a literal what it stands for. For an
/// interpolated string, <see cref="Text"/> is null and the content is re-read from the source.
/// </summary>
internal readonly record struct Lexeme(LexemeKind Kind, int Offset, int Length, string? Text = null, Int128 Integer = default, double Float = 0)
{
    public int End => this.Offset + this.Length;
}

/// <summary>
/// Splits an expression's text (or a part of it, for an f-string's <c>{...}</c>) into lexemes.
/// Stops at the first malformed one with a diagnostic; positions are offsets in the whole text.
/// </summary>
internal sealed class ExpressionLexer(string text, int start, int end, List<ExpressionDiagnostic> diagnostics)
{
    private int position = start;

    private bool failed;

    /// <summary>
    /// The next lexeme: <see cref="LexemeKind.End"/> at the end, or <see cref="LexemeKind.Malformed"/>
    /// (with its diagnostic added) for one that is not a lexeme, and every time after that. Read on
    /// demand, so a parse error before a malformed lexeme is the one reported.
    /// </summary>
    public Lexeme Next()
    {
        if (this.failed)
        {
            return new Lexeme(LexemeKind.Malformed, this.position, 0);
        }

        if (this.TryRead(out var lexeme))
        {
            return lexeme;
        }

        this.failed = true;
        return new Lexeme(LexemeKind.Malformed, this.position, 0);
    }

    /// <summary>
    /// Undoes a double-quoted string's escapes between <paramref name="from"/> and
    /// <paramref name="to"/>: <c>\a \b \t \n \v \f \r \e \" \' \\</c>, an octal code of one to three
    /// digits (<c>\0</c>, <c>\123</c>) and <c>\u</c> with exactly four hex digits.
    /// </summary>
    public static string? Unescape(string text, int from, int to, List<ExpressionDiagnostic> diagnostics)
    {
        var slash = text.AsSpan(from, to - from).IndexOf('\\');
        if (slash < 0)
        {
            return text.Substring(from, to - from);
        }

        var built = new StringBuilder(to - from);
        built.Append(text, from, slash);
        for (var i = from + slash; i < to; i++)
        {
            var c = text[i];
            if (c != '\\')
            {
                built.Append(c);
                continue;
            }

            if (i + 1 >= to)
            {
                diagnostics.Add(new(ExpressionProblem.InvalidLiteral, i, 1, "A '\\' at the end of a string escapes nothing."));
                return null;
            }

            var escaped = text[i + 1];
            switch (escaped)
            {
                case 'a': built.Append('\a'); i++; continue;
                case 'b': built.Append('\b'); i++; continue;
                case 't': built.Append('\t'); i++; continue;
                case 'n': built.Append('\n'); i++; continue;
                case 'v': built.Append('\v'); i++; continue;
                case 'f': built.Append('\f'); i++; continue;
                case 'r': built.Append('\r'); i++; continue;
                case 'e': built.Append('\u001b'); i++; continue;
                case '"' or '\'' or '\\': built.Append(escaped); i++; continue;
                case 'u':
                    if (i + 6 <= to && int.TryParse(text.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit))
                    {
                        built.Append((char)unit);
                        i += 5;
                        continue;
                    }

                    diagnostics.Add(new(ExpressionProblem.InvalidLiteral, i, Math.Min(6, to - i), "'\\u' takes exactly four hex digits."));
                    return null;
                case >= '0' and <= '7':
                    var code = 0;
                    var digits = 0;
                    while (digits < 3 && i + 1 + digits < to && text[i + 1 + digits] is >= '0' and <= '7')
                    {
                        code = (code * 8) + (text[i + 1 + digits] - '0');
                        digits++;
                    }

                    built.Append((char)code);
                    i += digits;
                    continue;
                default:
                    diagnostics.Add(new(ExpressionProblem.InvalidLiteral, i, 2, $"'\\{escaped}' is not an escape a string can have."));
                    return null;
            }
        }

        return built.ToString();
    }

    private bool TryRead(out Lexeme lexeme)
    {
        while (this.position < end && text[this.position] is ' ' or '\t' or '\n' or '\r')
        {
            this.position++;
        }

        var at = this.position;
        if (at >= end)
        {
            lexeme = new Lexeme(LexemeKind.End, end, 0);
            return true;
        }

        var c = text[at];
        var next = at + 1 < end ? text[at + 1] : '\0';
        if (char.IsAsciiDigit(c))
        {
            return this.TryReadNumber(out lexeme);
        }

        if (c == 'f' && next == '"')
        {
            return this.TryReadInterpolated(out lexeme);
        }

        if (char.IsAsciiLetter(c) || c == '_')
        {
            return this.TryReadName(out lexeme);
        }

        switch (c)
        {
            case '\'':
                var close = text.IndexOf('\'', at + 1, end - at - 1);
                if (close < 0)
                {
                    return this.Fail(out lexeme, ExpressionProblem.Syntax, at, end - at, "This string is not closed: it needs a ' to end it.");
                }

                this.position = close + 1;
                lexeme = new Lexeme(LexemeKind.String, at, close + 1 - at, text.Substring(at + 1, close - at - 1));
                return true;
            case '"':
                var quote = this.FindClosingQuote(at + 1);
                if (quote < 0)
                {
                    return this.Fail(out lexeme, ExpressionProblem.Syntax, at, end - at, "This string is not closed: it needs a \" to end it.");
                }

                var unescaped = Unescape(text, at + 1, quote, diagnostics);
                this.position = quote + 1;
                lexeme = new Lexeme(LexemeKind.String, at, quote + 1 - at, unescaped);
                return unescaped is not null;
        }

        (LexemeKind kind, int length) = (c, next) switch
        {
            ('(', _) => (LexemeKind.OpenParen, 1),
            (')', _) => (LexemeKind.CloseParen, 1),
            ('[', _) => (LexemeKind.OpenBracket, 1),
            (']', _) => (LexemeKind.CloseBracket, 1),
            (',', _) => (LexemeKind.Comma, 1),
            ('.', _) => (LexemeKind.Dot, 1),
            ('?', _) => (LexemeKind.Question, 1),
            (':', ':') => (LexemeKind.DoubleColon, 2),
            (':', _) => (LexemeKind.Colon, 1),
            ('+', _) => (LexemeKind.Plus, 1),
            ('-', _) => (LexemeKind.Minus, 1),
            ('*', _) => (LexemeKind.Star, 1),
            ('/', _) => (LexemeKind.Slash, 1),
            ('%', _) => (LexemeKind.Percent, 1),
            ('<', '<') => (LexemeKind.ShiftLeft, 2),
            ('<', '=') => (LexemeKind.LessOrEqual, 2),
            ('<', _) => (LexemeKind.Less, 1),
            ('>', '>') => (LexemeKind.ShiftRight, 2),
            ('>', '=') => (LexemeKind.GreaterOrEqual, 2),
            ('>', _) => (LexemeKind.Greater, 1),
            ('=', '=') => (LexemeKind.EqualEqual, 2),
            ('!', '=') => (LexemeKind.NotEqual, 2),
            ('&', not '&') => (LexemeKind.Ampersand, 1),
            ('|', not '|') => (LexemeKind.Pipe, 1),
            ('^', _) => (LexemeKind.Caret, 1),
            ('~', _) => (LexemeKind.Tilde, 1),
            _ => (LexemeKind.End, 0),
        };

        if (length == 0)
        {
            var message = (c, next) switch
            {
                ('&', '&') => "'&&' is not an operator here: did you mean 'and'?",
                ('|', '|') => "'||' is not an operator here: did you mean 'or'?",
                ('!', _) => "'!' is not an operator here: did you mean 'not'?",
                ('=', _) => "'=' is not an operator here: did you mean '=='?",
                _ => $"'{c}' cannot start anything in an expression.",
            };
            return this.Fail(out lexeme, ExpressionProblem.Syntax, at, c is '&' or '|' && next == c ? 2 : 1, message);
        }

        this.position = at + length;
        lexeme = new Lexeme(kind, at, length);
        return true;
    }

    private bool TryReadNumber(out Lexeme lexeme)
    {
        var at = this.position;
        var i = at;
        var prefixed = text[at] == '0' && at + 1 < end && text[at + 1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B';
        if (prefixed)
        {
            i += 2;
            while (i < end && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }

            return this.Integer(out lexeme, at, i);
        }

        while (i < end && (char.IsAsciiDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        var isFloat = false;
        if (i + 1 < end && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
        {
            isFloat = true;
            i++;
            while (i < end && char.IsAsciiDigit(text[i]))
            {
                i++;
            }
        }

        if (i < end && text[i] is 'e' or 'E')
        {
            var exponent = i + 1;
            if (exponent < end && text[exponent] is '+' or '-')
            {
                exponent++;
            }

            if (exponent < end && char.IsAsciiDigit(text[exponent]))
            {
                isFloat = true;
                i = exponent;
                while (i < end && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }
            }
        }

        if (i < end && (char.IsAsciiLetter(text[i]) || text[i] == '_'))
        {
            while (i < end && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }

            return this.Fail(out lexeme, ExpressionProblem.InvalidLiteral, at, i - at, $"'{text[at..i]}' is not a number.");
        }

        if (!isFloat)
        {
            return this.Integer(out lexeme, at, i);
        }

        var digits = text.AsSpan(at, i - at);
        if (digits.Contains('_') || !double.TryParse(digits, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number))
        {
            return this.Fail(out lexeme, ExpressionProblem.InvalidLiteral, at, i - at, $"'{digits}' is not a float.");
        }

        this.position = i;
        lexeme = new Lexeme(LexemeKind.Float, at, i - at, Float: number);
        return true;
    }

    private bool Integer(out Lexeme lexeme, int at, int to)
    {
        var digits = text.AsSpan(at, to - at);
        if (!SpecScalar.TryParseInteger(digits, out var number) || digits[^1] == '_')
        {
            return this.Fail(out lexeme, ExpressionProblem.InvalidLiteral, at, to - at, $"'{digits}' is not an integer.");
        }

        if (number > ulong.MaxValue)
        {
            return this.Fail(out lexeme, ExpressionProblem.InvalidLiteral, at, to - at, $"{digits} is larger than any integer type holds (2^64-1).");
        }

        this.position = to;
        lexeme = new Lexeme(LexemeKind.Integer, at, to - at, Integer: number);
        return true;
    }

    private bool TryReadName(out Lexeme lexeme)
    {
        var at = this.position;
        var i = at;
        while (i < end && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        var name = text.Substring(at, i - at);
        this.position = i;
        var kind = name switch
        {
            "and" => LexemeKind.And,
            "or" => LexemeKind.Or,
            "not" => LexemeKind.Not,
            "true" => LexemeKind.True,
            "false" => LexemeKind.False,
            _ => LexemeKind.Name,
        };

        if (kind == LexemeKind.Name && name.AsSpan().ContainsAnyInRange('A', 'Z'))
        {
            return this.Fail(out lexeme, ExpressionProblem.InvalidName, at, i - at, $"'{name}' is not a name: names are lower-case letters, digits and '_'.");
        }

        lexeme = new Lexeme(kind, at, i - at, name);
        return true;
    }

    private bool TryReadInterpolated(out Lexeme lexeme)
    {
        var at = this.position;
        var i = at + 2;
        while (i < end)
        {
            var c = text[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '"')
            {
                this.position = i + 1;
                lexeme = new Lexeme(LexemeKind.InterpolatedString, at, i + 1 - at);
                return true;
            }

            if (c == '{')
            {
                var closing = this.FindClosingBrace(i + 1);
                if (closing < 0)
                {
                    return this.Fail(out lexeme, ExpressionProblem.Syntax, i, end - i, "This '{' in an f-string is not closed.");
                }

                i = closing + 1;
                continue;
            }

            i++;
        }

        return this.Fail(out lexeme, ExpressionProblem.Syntax, at, end - at, "This f-string is not closed: it needs a \" to end it.");
    }

    /// <summary>The <c>}</c> ending an f-string's <c>{</c> whose content starts at <paramref name="from"/>, skipping strings inside; -1 if none.</summary>
    internal int FindClosingBrace(int from)
    {
        var depth = 0;
        for (var i = from; i < end; i++)
        {
            switch (text[i])
            {
                case '{':
                    depth++;
                    break;
                case '}' when depth == 0:
                    return i;
                case '}':
                    depth--;
                    break;
                case '\'':
                    var close = text.IndexOf('\'', i + 1, end - i - 1);
                    if (close < 0)
                    {
                        return -1;
                    }

                    i = close;
                    break;
                case '"':
                    var quote = this.FindClosingQuote(i + 1);
                    if (quote < 0)
                    {
                        return -1;
                    }

                    i = quote;
                    break;
            }
        }

        return -1;
    }

    private int FindClosingQuote(int from)
    {
        for (var i = from; i < end; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '"')
            {
                return i;
            }
        }

        return -1;
    }

    private bool Fail(out Lexeme lexeme, ExpressionProblem problem, int offset, int length, string message)
    {
        diagnostics.Add(new ExpressionDiagnostic(problem, offset, length, message));
        lexeme = default;
        return false;
    }
}
