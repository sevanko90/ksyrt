using System.Text;
using Ksyrt.Input;

namespace Ksyrt.Mcp.Listing;

/// <summary>Bytes as text: hexadecimal pairs, and rows of them labelled with their offset.</summary>
internal static class HexRows
{
    private const string Digits = "0123456789ABCDEF";

    /// <summary>Appends <paramref name="bytes"/> as upper-case hexadecimal pairs separated by spaces.</summary>
    /// <param name="to">Where to append.</param>
    /// <param name="bytes">The bytes.</param>
    public static void AppendPairs(StringBuilder to, ReadOnlySpan<byte> bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i > 0)
            {
                to.Append(' ');
            }

            to.Append(Digits[bytes[i] >> 4]).Append(Digits[bytes[i] & 15]);
        }
    }

    /// <summary>
    /// Appends <paramref name="length"/> bytes of <paramref name="input"/> from <paramref name="start"/> as lines
    /// of <paramref name="perRow"/>: the offset in hexadecimal, two spaces, the pairs. Stops early where the input does.
    /// </summary>
    /// <param name="to">Where to append; each row ends with a newline.</param>
    /// <param name="input">Where to read from.</param>
    /// <param name="start">The first byte.</param>
    /// <param name="length">How many bytes to show.</param>
    /// <param name="perRow">Bytes in a row, at most 32.</param>
    public static void AppendRows(StringBuilder to, IBinaryInput input, long start, long length, int perRow)
    {
        Span<byte> row = stackalloc byte[32];
        for (long done = 0; done < length; done += perRow)
        {
            var wanted = (int)Math.Min(perRow, length - done);
            var filled = 0;
            while (filled < wanted)
            {
                var copied = input.CopyTo(start + done + filled, row[filled..wanted]);
                if (copied <= 0)
                {
                    break;
                }

                filled += copied;
            }

            if (filled == 0)
            {
                return;
            }

            to.Append((start + done).ToString("X8", System.Globalization.CultureInfo.InvariantCulture)).Append("  ");
            AppendPairs(to, row[..filled]);
            to.Append('\n');
        }
    }
}
