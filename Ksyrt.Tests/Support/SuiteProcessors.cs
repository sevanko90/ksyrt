using Ksyrt.Expressions;
using Ksyrt.Processing;

namespace Ksyrt.Tests.Support;

/// <summary>
/// The two custom processors Kaitai's test suite uses, written from what the suite's expected values
/// show (the suite's own runtimes implement them in each language's test code):
/// <c>my_custom_fx(key, flag, bytes)</c> adds <c>flag ? key : -key</c> to every byte, and
/// <c>nested.deeply.custom_fx</c> (and <c>custom_fx_no_args</c>) wraps the bytes in an underscore on each side.
/// </summary>
public static class SuiteProcessors
{
    /// <summary>A registry holding both.</summary>
    public static KsProcessorRegistry Registry { get; } = new KsProcessorRegistry()
        .AddTransform("my_custom_fx", arguments => new AddToEachByte(
            (byte)(arguments[1].AsBoolean() ? arguments[0].AsInt128() : -arguments[0].AsInt128())))
        .AddDecoder("nested.deeply.custom_fx", _ => new WrapInUnderscores())
        .AddDecoder("custom_fx_no_args", _ => new WrapInUnderscores());

    private sealed class AddToEachByte(byte amount) : IKsByteTransform
    {
        public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded)
        {
            for (var i = 0; i < encoded.Length; i++)
            {
                decoded[i] = unchecked((byte)(encoded[i] + amount));
            }
        }
    }

    private sealed class WrapInUnderscores : IKsDecoder
    {
        public void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping)
        {
            using var all = new MemoryStream();
            encoded.CopyTo(all);
            decoded.Write("_"u8);
            decoded.Write(all.ToArray());
            decoded.Write("_"u8);
        }
    }
}
