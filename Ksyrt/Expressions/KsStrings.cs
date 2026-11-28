using System;
using System.Text;

namespace Ksyrt.Expressions;

/// <summary>
/// String operations with Kaitai's semantics: lengths, indices and reversal count Unicode code
/// points (as Python, the reference most targets match, does), so a character outside the BMP is
/// one character, not a surrogate pair; ordering is by code point, which is the order of the
/// strings' UTF-8 bytes.
/// </summary>
internal static class KsStrings
{
    /// <summary>Orders two strings by code point.</summary>
    public static int Compare(string left, string right)
    {
        var common = Math.Min(left.Length, right.Length);
        for (var i = 0; i < common; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a != b)
            {
                return OrderOf(a) - OrderOf(b);
            }
        }

        return left.Length - right.Length;
    }

    /// <summary>
    /// A UTF-16 unit's place in code-point order: surrogates (which only ever start a code point
    /// above U+FFFF) move above U+E000..U+FFFF, and those move down to fill the gap.
    /// </summary>
    private static int OrderOf(char unit) => unit < 0xD800 ? unit : unit >= 0xE000 ? unit - 0x800 : unit + 0x2000;

    private static bool HasSurrogates(string text) => text.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') >= 0;

    public static int CodePointCount(string text)
    {
        if (!HasSurrogates(text))
        {
            return text.Length;
        }

        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }

            count++;
        }

        return count;
    }

    public static string Reverse(string text)
    {
        if (text.Length < 2)
        {
            return text;
        }

        return string.Create(text.Length, text, static (reversed, source) =>
        {
            var end = reversed.Length;
            for (var i = 0; i < source.Length; i++)
            {
                if (char.IsHighSurrogate(source[i]) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
                {
                    reversed[end - 2] = source[i];
                    reversed[end - 1] = source[i + 1];
                    end -= 2;
                    i++;
                }
                else
                {
                    reversed[--end] = source[i];
                }
            }
        });
    }

    /// <summary>The code points from <paramref name="from"/> up to, not including, <paramref name="to"/>; false when they are not <c>0 &lt;= from &lt;= to &lt;= length</c>.</summary>
    public static bool TrySubstring(string text, long from, long to, out string part)
    {
        part = string.Empty;
        var length = CodePointCount(text);
        if (from < 0 || from > to || to > length)
        {
            return false;
        }

        if (length == text.Length)
        {
            part = text.Substring((int)from, (int)(to - from));
            return true;
        }

        var start = UnitIndexOf(text, (int)from);
        part = text[start..UnitIndexOf(text, (int)to)];
        return true;
    }

    private static int UnitIndexOf(string text, int codePoint)
    {
        var i = 0;
        for (var seen = 0; seen < codePoint && i < text.Length; seen++)
        {
            i += char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
        }

        return i;
    }

    /// <summary>
    /// Reads the whole of <paramref name="text"/> as an integer in <paramref name="radix"/> (2 to 36):
    /// an optional sign, then digits, nothing else - so <c>"9173abc".to_i</c> fails, as
    /// <c>expr_to_i_trailing.kst</c> expects. False when it is not one, or is outside -2^63..2^64-1.
    /// </summary>
    public static bool TryParseInteger(string text, int radix, out KsValue number)
    {
        number = default;
        var i = 0;
        var negative = false;
        if (text.Length > 0 && text[0] is '-' or '+')
        {
            negative = text[0] == '-';
            i = 1;
        }

        if (i == text.Length)
        {
            return false;
        }

        UInt128 magnitude = 0;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            var digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'z' => c - 'a' + 10,
                >= 'A' and <= 'Z' => c - 'A' + 10,
                _ => 99,
            };

            if (digit >= radix)
            {
                return false;
            }

            magnitude = (magnitude * (uint)radix) + (uint)digit;
            if (magnitude > ulong.MaxValue)
            {
                return false;
            }
        }

        if (negative)
        {
            if (magnitude > (UInt128)long.MaxValue + 1)
            {
                return false;
            }

            number = KsValue.FromInt64(unchecked((long)(0UL - (ulong)magnitude)));
            return true;
        }

        number = KsValue.FromUInt64((ulong)magnitude);
        return true;
    }

    /// <summary>A string's text escaped for a message.</summary>
    public static string Quote(string text)
    {
        var quoted = new StringBuilder(text.Length + 2).Append('"');
        foreach (var c in text.Length > 40 ? text.AsSpan(0, 40) : text.AsSpan())
        {
            quoted.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                _ => c.ToString(),
            });
        }

        return quoted.Append(text.Length > 40 ? "...\"" : "\"").ToString();
    }
}
