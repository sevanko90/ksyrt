using System.Text;
using Ksyrt.Input;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Streams;

public class KsEncodingTests
{
    [Theory]
    [InlineData("UTF-8", 65001, 1)]
    [InlineData("utf8", 65001, 1)]
    [InlineData("ASCII", 20127, 1)]
    [InlineData("UTF-16LE", 1200, 2)]
    [InlineData("utf_16be", 1201, 2)]
    [InlineData("UTF-32LE", 12000, 4)]
    [InlineData("UTF-32BE", 12001, 4)]
    [InlineData("ISO-8859-1", 28591, 1)]
    [InlineData("latin1", 28591, 1)]
    [InlineData("ISO-8859-2", 28592, 1)]
    [InlineData("iso-8859-15", 28605, 1)]
    [InlineData("windows-1251", 1251, 1)]
    [InlineData("cp1252", 1252, 1)]
    [InlineData("IBM437", 437, 1)]
    [InlineData("cp437", 437, 1)]
    [InlineData("IBM866", 866, 1)]
    [InlineData("Shift_JIS", 932, 1)]
    [InlineData("sjis", 932, 1)]
    [InlineData("Big5", 950, 1)]
    [InlineData("GBK", 936, 1)]
    [InlineData("EUC-KR", 51949, 1)]
    [InlineData("KOI8-R", 20866, 1)]
    public void KaitaiNames_ResolveCaseInsensitively(string name, int codePage, int terminatorWidth)
    {
        var encoding = KsEncoding.Find(name);

        Assert.NotNull(encoding);
        Assert.Equal(codePage, encoding.Encoding.CodePage);
        Assert.Equal(terminatorWidth, encoding.TerminatorWidth);
        Assert.Equal(name, encoding.Name);
    }

    [Theory]
    [InlineData("no-such-encoding")]
    [InlineData("ISO-8859-16")]
    public void AnUnknownName_IsNull(string name) => Assert.Null(KsEncoding.Find(name));

    [Theory]
    [InlineData("UTF-8", new byte[] { 0x68, 0xC3, 0xA9 }, "hé")]
    [InlineData("UTF-16LE", new byte[] { 0x68, 0x00, 0xE9, 0x00 }, "hé")]
    [InlineData("UTF-16BE", new byte[] { 0x00, 0x68, 0x00, 0xE9 }, "hé")]
    [InlineData("UTF-32LE", new byte[] { 0x68, 0, 0, 0 }, "h")]
    [InlineData("UTF-32BE", new byte[] { 0, 0, 0, 0x68 }, "h")]
    [InlineData("ISO-8859-1", new byte[] { 0x68, 0xE9 }, "hé")]
    [InlineData("windows-1251", new byte[] { 0xC0 }, "А")]
    [InlineData("cp437", new byte[] { 0xB0, 0x82 }, "░é")]
    [InlineData("Shift_JIS", new byte[] { 0x82, 0xA0 }, "あ")]
    [InlineData("ASCII", new byte[] { 0x41, 0xC1 }, "A?")]
    public void Decode_OverContiguousAndSplitInputs(string name, byte[] bytes, string expected)
    {
        var encoding = KsEncoding.Find(name)!;

        Assert.Equal(expected, encoding.Decode(new MemoryInput(bytes), new ByteRange(0, bytes.Length)));
        Assert.Equal(expected, encoding.Decode(SplitInput.Every(1, bytes), new ByteRange(0, bytes.Length)));
    }

    [Fact]
    public void ResolvingALegacyCodePage_RegistersNothingProcessWide()
    {
        Assert.NotNull(KsEncoding.Find("cp437"));

        Assert.Throws<NotSupportedException>(() => Encoding.GetEncoding(437));
    }

    [Theory]
    [MemberData(nameof(TestInputs.Kinds), MemberType = typeof(TestInputs))]
    public void Strz_StopsAtAZeroOfTheEncodingsWidth(string kind)
    {
        // UTF-16LE "A", a terminator, "B": the first aligned 00 00 unit is at 2.
        byte[] utf16 = [0x41, 0x00, 0x00, 0x00, 0x42, 0x00];
        var io = new KsStream(TestInputs.Create(kind, utf16));
        var encoding = KsEncoding.Find("UTF-16LE")!;

        Assert.Equal(ReadStatus.Done, io.ReadStrz(encoding, false, true, true, out var range));
        Assert.Equal(new ByteRange(0, 2), range);
        Assert.Equal("A", encoding.Decode(io.Input, range));
        Assert.Equal(4, io.Pos);

        byte[] utf8 = [0x68, 0x69, 0x00, 0x21];
        var narrow = new KsStream(TestInputs.Create(kind, utf8));
        narrow.ReadStrz(KsEncoding.Find("UTF-8")!, false, true, true, out var hi);
        Assert.Equal(new ByteRange(0, 2), hi);
    }

    [Fact]
    public void AnEmptyRange_DecodesToEmpty()
        => Assert.Equal(string.Empty, KsEncoding.Find("UTF-8")!.Decode(new MemoryInput(Array.Empty<byte>()), new ByteRange(0, 0)));
}
