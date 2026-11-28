using System;

namespace Ksyrt.Streams;

// Bit-sized integers, b1-b64, ported from KaitaiStream.ReadBitsIntBe and ReadBitsIntLe (MIT; see
// THIRD-PARTY-NOTICES.txt). Bit reads do not align: they continue from the pending bits of the
// last byte consumed, and take whole bytes from the input as they need them.
public partial struct KsStream
{
    /// <summary>
    /// Reads an <paramref name="n"/>-bit unsigned integer, most significant bit first (Kaitai's
    /// <c>bNbe</c>, <c>bit-endian: be</c>), continuing from any pending bits. Bits left over in
    /// the last byte taken stay pending for the next bit read. <paramref name="n"/> is 0..64.
    /// </summary>
    public ReadStatus ReadBitsIntBe(int n, out ulong bitsInt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(n, 64);

        ulong result = 0;
        ulong newBits = this.bits;
        long newPosition = this.position;
        int bitsNeeded = n - this.bitsLeft;
        int newBitsLeft = -bitsNeeded & 7; // `-bitsNeeded mod 8`

        if (bitsNeeded > 0)
        {
            int bytesNeeded = ((bitsNeeded - 1) / 8) + 1; // `ceil(bitsNeeded / 8)`
            Span<byte> scratch = stackalloc byte[8];
            var status = this.Fetch(this.position, bytesNeeded, scratch, out var run);
            if (status != ReadStatus.Done)
            {
                bitsInt = 0;
                return status;
            }

            for (int i = 0; i < bytesNeeded; i++)
                result = result << 8 | run[i];

            ulong taken = result;
            result = result >> newBitsLeft | this.bits << bitsNeeded;
            newBits = taken; // masked below
            newPosition += bytesNeeded;
        }
        else
        {
            result = this.bits >> -bitsNeeded; // shift the bits not needed out
        }

        // `newBitsLeft` is 0..7, so `1UL << 64` never arises.
        newBits &= (1UL << newBitsLeft) - 1;

        this.position = newPosition;
        this.bits = newBits;
        this.bitsLeft = newBitsLeft;
        bitsInt = result;
        return ReadStatus.Done;
    }

    /// <summary>
    /// Reads an <paramref name="n"/>-bit unsigned integer, least significant bit first (Kaitai's
    /// <c>bNle</c>, <c>bit-endian: le</c>), continuing from any pending bits. Bits left over in
    /// the last byte taken stay pending for the next bit read. <paramref name="n"/> is 0..64.
    /// </summary>
    public ReadStatus ReadBitsIntLe(int n, out ulong bitsInt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(n, 64);

        ulong result = 0;
        ulong newBits;
        long newPosition = this.position;
        int bitsNeeded = n - this.bitsLeft;

        if (bitsNeeded > 0)
        {
            int bytesNeeded = ((bitsNeeded - 1) / 8) + 1; // `ceil(bitsNeeded / 8)`
            Span<byte> scratch = stackalloc byte[8];
            var status = this.Fetch(this.position, bytesNeeded, scratch, out var run);
            if (status != ReadStatus.Done)
            {
                bitsInt = 0;
                return status;
            }

            for (int i = 0; i < bytesNeeded; i++)
                result |= (ulong)run[i] << (i * 8);

            // C# masks a ulong shift count with `& 63`, so `>> 64` would be `>> 0`.
            newBits = bitsNeeded < 64 ? result >> bitsNeeded : 0;
            result = result << this.bitsLeft | this.bits;
            newPosition += bytesNeeded;
        }
        else
        {
            result = this.bits;
            newBits = this.bits >> n;
        }

        if (n < 64)
            result &= (1UL << n) - 1;

        this.position = newPosition;
        this.bits = newBits;
        this.bitsLeft = -bitsNeeded & 7; // `-bitsNeeded mod 8`
        bitsInt = result;
        return ReadStatus.Done;
    }
}
