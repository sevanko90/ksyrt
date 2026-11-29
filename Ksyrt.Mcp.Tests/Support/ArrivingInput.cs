using Ksyrt.Input;

namespace Ksyrt.Mcp.Tests.Support;

/// <summary>An input still arriving: it holds what has come, and says its length is not settled.</summary>
internal sealed class ArrivingInput(byte[] arrived) : IBinaryInput
{
    /// <inheritdoc/>
    public long AvailableLength => arrived.Length;

    /// <inheritdoc/>
    public bool LengthSettled => false;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
        => offset >= arrived.Length ? default : arrived.AsSpan((int)offset, (int)Math.Min(maxLength, arrived.Length - offset));

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination)
    {
        var span = this.GetContiguousSpan(offset, destination.Length);
        span.CopyTo(destination);
        return span.Length;
    }
}
