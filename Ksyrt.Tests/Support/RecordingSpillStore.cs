using Ksyrt.Input;
using Ksyrt.Processing;

namespace Ksyrt.Tests.Support;

/// <summary>A spill store that keeps its buffers in memory and records how each one ended, for tests of who opens and who disposes.</summary>
public sealed class RecordingSpillStore : ISpillStore
{
    private readonly List<Buffer> buffers = [];

    /// <summary>Whether the store declines every request, as <see cref="NoSpillStore"/> does.</summary>
    public bool Declines { get; init; }

    /// <summary>Every buffer opened, in order.</summary>
    public IReadOnlyList<Buffer> Buffers => this.buffers;

    /// <inheritdoc/>
    public ISpillBuffer? Open(long sizeHint)
    {
        if (this.Declines)
        {
            return null;
        }

        var buffer = new Buffer();
        this.buffers.Add(buffer);
        return buffer;
    }

    /// <summary>One buffer: in memory, sealed or not, disposed or not.</summary>
    public sealed class Buffer : ISpillBuffer
    {
        private readonly List<byte> bytes = [];

        /// <summary>Whether <see cref="Seal"/> was called.</summary>
        public bool Sealed { get; private set; }

        /// <summary>Whether it was disposed.</summary>
        public bool Disposed { get; private set; }

        /// <inheritdoc/>
        public long AvailableLength => this.Sealed ? this.bytes.Count : 0;

        /// <inheritdoc/>
        public bool LengthSettled => this.Sealed;

        /// <inheritdoc/>
        public void Append(ReadOnlySpan<byte> data)
        {
            Assert.False(this.Sealed);
            this.bytes.AddRange(data.ToArray());
        }

        /// <inheritdoc/>
        public void Seal() => this.Sealed = true;

        /// <inheritdoc/>
        public void Dispose() => this.Disposed = true;

        /// <inheritdoc/>
        public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
        {
            if (!this.Sealed || offset >= this.bytes.Count)
            {
                return default;
            }

            return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(this.bytes).Slice((int)offset, (int)Math.Min(maxLength, this.bytes.Count - offset));
        }

        /// <inheritdoc/>
        public int CopyTo(long offset, Span<byte> destination)
        {
            var run = this.GetContiguousSpan(offset, destination.Length);
            run.CopyTo(destination);
            return run.Length;
        }
    }
}
