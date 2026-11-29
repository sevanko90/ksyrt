using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Ksyrt.Budgets;
using Ksyrt.Input;
using Ksyrt.Tree;

namespace Ksyrt.Processing;

/// <summary>
/// Runs a decoder that needs the whole of its input once, start to end, into memory up to the
/// attribute's cap and past it into the host's spill store - or fails the node when the store
/// declines, the decoded size passes the ratio guard, or the decoder fails. Nothing it makes is
/// visible until it is whole: the result is published sealed or not at all.
/// </summary>
internal static class BufferedDecoding
{
    private const long RatioFloor = 1 << 20;

    /// <summary>
    /// Decodes the raw range <paramref name="rawStart"/>, <paramref name="rawLength"/> of
    /// <paramref name="raw"/>. Null when <paramref name="stopping"/> fired first: everything made is
    /// released and nothing is kept, so asking again starts over. Otherwise the decoded input, or the failure.
    /// Never throws: what the decoder or the store throws is the failure.
    /// </summary>
    public static ProcessedStream? Decode(IKsDecoder decoder, IBinaryInput raw, long rawStart, long rawLength, ReadOptions options, Tree.KsNode source, CancellationToken stopping)
    {
        var sink = new Sink(options, RatioLimit(options, rawLength), stopping);
        try
        {
            using var encoded = new InputRangeStream(raw, rawStart, rawLength);
            decoder.Decode(encoded, sink, stopping);
            if (sink.Failure is null && !sink.WasStopped)
            {
                return ProcessedStream.Of(sink.Finish(source));
            }
        }
        catch (Exception exception)
        {
            sink.Failure ??= ProcessPlan.Failed(exception.Message);
        }

        sink.Release();
        return sink.Failure is { } failure ? ProcessedStream.Failed(failure) : null;
    }

    private static long RatioLimit(ReadOptions options, long rawLength)
    {
        var scaled = rawLength > long.MaxValue / Math.Max(1, options.MaxDecodedRatio) ? long.MaxValue : rawLength * Math.Max(1, options.MaxDecodedRatio);
        return Math.Max(RatioFloor, scaled);
    }

    private sealed class Sink(ReadOptions options, long ratioLimit, CancellationToken stopping) : IKsDecodedSink
    {
        private readonly List<byte[]> chunks = [];
        private long total;
        private ISpillBuffer? spill;

        public KsError? Failure { get; set; }

        public bool WasStopped { get; private set; }

        public bool Write(ReadOnlySpan<byte> bytes)
        {
            if (this.Failure is not null || this.WasStopped)
            {
                return false;
            }

            if (stopping.IsCancellationRequested)
            {
                this.WasStopped = true;
                return false;
            }

            if (bytes.Length > ratioLimit - this.total)
            {
                this.Failure = ProcessPlan.Failed($"decoded size exceeds {options.MaxDecodedRatio.ToString(CultureInfo.InvariantCulture)} times the encoded size");
                return false;
            }

            if (this.spill is null && bytes.Length > options.DecodedMemoryCap - this.total && !this.MoveToSpill(this.total + bytes.Length))
            {
                return false;
            }

            if (this.spill is not null)
            {
                this.spill.Append(bytes);
            }
            else
            {
                this.AppendToChunks(bytes);
            }

            this.total += bytes.Length;
            return true;
        }

        /// <summary>The decoded bytes as an input: sealed, whichever way they were kept.</summary>
        public ProcessedInput Finish(Tree.KsNode source)
        {
            if (this.spill is { } buffer)
            {
                buffer.Seal();
                this.spill = null;
                return new SpilledBuffer(buffer) { Source = source };
            }

            var made = new DecodedBuffer([.. this.chunks], this.total) { Source = source };
            this.chunks.Clear();
            return made;
        }

        /// <summary>Gives back what a decode that did not finish holds: the pooled chunks, and the spill buffer, which is disposed.</summary>
        public void Release()
        {
            foreach (var chunk in this.chunks)
            {
                DecodedBuffer.ReturnChunk(chunk);
            }

            this.chunks.Clear();
            this.spill?.Dispose();
            this.spill = null;
        }

        private bool MoveToSpill(long sizeHint)
        {
            var buffer = options.SpillStore.Open(sizeHint);
            if (buffer is null)
            {
                this.Failure = ProcessPlan.Failed($"decoded size exceeds {Describe(options.DecodedMemoryCap)}");
                return false;
            }

            this.spill = buffer;
            var left = this.total;
            foreach (var chunk in this.chunks)
            {
                var count = (int)Math.Min(DecodedBuffer.ChunkSize, left);
                buffer.Append(chunk.AsSpan(0, count));
                left -= count;
                DecodedBuffer.ReturnChunk(chunk);
            }

            this.chunks.Clear();
            return true;
        }

        private void AppendToChunks(ReadOnlySpan<byte> bytes)
        {
            var position = this.total;
            while (!bytes.IsEmpty)
            {
                var within = (int)(position & (DecodedBuffer.ChunkSize - 1));
                if (within == 0)
                {
                    this.chunks.Add(DecodedBuffer.RentChunk());
                }

                var count = Math.Min(bytes.Length, DecodedBuffer.ChunkSize - within);
                bytes[..count].CopyTo(this.chunks[^1].AsSpan(within));
                bytes = bytes[count..];
                position += count;
            }
        }

        private static string Describe(long bytes)
            => bytes % (1 << 20) == 0 ? $"{(bytes >> 20).ToString(CultureInfo.InvariantCulture)} MB" : $"{bytes.ToString(CultureInfo.InvariantCulture)} bytes";
    }
}
