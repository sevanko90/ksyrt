using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using Ksyrt.Budgets;

namespace Ksyrt.Processing;

/// <summary>
/// <c>process: xor(key)</c>: each byte exclusive-or'd with the key, a one-byte key or a byte array
/// cycled from the start of the attribute. Ported from the C# runtime's <c>ProcessXor</c>
/// (see THIRD-PARTY-NOTICES.txt), rewritten over spans and indexed from the attribute's first byte.
/// </summary>
internal sealed class XorTransform(byte[] key) : IKsByteTransform
{
    /// <summary>The transform for <paramref name="key"/>; a key of no bytes is no key, and fails.</summary>
    public static XorTransform? Create(byte[] key, out KsError? failure)
    {
        failure = key.Length == 0 ? ProcessPlan.Failed("the 'xor' key is a byte array of no bytes") : null;
        return failure is null ? new XorTransform(key) : null;
    }

    /// <inheritdoc/>
    public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded)
    {
        if (key.Length == 1)
        {
            for (var i = 0; i < encoded.Length; i++)
            {
                decoded[i] = (byte)(encoded[i] ^ key[0]);
            }

            return;
        }

        var at = (int)((index % key.Length + key.Length) % key.Length);
        for (var i = 0; i < encoded.Length; i++)
        {
            decoded[i] = (byte)(encoded[i] ^ key[at]);
            at = at + 1 == key.Length ? 0 : at + 1;
        }
    }
}

/// <summary>
/// <c>process: rol(n)</c> and, with the amount turned about, <c>ror(n)</c>: each byte rotated left
/// by <c>amount</c> bits (0 to 7). Ported from the C# runtime's <c>ProcessRotateLeft</c>
/// (see THIRD-PARTY-NOTICES.txt).
/// </summary>
internal sealed class RotateLeftTransform(int amount) : IKsByteTransform
{
    private readonly int amount = amount & 7;

    /// <inheritdoc/>
    public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded)
    {
        for (var i = 0; i < encoded.Length; i++)
        {
            int bits = encoded[i];
            decoded[i] = (byte)((bits << this.amount) | (bits >> (8 - this.amount)));
        }
    }
}

/// <summary>
/// <c>process: zlib</c>: the attribute's bytes are a zlib stream (a header, deflated data and a
/// checksum), inflated by the framework. A stream that is not valid fails the node with the
/// decompressor's message. Follows the C# runtime's <c>ProcessZlib</c>, which is the same inflate.
/// </summary>
internal sealed class ZlibDecoder : IKsDecoder
{
    private const int Step = 1 << 16;

    /// <inheritdoc/>
    public void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping)
    {
        using var inflated = new ZLibStream(encoded, CompressionMode.Decompress, leaveOpen: true);
        var buffer = new byte[Step];
        int read;
        while (!stopping.IsCancellationRequested && (read = inflated.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (!decoded.Write(buffer.AsSpan(0, read)))
            {
                return;
            }
        }
    }
}

/// <summary>
/// A host's <see cref="IKsByteTransform"/> run as a buffered decoder: the raw bytes are read in blocks,
/// each decoded by the transform and written on, start to end. What the host's transform throws is
/// caught where every decode's failures are, and fails the node.
/// </summary>
internal sealed class TransformDecoder(IKsByteTransform transform) : IKsDecoder
{
    private const int Step = 1 << 16;

    /// <inheritdoc/>
    public void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping)
    {
        var raw = new byte[Step];
        var output = new byte[Step];
        long index = 0;
        int read;
        while (!stopping.IsCancellationRequested && (read = encoded.Read(raw, 0, raw.Length)) > 0)
        {
            transform.Decode(raw.AsSpan(0, read), index, output.AsSpan(0, read));
            if (!decoded.Write(output.AsSpan(0, read)))
            {
                return;
            }

            index += read;
        }
    }
}
