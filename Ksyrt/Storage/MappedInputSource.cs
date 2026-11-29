using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using Ksyrt.Input;

namespace Ksyrt.Storage;

/// <summary>
/// An <see cref="IBinaryInput"/> over a file on disk, memory-mapped whole: one contiguous read-only
/// view, so every span is served whole and nothing is copied. Its length is the file's
/// (<see cref="FileInfo.Length"/>), never the view's capacity, which the operating system rounds up
/// to its page size and whose padding would read as data. Settled from birth.
///
/// <para>The caller opened it, so the caller disposes it - after every tree over it - which unmaps the
/// file. The file is opened for reading with sharing, so others may read it meanwhile; changing it
/// while it is mapped is the caller's mistake.</para>
/// </summary>
public sealed class MappedInputSource : IBinaryInput, IDisposable
{
    private readonly MappedView view;

    /// <summary>Maps the file at <paramref name="path"/>.</summary>
    /// <param name="path">The file to read.</param>
    /// <exception cref="IOException">The file cannot be opened or mapped.</exception>
    public MappedInputSource(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var length = new FileInfo(path).Length;
        MemoryMappedFile? file = null;
        if (length > 0)
        {
            file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        }

        this.view = new MappedView(file, length);
    }

    /// <inheritdoc/>
    public long AvailableLength => this.view.AvailableLength;

    /// <summary>Always true: the whole file is mapped, and its length is read once.</summary>
    public bool LengthSettled => true;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength) => this.view.GetContiguousSpan(offset, maxLength);

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination) => this.view.CopyTo(offset, destination);

    /// <summary>Unmaps the file. Dispose it after every tree that reads it.</summary>
    public void Dispose() => this.view.Dispose();
}
