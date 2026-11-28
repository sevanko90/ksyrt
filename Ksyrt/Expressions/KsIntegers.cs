using System;

namespace Ksyrt.Expressions;

/// <summary>
/// Integer arithmetic with Kaitai's semantics over <see cref="KsValue"/>'s range, -2^63..2^64-1.
///
/// <list type="bullet">
/// <item>Every result is exact when it is in that range. One outside it wraps to its low 64 bits
/// read as signed - what an <c>s8</c> overflow does in Kaitai's C#, Java and C++ targets. The
/// suite's specs never overflow, so this is the one rule chosen rather than observed.</item>
/// <item><c>/</c> rounds down (towards negative infinity): <c>-9837 / 13</c> is <c>-757</c>
/// (<c>expr_int_div.kst</c>; Kaitai issue 746).</item>
/// <item><c>%</c> is the modulo of the C# runtime's <c>KaitaiStream.Mod</c> (ported; see
/// THIRD-PARTY-NOTICES.txt): <c>r = a % b; if (r &lt; 0) r += b</c>, never negative, so
/// <c>-9837 % 13</c> is <c>4</c> (<c>expr_mod.kst</c>). Like that runtime, a divisor of zero or
/// below is a failure; the user guide leaves a negative divisor undefined.</item>
/// <item>Bitwise operators act on two's complement as if it extended forever, as Python's do: the
/// sign of the result follows from the operands' signs, and the bits from their 64-bit
/// patterns.</item>
/// <item><c>&gt;&gt;</c> is arithmetic (rounds down); <c>&lt;&lt;</c> multiplies by a power of
/// two under the wrapping rule, so a shift of 64 or more gives 0. A negative count fails.</item>
/// </list>
/// Everything works on longs first and drops to <see cref="Int128"/> only when an operand is
/// above <see cref="long.MaxValue"/> or a long result overflows.
/// </summary>
internal static class KsIntegers
{
    private static readonly Int128 Low = long.MinValue;
    private static readonly Int128 High = ulong.MaxValue;

    /// <summary>The value of <paramref name="exact"/>, wrapped to the low 64 bits read as signed when outside -2^63..2^64-1.</summary>
    public static KsValue Normalise(Int128 exact)
    {
        if (exact >= Low && exact <= long.MaxValue)
        {
            return KsValue.FromInt64((long)exact);
        }

        if (exact > 0 && exact <= High)
        {
            return KsValue.FromUInt64((ulong)exact);
        }

        return KsValue.FromInt64(unchecked((long)(ulong)(UInt128)exact));
    }

    /// <summary>The value of a magnitude and sign, wrapped as <see cref="Normalise"/> does.</summary>
    private static KsValue FromMagnitude(UInt128 magnitude, bool negative)
    {
        if (!negative)
        {
            return magnitude <= ulong.MaxValue ? KsValue.FromUInt64((ulong)magnitude) : KsValue.FromInt64(unchecked((long)(ulong)magnitude));
        }

        // Exact down to -2^63; below that, the same expression is the low 64 bits read as signed.
        return KsValue.FromInt64(unchecked((long)(0UL - (ulong)magnitude)));
    }

    private static bool IsNegative(KsValue value) => !value.IsUnsignedLarge && value.Bits < 0;

    private static UInt128 Magnitude(KsValue value)
        => value.IsUnsignedLarge ? unchecked((ulong)value.Bits) : value.Bits < 0 ? (UInt128)(0UL - unchecked((ulong)value.Bits)) : (ulong)value.Bits;

    public static KsValue Add(KsValue left, KsValue right)
    {
        if (!left.IsUnsignedLarge && !right.IsUnsignedLarge)
        {
            var a = left.Bits;
            var b = right.Bits;
            var sum = unchecked(a + b);
            if (((a ^ sum) & (b ^ sum)) >= 0)
            {
                return KsValue.FromInt64(sum);
            }
        }

        return Normalise(left.IntegerOf() + right.IntegerOf());
    }

    public static KsValue Subtract(KsValue left, KsValue right)
    {
        if (!left.IsUnsignedLarge && !right.IsUnsignedLarge)
        {
            var a = left.Bits;
            var b = right.Bits;
            var difference = unchecked(a - b);
            if (((a ^ b) & (a ^ difference)) >= 0)
            {
                return KsValue.FromInt64(difference);
            }
        }

        return Normalise(left.IntegerOf() - right.IntegerOf());
    }

    public static KsValue Multiply(KsValue left, KsValue right)
    {
        if (!left.IsUnsignedLarge && !right.IsUnsignedLarge)
        {
            var high = Math.BigMul(left.Bits, right.Bits, out var low);
            if (high == (low >> 63))
            {
                return KsValue.FromInt64(low);
            }
        }

        return FromMagnitude(Magnitude(left) * Magnitude(right), IsNegative(left) != IsNegative(right));
    }

    public static KsValue Negate(KsValue operand)
        => !operand.IsUnsignedLarge && operand.Bits != long.MinValue
            ? KsValue.FromInt64(-operand.Bits)
            : Normalise(-operand.IntegerOf());

    /// <summary><c>~a</c>, which is <c>-a - 1</c>: the bits flipped, read as signed.</summary>
    public static KsValue Complement(KsValue operand) => KsValue.FromInt64(~operand.Bits);

    /// <summary><c>a / b</c> rounded down; false for a divisor of zero.</summary>
    public static bool TryDivide(KsValue left, KsValue right, out KsValue quotient)
    {
        if (right.Bits == 0 && !right.IsUnsignedLarge)
        {
            quotient = default;
            return false;
        }

        if (!left.IsUnsignedLarge && !right.IsUnsignedLarge && !(left.Bits == long.MinValue && right.Bits == -1))
        {
            var a = left.Bits;
            var b = right.Bits;
            var q = a / b;
            if ((a % b != 0) && ((a < 0) != (b < 0)))
            {
                q--;
            }

            quotient = KsValue.FromInt64(q);
            return true;
        }

        var x = left.IntegerOf();
        var y = right.IntegerOf();
        var exact = x / y;
        if ((x % y != 0) && ((x < 0) != (y < 0)))
        {
            exact--;
        }

        quotient = Normalise(exact);
        return true;
    }

    /// <summary>
    /// <c>a % b</c> as <c>KaitaiStream.Mod</c> computes it, never negative. 0 when it worked, 1 for
    /// a divisor of zero, 2 for a negative one.
    /// </summary>
    public static int TryModulo(KsValue left, KsValue right, out KsValue remainder)
    {
        remainder = default;
        if (!right.IsUnsignedLarge && right.Bits <= 0)
        {
            return right.Bits == 0 ? 1 : 2;
        }

        if (!left.IsUnsignedLarge && !right.IsUnsignedLarge)
        {
            // Ported from KaitaiStream.Mod in the Kaitai Struct C# runtime (MIT).
            var r = left.Bits % right.Bits;
            if (r < 0)
            {
                r += right.Bits;
            }

            remainder = KsValue.FromInt64(r);
            return 0;
        }

        var exact = left.IntegerOf() % right.IntegerOf();
        if (exact < 0)
        {
            exact += right.IntegerOf();
        }

        remainder = Normalise(exact);
        return 0;
    }

    /// <summary><c>a &lt;&lt; n</c>; false for a negative count.</summary>
    public static bool TryShiftLeft(KsValue left, KsValue count, out KsValue shifted)
    {
        if (IsNegative(count))
        {
            shifted = default;
            return false;
        }

        if (count.IsUnsignedLarge || count.Bits >= 64)
        {
            shifted = KsValue.FromInt64(0);
            return true;
        }

        var n = (int)count.Bits;
        if (!left.IsUnsignedLarge)
        {
            var fast = left.Bits << n;
            if (fast >> n == left.Bits)
            {
                shifted = KsValue.FromInt64(fast);
                return true;
            }
        }

        shifted = FromMagnitude(Magnitude(left) << n, IsNegative(left));
        return true;
    }

    /// <summary><c>a &gt;&gt; n</c>, rounding down; false for a negative count.</summary>
    public static bool TryShiftRight(KsValue left, KsValue count, out KsValue shifted)
    {
        if (IsNegative(count))
        {
            shifted = default;
            return false;
        }

        var n = count.IsUnsignedLarge || count.Bits >= 64 ? 64 : (int)count.Bits;
        if (left.IsUnsignedLarge)
        {
            shifted = n >= 64 ? KsValue.FromInt64(0) : KsValue.FromUInt64(unchecked((ulong)left.Bits) >> n);
        }
        else
        {
            shifted = KsValue.FromInt64(left.Bits >> Math.Min(n, 63));
        }

        return true;
    }

    public static KsValue And(KsValue left, KsValue right)
        => Bitwise(left.Bits & right.Bits, IsNegative(left) && IsNegative(right));

    public static KsValue Or(KsValue left, KsValue right)
        => Bitwise(left.Bits | right.Bits, IsNegative(left) || IsNegative(right));

    public static KsValue Xor(KsValue left, KsValue right)
        => Bitwise(left.Bits ^ right.Bits, IsNegative(left) != IsNegative(right));

    private static KsValue Bitwise(long bits, bool negative)
        => negative ? KsValue.FromInt64(bits) : KsValue.FromUInt64(unchecked((ulong)bits));

    public static int Compare(KsValue left, KsValue right)
    {
        if (left.IsUnsignedLarge == right.IsUnsignedLarge)
        {
            return left.IsUnsignedLarge
                ? unchecked((ulong)left.Bits).CompareTo(unchecked((ulong)right.Bits))
                : left.Bits.CompareTo(right.Bits);
        }

        // Exactly one is 2^63 or above, so it is the larger.
        return left.IsUnsignedLarge ? 1 : -1;
    }

    public static double ToDouble(KsValue value) => value.IsUnsignedLarge ? unchecked((ulong)value.Bits) : value.Bits;
}
