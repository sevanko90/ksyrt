using System;
using System.Buffers;
using System.Text;
using Ksyrt.Input;

namespace Ksyrt.Streams;

/// <summary>
/// A string encoding as a <c>.ksy</c> names it (<c>encoding: UTF-8</c>, <c>Shift_JIS</c>,
/// <c>cp437</c>), resolved once to a .NET <see cref="System.Text.Encoding"/>, with the width of
/// the zero terminator a <c>strz</c> in it ends at. Strings are decoded from a
/// <see cref="ByteRange"/> only when one is asked for; reading a <c>str</c> returns the range.
///
/// Legacy code pages come from <see cref="CodePagesEncodingProvider"/> directly, so resolving one
/// never registers a provider process-wide on the host's behalf.
/// </summary>
public sealed class KsEncoding
{
    private static readonly byte[] Zeros = new byte[4];

    private KsEncoding(string name, Encoding encoding, int terminatorWidth)
    {
        this.Name = name;
        this.Encoding = encoding;
        this.TerminatorWidth = terminatorWidth;
    }

    /// <summary>The name as the spec gave it.</summary>
    public string Name { get; }

    /// <summary>The .NET encoding strings are decoded with. Malformed bytes decode to its
    /// replacement character rather than failing, as in Kaitai's C# runtime.</summary>
    public Encoding Encoding { get; }

    /// <summary>How many zero bytes end a <c>strz</c>: 2 for UTF-16, 4 for UTF-32, otherwise 1.
    /// Kaitai compares a multi-byte terminator a whole unit at a time.</summary>
    public int TerminatorWidth { get; }

    /// <summary>The zero terminator a <c>strz</c> in this encoding ends at.</summary>
    public ReadOnlySpan<byte> Terminator => Zeros.AsSpan(0, this.TerminatorWidth);

    /// <summary>
    /// The encoding <paramref name="kaitaiName"/> names, or null if it is not one .NET can
    /// decode. Matching ignores case, hyphens, underscores and spaces, and accepts Kaitai's
    /// canonical names and the common aliases it warns about (<c>utf8</c>, <c>latin1</c>,
    /// <c>cp437</c>, <c>sjis</c>), then any name .NET's code page provider knows. Not cached:
    /// a spec resolves each attribute's encoding once.
    /// </summary>
    public static KsEncoding? Find(string kaitaiName)
    {
        ArgumentNullException.ThrowIfNull(kaitaiName);
        string key = Normalise(kaitaiName);

        var builtIn = key switch
        {
            "UTF8" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            "ASCII" or "USASCII" => Encoding.ASCII,
            "UTF16LE" => (Encoding)Encoding.Unicode,
            "UTF16BE" => Encoding.BigEndianUnicode,
            "UTF32LE" => Encoding.UTF32,
            "UTF32BE" => new UTF32Encoding(bigEndian: true, byteOrderMark: false),
            "ISO88591" or "LATIN1" or "ISOLATIN1" or "CP28591" => Encoding.Latin1,
            _ => null,
        };
        if (builtIn is not null)
            return new KsEncoding(kaitaiName, builtIn, TerminatorWidthOf(key));

        int codePage = CodePageOf(key);
        if (codePage < 0)
            return null;

        var legacy = codePage > 0
            ? CodePagesEncodingProvider.Instance.GetEncoding(codePage)
            : CodePagesEncodingProvider.Instance.GetEncoding(kaitaiName);
        return legacy is null ? null : new KsEncoding(kaitaiName, legacy, 1);
    }

    /// <summary>
    /// The way Kaitai's style guide spells the encoding <paramref name="kaitaiName"/> names - <c>UTF-8</c>,
    /// <c>ASCII</c>, <c>UTF-16LE</c>, <c>ISO-8859-1</c>, <c>IBM437</c>, <c>SJIS</c>, <c>windows-1252</c> - or null when
    /// the name is none of the families that have one. It is the name itself when that is already the canonical
    /// spelling, so a name differing from the answer is one a spec should write otherwise.
    /// </summary>
    /// <param name="kaitaiName">An encoding name as a spec gives it.</param>
    public static string? CanonicalName(string kaitaiName)
    {
        ArgumentNullException.ThrowIfNull(kaitaiName);
        var key = Normalise(kaitaiName);
        return key switch
        {
            "UTF8" => "UTF-8",
            "ASCII" or "USASCII" => "ASCII",
            "UTF16LE" => "UTF-16LE",
            "UTF16BE" => "UTF-16BE",
            "UTF32LE" => "UTF-32LE",
            "UTF32BE" => "UTF-32BE",
            "LATIN1" or "ISOLATIN1" or "ISO88591" => "ISO-8859-1",
            "SJIS" or "SHIFTJIS" => "SJIS",
            _ when key.StartsWith("ISO8859", StringComparison.Ordinal) && key.Length > 7 => "ISO-8859-" + key[7..],
            _ when key.StartsWith("IBM", StringComparison.Ordinal) && int.TryParse(key.AsSpan(3), out _) => key,
            _ when key.StartsWith("CP", StringComparison.Ordinal) && int.TryParse(key.AsSpan(2), out var page) => page is 437 or 850 or 866 ? "IBM" + page : "windows-" + page,
            _ when key.StartsWith("WINDOWS", StringComparison.Ordinal) && int.TryParse(key.AsSpan(7), out _) => "windows-" + key[7..],
            _ => null,
        };
    }

    /// <summary>
    /// Decodes the bytes of <paramref name="range"/> in <paramref name="input"/> to a string -
    /// the one allocation a string value costs, made only when the value is asked for. The bytes
    /// are read from one contiguous span when the input has them so, otherwise gathered into a
    /// pooled buffer. The range must be one a read returned (so its bytes have arrived), and no
    /// longer than <see cref="int.MaxValue"/> bytes.
    /// </summary>
    public string Decode(IBinaryInput input, ByteRange range)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (range.Length > int.MaxValue || range.Length < 0)
            throw new ArgumentOutOfRangeException(nameof(range), range, "A string is at most int.MaxValue bytes.");

        int length = (int)range.Length;
        if (length == 0)
            return string.Empty;

        var run = input.GetContiguousSpan(range.Offset, length);
        if (run.Length == length)
            return this.Encoding.GetString(run);

        byte[] gathered = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (input.CopyTo(range.Offset, gathered.AsSpan(0, length)) < length)
                throw new InvalidOperationException("The input no longer serves the whole range.");
            return this.Encoding.GetString(gathered, 0, length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(gathered);
        }
    }

    /// <summary>The name with case, hyphens, underscores and spaces taken out.</summary>
    private static string Normalise(string name)
    {
        Span<char> kept = name.Length <= 64 ? stackalloc char[name.Length] : new char[name.Length];
        int count = 0;
        foreach (char c in name)
        {
            if (c is '-' or '_' or ' ')
                continue;
            kept[count++] = char.ToUpperInvariant(c);
        }

        return new string(kept[..count]);
    }

    private static int TerminatorWidthOf(string key) => key switch
    {
        "UTF16LE" or "UTF16BE" => 2,
        "UTF32LE" or "UTF32BE" => 4,
        _ => 1,
    };

    /// <summary>The code page of a normalised legacy name, 0 to look the name up as given, or -1
    /// for a name Kaitai knows that .NET has no code page for.</summary>
    private static int CodePageOf(string key)
    {
        if (key.StartsWith("ISO8859", StringComparison.Ordinal))
        {
            return key[7..] switch
            {
                "2" => 28592,
                "3" => 28593,
                "4" => 28594,
                "5" => 28595,
                "6" => 28596,
                "7" => 28597,
                "8" => 28598,
                "9" => 28599,
                "13" => 28603,
                "15" => 28605,
                _ => -1, // 10, 11, 14 and 16: no .NET code page
            };
        }

        if (key.StartsWith("WINDOWS", StringComparison.Ordinal) && int.TryParse(key.AsSpan(7), out int windows))
            return windows;
        if (key.StartsWith("IBM", StringComparison.Ordinal) && int.TryParse(key.AsSpan(3), out int ibm))
            return ibm;
        if (key.StartsWith("CP", StringComparison.Ordinal) && int.TryParse(key.AsSpan(2), out int cp))
            return cp;

        return key switch
        {
            "SHIFTJIS" or "SJIS" or "MSKANJI" or "WINDOWS31J" => 932,
            "BIG5" => 950,
            "GBK" => 936,
            "GB2312" => 936,
            "GB18030" => 54936,
            "EUCKR" => 51949,
            "EUCJP" => 20932,
            "KOI8R" => 20866,
            "KOI8U" => 21866,
            _ => 0,
        };
    }
}
