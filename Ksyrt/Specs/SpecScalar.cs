using System;
using System.Globalization;

namespace Ksyrt.Specs;

/// <summary>
/// A YAML scalar: its text as written (after YAML's own quoting and escapes are undone) and the
/// style it was written in. Nothing is converted up front: Kaitai reads the same text as an
/// integer in one place, an expression in another and a string in a third, and it distinguishes
/// <c>0x10</c> (plain, an integer) from <c>"0x10"</c> (quoted, a string). So the text is kept
/// verbatim, <see cref="Resolution"/> says what YAML would make of it, and a feature asks for the
/// reading it needs (<see cref="TryGetInteger"/>, <see cref="TryGetBoolean"/>).
/// </summary>
public sealed class SpecScalar : SpecNode
{
    /// <summary>Makes a scalar of <paramref name="text"/> written in <paramref name="style"/>.</summary>
    /// <param name="text">The scalar's text, without quotes or escapes.</param>
    /// <param name="style">How it is written; plain text is what YAML resolves to a number,
    /// a boolean or null.</param>
    /// <param name="position">Where it starts; leave it out for a scalar built in code.</param>
    public SpecScalar(string text, SpecScalarStyle style = SpecScalarStyle.Plain, SpecPosition position = default)
        : base(position)
    {
        ArgumentNullException.ThrowIfNull(text);
        this.Text = text;
        this.Style = style;
        this.Resolution = style == SpecScalarStyle.Plain ? Resolve(text) : SpecScalarResolution.String;
    }

    /// <inheritdoc/>
    public override SpecNodeKind Kind => SpecNodeKind.Scalar;

    /// <summary>
    /// The text, exactly as YAML reads it: a plain scalar's characters, a quoted one's without its
    /// quotes and with its escapes undone, a block's lines joined. An empty plain scalar (a key with
    /// nothing after it) has empty text.
    /// </summary>
    public string Text { get; }

    /// <summary>How the scalar was written.</summary>
    public SpecScalarStyle Style { get; }

    /// <summary>
    /// What YAML's core schema makes of the scalar: only a plain one can be anything but a string.
    /// Integers also take Kaitai's forms - <c>0x</c>, <c>0o</c> and <c>0b</c> prefixes, and
    /// <c>_</c> between digits.
    /// </summary>
    public SpecScalarResolution Resolution { get; }

    /// <summary>Whether this is a plain null: written as nothing, <c>~</c> or <c>null</c>.</summary>
    public bool IsNull => this.Resolution == SpecScalarResolution.Null;

    /// <summary>A plain scalar of <paramref name="text"/>, for a spec built in code.</summary>
    /// <param name="text">The text, which YAML resolves as it would in a file.</param>
    public static SpecScalar Plain(string text) => new(text);

    /// <summary>A double-quoted scalar of <paramref name="text"/>: always a string.</summary>
    /// <param name="text">The text, unescaped.</param>
    public static SpecScalar Quoted(string text) => new(text, SpecScalarStyle.DoubleQuoted);

    /// <summary>
    /// A scalar that reads back as the string <paramref name="text"/>, for prose such as a
    /// <c>doc</c>: a literal block when it has several lines, plain when YAML would read it plain
    /// as a string, and double-quoted when plain would make it something else (<c>"123"</c>,
    /// <c>"true"</c>, <c>""</c>).
    /// </summary>
    /// <param name="text">The text.</param>
    public static SpecScalar ForText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains('\n', StringComparison.Ordinal))
        {
            return new SpecScalar(text, SpecScalarStyle.Literal);
        }

        return Resolve(text) == SpecScalarResolution.String ? new SpecScalar(text) : Quoted(text);
    }

    /// <summary>A plain scalar of <paramref name="number"/> in decimal.</summary>
    /// <param name="number">The integer to write.</param>
    public static SpecScalar Integer(Int128 number) => new(number.ToString(CultureInfo.InvariantCulture));

    /// <summary>A plain <c>true</c> or <c>false</c>.</summary>
    /// <param name="flag">The boolean to write.</param>
    public static SpecScalar Boolean(bool flag) => new(flag ? "true" : "false");

    /// <summary>
    /// Reads the scalar as an integer, when it is a plain one: decimal with an optional sign, or
    /// <c>0x</c> hexadecimal, <c>0o</c> octal or <c>0b</c> binary, with <c>_</c> allowed between
    /// digits. Anything from -2^127 to 2^127-1 fits, which covers every value of every Kaitai
    /// integer type. A quoted <c>"16"</c> is a string and is not read.
    /// </summary>
    /// <param name="number">The integer, when the scalar is one.</param>
    public bool TryGetInteger(out Int128 number)
    {
        number = default;
        return this.Resolution == SpecScalarResolution.Integer && TryParseInteger(this.Text, out number);
    }

    /// <summary>
    /// Reads the scalar as a boolean, when it is a plain <c>true</c> or <c>false</c> (in YAML's
    /// three spellings: lower case, capitalised, upper case).
    /// </summary>
    /// <param name="flag">The boolean, when the scalar is one.</param>
    public bool TryGetBoolean(out bool flag)
    {
        flag = this.Resolution == SpecScalarResolution.Boolean && this.Text[0] is 't' or 'T';
        return this.Resolution == SpecScalarResolution.Boolean;
    }

    /// <inheritdoc/>
    public override bool SameContent(SpecNode? other)
        => other is SpecScalar scalar
           && scalar.Resolution == this.Resolution
           && (this.Resolution == SpecScalarResolution.Null || string.Equals(scalar.Text, this.Text, StringComparison.Ordinal));

    /// <summary>The scalar's text and position, for messages and debugging.</summary>
    public override string ToString() => $"{this.Text} ({this.Position})";

    /// <summary>
    /// Parses Kaitai's integer forms (see <see cref="TryGetInteger"/>) from any text, whatever its
    /// style - for callers that have already decided the text is a number.
    /// </summary>
    internal static bool TryParseInteger(ReadOnlySpan<char> text, out Int128 number)
    {
        number = default;
        var negative = false;
        if (text.Length > 0 && (text[0] == '-' || text[0] == '+'))
        {
            negative = text[0] == '-';
            text = text[1..];
        }

        var radix = 10;
        if (text.Length > 2 && text[0] == '0')
        {
            radix = text[1] switch
            {
                'x' or 'X' => 16,
                'o' or 'O' => 8,
                'b' or 'B' => 2,
                _ => 10,
            };

            if (radix != 10)
            {
                text = text[2..];
            }
        }

        // Accumulated as a negative number, so the most negative value (-2^127) fits.
        Int128 accumulated = 0;
        var digits = 0;
        foreach (var character in text)
        {
            if (character == '_')
            {
                if (digits == 0)
                {
                    return false;
                }

                continue;
            }

            var digit = DigitOf(character);
            if (digit < 0 || digit >= radix)
            {
                return false;
            }

            if (accumulated < (Int128.MinValue + digit) / radix)
            {
                return false;
            }

            accumulated = (accumulated * radix) - digit;
            digits++;
        }

        if (digits == 0)
        {
            return false;
        }

        if (!negative)
        {
            if (accumulated == Int128.MinValue)
            {
                return false;
            }

            accumulated = -accumulated;
        }

        number = accumulated;
        return true;
    }

    private static int DigitOf(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        >= 'A' and <= 'F' => character - 'A' + 10,
        _ => -1,
    };

    private static SpecScalarResolution Resolve(string text)
    {
        switch (text)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return SpecScalarResolution.Null;
            case "true" or "True" or "TRUE" or "false" or "False" or "FALSE":
                return SpecScalarResolution.Boolean;
            case ".inf" or ".Inf" or ".INF" or "+.inf" or "+.Inf" or "+.INF"
                or "-.inf" or "-.Inf" or "-.INF" or ".nan" or ".NaN" or ".NAN":
                return SpecScalarResolution.Float;
        }

        var first = text[0];
        if (!char.IsAsciiDigit(first) && first is not ('-' or '+' or '.'))
        {
            return SpecScalarResolution.String;
        }

        if (TryParseInteger(text, out _))
        {
            return SpecScalarResolution.Integer;
        }

        return IsFloat(text) ? SpecScalarResolution.Float : SpecScalarResolution.String;
    }

    /// <summary>YAML 1.2 core schema floats: <c>[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?</c>.</summary>
    private static bool IsFloat(ReadOnlySpan<char> text)
    {
        var i = 0;
        if (i < text.Length && text[i] is '-' or '+')
        {
            i++;
        }

        var whole = CountDigits(text, ref i);
        var fraction = 0;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            fraction = CountDigits(text, ref i);
            if (whole == 0 && fraction == 0)
            {
                return false;
            }
        }
        else if (whole == 0)
        {
            return false;
        }

        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i < text.Length && text[i] is '-' or '+')
            {
                i++;
            }

            if (CountDigits(text, ref i) == 0)
            {
                return false;
            }
        }

        return i == text.Length;
    }

    private static int CountDigits(ReadOnlySpan<char> text, ref int i)
    {
        var start = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        return i - start;
    }
}

/// <summary>How a scalar was written in the file.</summary>
public enum SpecScalarStyle
{
    /// <summary>Unquoted: the only style YAML resolves to numbers, booleans and null.</summary>
    Plain,

    /// <summary>In single quotes: <c>'text'</c>.</summary>
    SingleQuoted,

    /// <summary>In double quotes, with escapes: <c>"text"</c>.</summary>
    DoubleQuoted,

    /// <summary>A literal block (<c>|</c>), its line breaks kept.</summary>
    Literal,

    /// <summary>A folded block (<c>&gt;</c>), its line breaks folded to spaces.</summary>
    Folded,
}

/// <summary>What YAML's core schema resolves a scalar to.</summary>
public enum SpecScalarResolution
{
    /// <summary>Text: any quoted or block scalar, and a plain one that is nothing else.</summary>
    String,

    /// <summary>A plain empty scalar, <c>~</c> or <c>null</c>.</summary>
    Null,

    /// <summary>A plain <c>true</c> or <c>false</c>.</summary>
    Boolean,

    /// <summary>A plain integer, in any of Kaitai's forms.</summary>
    Integer,

    /// <summary>A plain floating-point number, including <c>.inf</c> and <c>.nan</c>.</summary>
    Float,
}
