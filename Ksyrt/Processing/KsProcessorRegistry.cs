using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Ksyrt.Expressions;

namespace Ksyrt.Processing;

/// <summary>
/// A custom processor that changes each byte on its own: byte <i>i</i> of the output depends on
/// byte <i>i</i> of the input and on <i>i</i> alone. What that buys a host is a simpler interface than
/// <see cref="IKsDecoder"/>: it is handed spans, not streams, and writes no sink. Ksyrt decodes it into a
/// buffer, start to end, like a decoder - in <see cref="Tree.KsTree.Settle"/> or on an unbudgeted query,
/// pending under a host's budget, under the memory cap and the size ratio - so an exception it throws
/// fails the node and nothing else. (Ksyrt's own xor, rol and ror are the ones decoded lazily, a block at a time.)
/// </summary>
public interface IKsByteTransform
{
    /// <summary>Decodes <paramref name="encoded"/> into <paramref name="decoded"/>, which is as long.</summary>
    /// <param name="encoded">The raw bytes of one block.</param>
    /// <param name="index">Where <c>encoded[0]</c> is in the attribute's raw bytes.</param>
    /// <param name="decoded">Where the decoded bytes go.</param>
    void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded);
}

/// <summary>
/// A custom processor that needs the whole of its input - it changes the length, or its output
/// depends on what came before. It runs once per attribute, in <see cref="Tree.KsTree.Settle"/>
/// (or inline under no budget), into a buffer kept with the attribute.
/// </summary>
public interface IKsDecoder
{
    /// <summary>Reads <paramref name="encoded"/> to its end and writes what it decodes to <paramref name="decoded"/>.</summary>
    /// <param name="encoded">The raw bytes; read-only, forward-only.</param>
    /// <param name="decoded">Where the decoded bytes go; stop when a write answers false.</param>
    /// <param name="stopping">Fires when the host wants the work to end; check it between writes.</param>
    void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping);
}

/// <summary>Where a <see cref="IKsDecoder"/> writes what it decodes.</summary>
public interface IKsDecodedSink
{
    /// <summary>Appends <paramref name="bytes"/> to the decoded stream; false means stop - the memory cap, the size ratio or the host's stop - and later writes are ignored.</summary>
    /// <param name="bytes">The next decoded bytes.</param>
    bool Write(ReadOnlySpan<byte> bytes);
}

/// <summary>
/// The custom processors a host supplies, by the dotted name a spec writes after <c>process:</c>
/// (<c>my_cipher</c>, <c>nested.deeply.custom_fx</c>). Built once by the host and then only read,
/// so one registry may be shared by any number of trees.
/// </summary>
public sealed class KsProcessorRegistry
{
    private readonly Dictionary<string, Func<IReadOnlyList<KsValue>, IKsByteTransform>> transforms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<IReadOnlyList<KsValue>, IKsDecoder>> decoders = new(StringComparer.Ordinal);

    /// <summary>
    /// Registers a processor that changes one byte at a time, decoded into a buffer like a decoder (see <see cref="IKsByteTransform"/>). <paramref name="make"/> is called each
    /// time an attribute using it is read, with the arguments the spec gives (evaluated for that attribute
    /// or element). Registering a name twice replaces the earlier one.
    /// </summary>
    /// <param name="name">The name as written in the spec.</param>
    /// <param name="make">Makes the transform for one attribute from its arguments.</param>
    public KsProcessorRegistry AddTransform(string name, Func<IReadOnlyList<KsValue>, IKsByteTransform> make)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(make);
        this.decoders.Remove(name);
        this.transforms[name] = make;
        return this;
    }

    /// <summary>
    /// Registers a processor that needs a buffer: it changes the length, or reads the whole before
    /// it can write. <paramref name="make"/> is called as <see cref="AddTransform"/>'s is.
    /// </summary>
    /// <param name="name">The name as written in the spec.</param>
    /// <param name="make">Makes the decoder for one attribute from its arguments.</param>
    public KsProcessorRegistry AddDecoder(string name, Func<IReadOnlyList<KsValue>, IKsDecoder> make)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(make);
        this.transforms.Remove(name);
        this.decoders[name] = make;
        return this;
    }

    internal bool TryGetTransform(string name, out Func<IReadOnlyList<KsValue>, IKsByteTransform> make) => this.transforms.TryGetValue(name, out make!);

    internal bool TryGetDecoder(string name, out Func<IReadOnlyList<KsValue>, IKsDecoder> make) => this.decoders.TryGetValue(name, out make!);
}
