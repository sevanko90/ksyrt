using System.Text;
using Ksyrt.Mcp.Listing;
using Ksyrt.Mcp.Tests.Support;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Tests.Listing;

public class QueriesTests
{
    private const string Ksy = """
        meta:
          id: sample
          endian: le
        doc: A sample file.
        seq:
          - id: name
            type: strz
            encoding: UTF-8
            doc: The file's name, as the author typed it.
          - id: blob
            size: 100
          - id: hidden
            size: 4
            process: xor(0xFF)
          - id: bad
            type: guarded
          - id: after
            type: u1
        types:
          guarded:
            seq:
              - id: tag
                contents: [1]
              - id: value
                type: u2
        """;

    private static byte[] Bytes()
    {
        var bytes = new List<byte>(Encoding.UTF8.GetBytes(new string('n', 80) + "\"\0"));
        bytes.AddRange(Enumerable.Range(0, 100).Select(i => (byte)i));
        bytes.AddRange([0xFF, 0xFE, 0xFD, 0xFC]);
        bytes.AddRange([2, 0, 0]);
        return [.. bytes];
    }

    [Fact]
    public void GetShowsALongStringWholeAndTheDocOfTheAttribute()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var text = Queries.Get(format.Session, "name", 4096, CancellationToken.None);

        var lines = text.Split('\n');
        Assert.Equal("/name  str  @0+82  = \"" + new string('n', 64) + "...\" (+17 chars)", lines[0]);
        Assert.Equal("doc: The file's name, as the author typed it.", lines[1]);
        Assert.Equal("value: \"" + new string('n', 80) + "\\\"\"", lines[2]);
    }

    [Fact]
    public void GetShowsBytesThirtyTwoARowWithTheirOffsetUpToMaxBytes()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var text = Queries.Get(format.Session, "blob", 40, CancellationToken.None);

        var lines = text.Split('\n');
        Assert.StartsWith("/blob  bytes  @82+100  = 00 01", lines[0]);
        Assert.Equal("value: 100 bytes", lines[1]);
        Assert.Equal("00000052  " + string.Join(' ', Enumerable.Range(0, 32).Select(i => i.ToString("X2"))), lines[2]);
        Assert.Equal("00000072  " + string.Join(' ', Enumerable.Range(32, 8).Select(i => i.ToString("X2"))), lines[3]);
        Assert.Equal("... 60 more bytes: raise max_bytes (up to 4096) or use hex", lines[4]);
    }

    [Fact]
    public void GetShowsTheRawBytesAProcessedAttributeIsDecodedFrom()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var text = Queries.Get(format.Session, "hidden", 4096, CancellationToken.None);

        var lines = text.Split('\n');
        Assert.Contains("00 01 02 03", lines[0]);
        Assert.Contains(lines, line => line == "decoded from /hidden @182+4");
        Assert.Equal("value: 4 bytes", lines[1]);
        Assert.Equal("00000000  00 01 02 03", lines[2]);
    }

    [Fact]
    public void GetShowsAnErrorOnTheNodeAndTheCauseOfABlockedOne()
    {
        using var format = new OpenedFormat("""
            meta:
              id: sample
            seq:
              - id: first
                size: 100
              - id: second
                size: 1
            """, 1, 2, 3);

        var failed = Queries.Get(format.Session, "first", 4096, CancellationToken.None);
        var blocked = Queries.Get(format.Session, "second", 4096, CancellationToken.None);

        Assert.Matches(@"^/first  bytes  ! EndOfStreamError: .+$", failed);
        Assert.Matches(@"^/second  bytes  ! PrecedingAttributeFailed: .+\ncaused by: EndOfStreamError: .+$", blocked);
    }

    [Fact]
    public void GetShowsAValidationFailureOnTheNodeThatFailedIt()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var text = Queries.Get(format.Session, "bad.tag", 4096, CancellationToken.None);

        Assert.Matches(@"^/bad/tag  bytes  @\d+\+1  ! ValidationNotEqualError: .+$", text);
    }

    [Fact]
    public void GetOfAnObjectIsItsLineAndDoc()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        Assert.Equal("/  sample  @0\ndoc: A sample file.", Queries.Get(format.Session, "", 4096, CancellationToken.None));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4097)]
    public void GetRefusesAMaxBytesOutOfRange(int maxBytes)
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var error = Assert.Throws<McpException>(() => Queries.Get(format.Session, "blob", maxBytes, CancellationToken.None));

        Assert.Contains("max_bytes", error.Message);
        Assert.Contains("1 to 4096", error.Message);
    }

    [Fact]
    public void LocateGivesThePathOutermostFirstOneLineEach()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var text = Queries.Locate(format.Session, "0x60", CancellationToken.None);

        var lines = text.Split('\n');
        Assert.StartsWith("/  sample  @0", lines[0]);
        Assert.StartsWith("/blob  bytes  @82+100", lines[1]);
        Assert.Equal(2, lines.Length);
    }

    [Fact]
    public void LocateAcceptsDecimalAndHexadecimalOffsets()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        Assert.Equal(Queries.Locate(format.Session, "100", CancellationToken.None), Queries.Locate(format.Session, "0x64", CancellationToken.None));
        Assert.EndsWith("/blob  bytes  @82+100  = 00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F ... (+84 bytes)", Queries.Locate(format.Session, "100", CancellationToken.None));
    }

    [Fact]
    public void LocatePastTheEndSaysSoRatherThanFailing()
    {
        using var format = new OpenedFormat("""
            meta:
              id: sample
            seq:
              - id: only
                size: 4
            """, 1, 2, 3, 4, 5, 6);

        var text = Queries.Locate(format.Session, "100000", CancellationToken.None);

        Assert.Contains("outside the format", text);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0x")]
    [InlineData("ten")]
    [InlineData("")]
    public void AnOffsetThatIsNotANumberIsAToolError(string offset)
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var error = Assert.Throws<McpException>(() => Queries.Locate(format.Session, offset, CancellationToken.None));

        Assert.Contains("0x", error.Message);
    }

    [Fact]
    public void HexShowsSixteenARowWithTheOffset()
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        var text = Queries.Hex(format.Session.Tree.Input, "0x52", 20);

        Assert.Equal("00000052  00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F\n00000062  10 11 12 13", text);
    }

    [Fact]
    public void HexStopsAtTheEndOfTheFileAndPastItSaysSo()
    {
        using var format = new OpenedFormat(Ksy, Bytes());
        var length = new FileInfo(format.File).Length;

        var last = Queries.Hex(format.Session.Tree.Input, (length - 2).ToString(), 100);
        var past = Queries.Hex(format.Session.Tree.Input, length.ToString(), 10);

        Assert.DoesNotContain("\n", last);
        Assert.Contains("is at or past the end", past);
        Assert.Contains($"{length} bytes", past);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4097)]
    public void HexRefusesALengthOutOfRange(int length)
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        Assert.Throws<McpException>(() => Queries.Hex(format.Session.Tree.Input, "0", length));
    }

    [Theory]
    [InlineData(-1, 0, 1)]
    [InlineData(17, 0, 1)]
    [InlineData(1, -1, 1)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 0, 1001)]
    public void AListingRefusesAnArgumentOutOfRange(int depth, long skip, int take)
    {
        using var format = new OpenedFormat(Ksy, Bytes());

        Assert.Throws<McpException>(() => Queries.List(format.Session, null, depth, skip, take, CancellationToken.None));
    }

    [Fact]
    public void OpenLeadsWithTheProblemsThenTheHandleThenTheRoot()
    {
        using var format = new OpenedFormat("""
            meta:
              id: broken
            seq:
              - id: size
                type: u1
              - id: body
                size: nothing_here
              - id: unknown_key_user
                type: u1
                bogus: 1
            """, 1, 2, 3);

        var text = Queries.Open(format.Session, CancellationToken.None);

        var lines = text.Split('\n');
        var handle = Array.IndexOf(lines, "handle t1");
        Assert.True(handle >= 2, text);
        Assert.All(lines[..handle], line => Assert.Matches(@"^(error|warning) \d+:\d+: .+$", line));
        Assert.Contains(lines[..handle], line => line.Contains("bogus", StringComparison.Ordinal));
        Assert.Contains(lines[..handle], line => line.Contains("nothing_here", StringComparison.Ordinal));
        Assert.Equal("broken  @0", lines[handle + 1]);
        Assert.Contains("  size  u1  @0+1  = 1", lines);
        Assert.Matches(@"  body  bytes  ! SpecError: .+", text);
    }
}
