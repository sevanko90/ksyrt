using System;
using System.IO.MemoryMappedFiles;
using Ksyrt.Input;

namespace Ksyrt.Storage;

/// <summary>
/// A read-only view over the first <c>length</c> bytes of a memory-mapped file, as an input: one
/// contiguous run, so every span is served whole and nothing is copied. The length is the one the
/// caller knows - never the view's own capacity, which the operating system rounds up to a page and
/// whose padding would read as data. Settled from birth.
/// </summary>
internal sealed unsafe class MappedView : IBinaryInput, IDisposable
{
    private readonly MemoryMappedFile? file;
    private readonly MemoryMappedViewAccessor? view;
    private readonly byte* start;
    private readonly long length;

    /// <summary>Maps <paramref name="length"/> bytes of <paramref name="file"/> from its start; the view owns the mapping, not the file's stream.</summary>
    public MappedView(MemoryMappedFile? file, long length)
    {
        this.file = file;
        this.length = length;
        if (file is not null && length > 0)
        {
            this.view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            byte* pointer = null;
            this.view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            this.start = pointer + this.view.PointerOffset;
        }
    }

    /// <inheritdoc/>
    public long AvailableLength => this.length;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);
        if (offset >= this.length || this.view is null)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        return new ReadOnlySpan<byte>(this.start + offset, (int)Math.Min(maxLength, this.length - offset));
    }

    /// <inheritdoc/>
    public int CopyTo(long offset, Span<byte> destination)
    {
        var run = this.GetContiguousSpan(offset, destination.Length);
        run.CopyTo(destination);
        return run.Length;
    }

    /// <summary>Unmaps the view and closes the mapping.</summary>
    public void Dispose()
    {
        if (this.view is not null)
        {
            this.view.SafeMemoryMappedViewHandle.ReleasePointer();
            this.view.Dispose();
        }

        this.file?.Dispose();
    }
}
