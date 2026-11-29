using System.Text;

namespace Ksyrt.Mcp.Listing;

/// <summary>
/// The text of a response, line by line, capped: a line that would take it past
/// <see cref="Cap"/> characters is not written, and the response ends with <c>truncation</c>, a line saying how to ask for less.
/// </summary>
internal sealed class ListingWriter(string truncation)
{
    /// <summary>The most characters a response holds, its closing line included.</summary>
    public const int Cap = 16_000;

    private const int Reserved = 160;

    private readonly StringBuilder text = new();

    /// <summary>Whether a line was refused for want of room; nothing more is written once it is.</summary>
    public bool IsFull { get; private set; }

    /// <summary>Writes <paramref name="line"/> indented by <paramref name="indent"/> levels of two spaces, if it fits.</summary>
    /// <param name="indent">The depth of the line.</param>
    /// <param name="line">The line, without its newline.</param>
    /// <returns>False when the line did not fit: stop writing.</returns>
    public bool TryWrite(int indent, string line)
    {
        if (this.IsFull || this.text.Length + (indent * 2) + line.Length + 1 > Cap - Reserved)
        {
            this.IsFull = true;
            return false;
        }

        this.text.Append(' ', indent * 2).Append(line).Append('\n');
        return true;
    }

    /// <summary>Writes a block of whole lines - from <see cref="HexRows"/>, say - if it fits.</summary>
    /// <param name="block">Lines each ending in a newline.</param>
    /// <returns>False when the block did not fit.</returns>
    public bool TryWriteBlock(string block)
    {
        if (this.IsFull || this.text.Length + block.Length > Cap - Reserved)
        {
            this.IsFull = true;
            return false;
        }

        this.text.Append(block);
        return true;
    }

    /// <summary>The response: what was written, and if lines were left out, how to get them.</summary>
    public override string ToString()
    {
        if (!this.IsFull)
        {
            return this.text.ToString().TrimEnd('\n');
        }

        return this.text + truncation;
    }
}
