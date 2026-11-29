using System;
using Ksyrt.Input;

namespace Ksyrt.Processing;

/// <summary>
/// Where decoded bytes go once they outgrow memory. Supplied by the host in
/// <see cref="Tree.ReadOptions.SpillStore"/> and borrowed by Ksyrt, never closed by it: the host
/// owns the store's lifetime and disposes it after the trees that used it. Each buffer
/// <see cref="Open"/> makes is Ksyrt's, disposed when the tree is, or when decoding into it fails or is stopped.
/// </summary>
public interface ISpillStore
{
    /// <summary>
    /// A new buffer for one decoded attribute, or null to decline: the attribute then fails with a
    /// message saying the decoded size is over the memory cap, and everything else stays readable.
    /// The caller owns what this returns.
    /// </summary>
    /// <param name="sizeHint">About how many bytes will be written; a hint, never a promise.</param>
    ISpillBuffer? Open(long sizeHint);
}

/// <summary>
/// Written once, in order, by the decoder; read afterwards like any input. Before
/// <see cref="Seal"/> it is an input still arriving - <see cref="IBinaryInput.LengthSettled"/> is
/// false - so Ksyrt's growth rules apply to it unchanged. Disposing it releases whatever holds the bytes.
/// </summary>
public interface ISpillBuffer : IBinaryInput, IDisposable
{
    /// <summary>Adds <paramref name="bytes"/> to the end. Called by the decoding thread only, and never after <see cref="Seal"/>.</summary>
    /// <param name="bytes">The next decoded bytes.</param>
    void Append(ReadOnlySpan<byte> bytes);

    /// <summary>Ends the writing: <see cref="IBinaryInput.LengthSettled"/> is true from here on and nothing more is appended.</summary>
    void Seal();
}

/// <summary>
/// The store a read has unless the host passes one: it declines every buffer, so an attribute that
/// decodes past the memory cap fails with a message instead of Ksyrt choosing somewhere to write.
/// Ksyrt cannot know whether a caller may write to disk, or where, so it never does unless asked.
/// </summary>
public sealed class NoSpillStore : ISpillStore
{
    private NoSpillStore()
    {
    }

    /// <summary>The one instance.</summary>
    public static NoSpillStore Instance { get; } = new();

    /// <inheritdoc/>
    public ISpillBuffer? Open(long sizeHint) => null;
}
