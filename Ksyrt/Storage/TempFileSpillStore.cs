using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using Ksyrt.Input;
using Ksyrt.Processing;

namespace Ksyrt.Storage;

/// <summary>
/// An <see cref="ISpillStore"/> that spills decoded bytes to temporary files: each
/// <see cref="Open"/> creates a new file (in the temp folder unless given one), opened so it is
/// deleted when closed - at once on Windows even after a crash, and unlinked on close elsewhere. A
/// store that never receives a spill creates no file. Pass one in <see cref="Tree.ReadOptions.SpillStore"/>
/// to let decoded attributes past the memory cap go to disk; nothing in Ksyrt writes to disk otherwise.
///
/// <para>The host opened the store, so the host disposes it, after the trees that used it. Disposing it
/// disposes any buffer still open, as a safety net: a tree disposes its own.</para>
/// </summary>
public sealed class TempFileSpillStore : ISpillStore, IDisposable
{
    private readonly string folder;
    private readonly List<Buffer> open = [];
    private bool disposed;

    /// <summary>A store that spills to the system's temp folder.</summary>
    public TempFileSpillStore()
        : this(Path.GetTempPath())
    {
    }

    /// <summary>A store that spills to <paramref name="folder"/>, which must exist.</summary>
    /// <param name="folder">Where the temporary files go.</param>
    public TempFileSpillStore(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        this.folder = folder;
    }

    /// <inheritdoc/>
    public ISpillBuffer? Open(long sizeHint)
    {
        lock (this.open)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            var path = Path.Combine(this.folder, $"ksyrt-{Guid.NewGuid():N}.spill");
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 16, FileOptions.DeleteOnClose);
            var made = new Buffer(stream, this);
            this.open.Add(made);
            return made;
        }
    }

    /// <summary>Disposes every buffer still open, which deletes their files.</summary>
    public void Dispose()
    {
        Buffer[] left;
        lock (this.open)
        {
            this.disposed = true;
            left = [.. this.open];
        }

        foreach (var buffer in left)
        {
            buffer.Dispose();
        }
    }

    private void Forget(Buffer buffer)
    {
        lock (this.open)
        {
            this.open.Remove(buffer);
        }
    }

    private sealed class Buffer(FileStream stream, TempFileSpillStore owner) : ISpillBuffer
    {
        private FileStream? stream = stream;
        private MappedView? mapped;
        private long written;
        private bool sealedAlready;

        public long AvailableLength => this.sealedAlready ? this.written : 0;

        public bool LengthSettled => this.sealedAlready;

        public void Append(ReadOnlySpan<byte> bytes)
        {
            this.stream!.Write(bytes);
            this.written += bytes.Length;
        }

        public void Seal()
        {
            this.stream!.Flush();
            var file = this.written > 0
                ? MemoryMappedFile.CreateFromFile(this.stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true)
                : null;
            this.mapped = new MappedView(file, this.written);
            this.sealedAlready = true;
        }

        public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
            => this.mapped is { } view && this.sealedAlready ? view.GetContiguousSpan(offset, maxLength) : ReadOnlySpan<byte>.Empty;

        public int CopyTo(long offset, Span<byte> destination)
            => this.mapped is { } view && this.sealedAlready ? view.CopyTo(offset, destination) : 0;

        public void Dispose()
        {
            this.mapped?.Dispose();
            this.mapped = null;
            this.stream?.Dispose();
            this.stream = null;
            owner.Forget(this);
        }
    }
}
