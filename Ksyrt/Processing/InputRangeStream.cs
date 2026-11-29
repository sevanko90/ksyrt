using System;
using System.IO;
using Ksyrt.Input;

namespace Ksyrt.Processing;

/// <summary>
/// A read-only, forward-only <see cref="Stream"/> over a range of an input, so a decoder written
/// against streams (the framework's inflate, a host's cipher) can read the raw bytes of an
/// attribute without them being copied out first. Reads go through <see cref="IBinaryInput.CopyTo"/>.
/// </summary>
internal sealed class InputRangeStream(IBinaryInput input, long start, long length) : Stream
{
    private long position;

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <inheritdoc/>
    public override long Length => length;

    /// <inheritdoc/>
    public override long Position
    {
        get => this.position;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => this.Read(buffer.AsSpan(offset, count));

    /// <inheritdoc/>
    public override int Read(Span<byte> destination)
    {
        var wanted = (int)Math.Min(destination.Length, length - this.position);
        if (wanted <= 0)
        {
            return 0;
        }

        var copied = input.CopyTo(start + this.position, destination[..wanted]);
        this.position += copied;
        return copied;
    }

    /// <inheritdoc/>
    public override void Flush()
    {
    }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
