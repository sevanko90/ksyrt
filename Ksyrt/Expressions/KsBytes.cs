using System;
using System.Text;
using Ksyrt.Input;

namespace Ksyrt.Expressions;

/// <summary>
/// Byte-array operations over a <see cref="KsValue"/>'s bytes wherever they are - an array, or a
/// range of an input read in place, a contiguous run at a time - so nothing is copied to compare,
/// index or scan them.
/// </summary>
internal static class KsBytes
{
    private const int Chunk = 1 << 16;

    /// <summary>Up to <paramref name="maxLength"/> bytes from <paramref name="offset"/> of the value: short at an input's internal boundary, never empty before the end.</summary>
    public static ReadOnlySpan<byte> Run(KsValue bytes, long offset, int maxLength)
    {
        var remaining = bytes.ByteCount - offset;
        var wanted = (int)Math.Min(remaining, maxLength);
        if (wanted <= 0)
        {
            return default;
        }

        if (bytes.Reference is byte[] array)
        {
            return array.AsSpan((int)(bytes.ByteStart + offset), wanted);
        }

        var run = ((IBinaryInput)bytes.Reference!).GetContiguousSpan(bytes.ByteStart + offset, wanted);
        if (run.IsEmpty)
        {
            throw new InvalidOperationException("The input no longer serves a byte range a read returned.");
        }

        return run;
    }

    public static byte ByteAt(KsValue bytes, long index) => Run(bytes, index, 1)[0];

    /// <summary>
    /// Compares two byte arrays as the C# runtime's <c>KaitaiStream.ByteArrayCompare</c> does
    /// (ported; see THIRD-PARTY-NOTICES.txt): byte by byte as unsigned, and when one is a prefix of
    /// the other the shorter is less. The sign of the result is what matters.
    /// </summary>
    public static int Compare(KsValue left, KsValue right)
    {
        if (ReferenceEquals(left.Reference, right.Reference) && left.ByteStart == right.ByteStart && left.ByteCount == right.ByteCount)
        {
            return 0;
        }

        var common = Math.Min(left.ByteCount, right.ByteCount);
        long done = 0;
        while (done < common)
        {
            var wanted = (int)Math.Min(common - done, Chunk);
            var a = Run(left, done, wanted);
            var b = Run(right, done, wanted);
            var both = Math.Min(a.Length, b.Length);
            var compared = a[..both].SequenceCompareTo(b[..both]);
            if (compared != 0)
            {
                return compared;
            }

            done += both;
        }

        return left.ByteCount.CompareTo(right.ByteCount);
    }

    /// <summary>Copies the bytes from <paramref name="from"/> into <paramref name="destination"/>, as many as fit.</summary>
    public static void CopyTo(KsValue bytes, long from, Span<byte> destination)
    {
        var done = 0;
        while (done < destination.Length && from + done < bytes.ByteCount)
        {
            var run = Run(bytes, from + done, Math.Min(destination.Length - done, Chunk));
            run.CopyTo(destination[done..]);
            done += run.Length;
        }
    }

    /// <summary>The smallest (or with <paramref name="largest"/>, the largest) byte; the array must not be empty.</summary>
    public static byte Extreme(KsValue bytes, bool largest)
    {
        var best = largest ? (byte)0 : byte.MaxValue;
        long done = 0;
        while (done < bytes.ByteCount)
        {
            var run = Run(bytes, done, Chunk);
            foreach (var b in run)
            {
                if (largest ? b > best : b < best)
                {
                    best = b;
                }
            }

            done += run.Length;
        }

        return best;
    }

    public static string Describe(KsValue bytes)
    {
        var shown = new StringBuilder("[");
        var count = Math.Min(bytes.ByteCount, 32);
        for (long i = 0; i < count; i++)
        {
            shown.Append(i == 0 ? "0x" : ", 0x").Append(ByteAt(bytes, i).ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return shown.Append(bytes.ByteCount > count ? ", ...]" : "]").ToString();
    }
}
