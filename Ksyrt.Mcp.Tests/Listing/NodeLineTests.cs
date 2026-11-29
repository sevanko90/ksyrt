using System.Text;
using Ksyrt.Budgets;
using Ksyrt.Mcp.Listing;
using Ksyrt.Mcp.Tests.Support;
using Ksyrt.Specs;
using Ksyrt.Tree;

namespace Ksyrt.Mcp.Tests.Listing;

public class NodeLineTests
{
    private const string Ksy = """
        meta:
          id: sample
          endian: le
          bit-endian: be
        seq:
          - id: small
            type: u1
          - id: negative
            type: s2
          - id: big
            type: u8
          - id: ratio
            type: f8
          - id: kind
            type: u1
            enum: kinds
          - id: unlisted
            type: u1
            enum: kinds
          - id: flags
            type: b3
          - id: rest
            type: b5
          - id: yes
            type: b1
          - id: pad
            type: b7
          - id: title
            type: strz
            encoding: UTF-8
          - id: long_title
            type: strz
            encoding: UTF-8
          - id: magic
            contents: [0x89, 0x50]
          - id: short_blob
            size: 3
          - id: long_blob
            size: 40
          - id: absent
            type: u1
            if: small == 99
          - id: wrong
            contents: [1, 2]
          - id: tail
            type: u4
        instances:
          doubled:
            value: small * 2
        enums:
          kinds:
            1: one
        """;

    private static byte[] Bytes()
    {
        var bytes = new List<byte> { 5, 0xFE, 0xFF };
        bytes.AddRange(BitConverter.GetBytes(ulong.MaxValue));
        bytes.AddRange(BitConverter.GetBytes(2.5));
        bytes.AddRange([1, 7, 0b1010_0001, 0b1000_0000]);
        bytes.AddRange(Encoding.UTF8.GetBytes("say \"hi\"\n\0"));
        bytes.AddRange(Encoding.UTF8.GetBytes(new string('x', 100) + "\0"));
        bytes.AddRange([0x89, 0x50, 0xAA, 0xBB, 0xCC]);
        bytes.AddRange(Enumerable.Range(0, 40).Select(i => (byte)i));
        bytes.AddRange([0, 0, 1]);
        return [.. bytes];
    }

    private static string Listing(string? path = null, int depth = 1)
    {
        using var format = new OpenedFormat(Ksy, Bytes());
        return Queries.List(format.Session, path, depth, 0, 50, CancellationToken.None);
    }

    [Fact]
    public void ANumberIsDecimalAndAnEnumAddsItsMember()
    {
        var text = Listing();

        Assert.Contains("  small  u1  @0+1  = 5\n", text);
        Assert.Contains("  negative  s2  @1+2  = -2\n", text);
        Assert.Contains("  big  u8  @3+8  = 18446744073709551615\n", text);
        Assert.Contains("  ratio  f8  @11+8  = 2.5\n", text);
        Assert.Contains("  kind  enum kinds  @19+1  = 1 (one)\n", text);
        Assert.Contains("  unlisted  enum kinds  @20+1  = 7\n", text);
    }

    [Fact]
    public void ABitFieldHasItsBitOffsetAndWidth()
    {
        var text = Listing();

        Assert.Contains("  flags  b3  @21.0+3b  = 5\n", text);
        Assert.Contains("  rest  b5  @21.3+5b  = 1\n", text);
        Assert.Contains("  yes  bool  @22.0+1b  = true\n", text);
    }

    [Fact]
    public void AStringIsQuotedAsJsonQuotesItAndCutAtSixtyFourCharacters()
    {
        var text = Listing();

        Assert.Contains("  title  str  @23+10  = \"say \\\"hi\\\"\\n\"\n", text);
        Assert.Contains($"  long_title  str  @33+101  = \"{new string('x', 64)}...\" (+36 chars)\n", text);
    }

    [Fact]
    public void BytesArePairsOfHexAndCutAtSixteen()
    {
        var text = Listing();

        Assert.Contains("  magic  bytes  @134+2  = 89 50\n", text);
        Assert.Contains("  short_blob  bytes  @136+3  = AA BB CC\n", text);
        Assert.Contains("  long_blob  bytes  @139+40  = 00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F ... (+24 bytes)\n", text);
    }

    [Fact]
    public void AFalseIfIsAbsentWithNoRangeOrValue()
    {
        Assert.Contains("  absent  u1  absent\n", Listing());
    }

    [Fact]
    public void AFailedNodeSaysWhatFailedOnItsOwnLine()
    {
        var text = Listing();

        Assert.Matches(@"  wrong  bytes  @179\+2  ! ValidationNotEqualError: .+\n", text);
        Assert.Matches(@"  tail  u4  ! EndOfStreamError: .+", text);
        Assert.Contains("  small  u1", text);
    }

    [Fact]
    public void InstancesFollowTheSeqAttributesAndAreEvaluatedWhenListed()
    {
        var lines = Listing().Split('\n');

        Assert.Equal("  doubled  integer  = 10", lines[^1]);
        Assert.StartsWith("  tail", lines[^2]);
    }

    [Fact]
    public void TheRootHasNoTypeAndNoEndWhenItsEndIsNotKnown()
    {
        Assert.StartsWith("sample  @0\n", Listing());
    }

    [Fact]
    public void ANodeUnderAPathIsListedWithItsPathsLastName()
    {
        Assert.Equal("long_blob  bytes  @139+40  = 00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F ... (+24 bytes)", Listing("long_blob"));
        Assert.Equal(Listing("long_blob"), Listing("/long_blob"));
    }

    [Fact]
    public void BytesPastTheEndOfAnInputStillArrivingAreIncompleteNotAnError()
    {
        var spec = KsySpec.Load("""
            meta:
              id: arriving
              endian: le
            seq:
              - id: first
                type: u1
              - id: second
                type: u4
            """);
        using var tree = spec.Open(new ArrivingInput([1, 2]));
        var line = new StringBuilder();

        NodeLine.Append(line, tree.Root["second"], "second", showType: true);
        var asText = line.ToString();

        Assert.Equal("second  u4  incomplete", asText);
    }

    [Fact]
    public void WhatABudgetStopsIsPendingAndTheRestIsStillListed()
    {
        const string ksy = """
            meta:
              id: counted
            seq:
              - id: first
                type: u1
              - id: items
                type: item
                repeat: eos
              - id: last
                type: u1
            types:
              item:
                seq:
                  - id: size
                    type: u1
                  - id: body
                    size: size
            """;
        var bytes = Enumerable.Range(0, 400).SelectMany(_ => new byte[] { 1, 9 }).ToArray();
        using var format = new OpenedFormat(ksy, bytes);

        var text = Queries.List(format.Session, null, 2, 0, 10, CancellationToken.None, new CallLimits(1 << 20, 25));

        Assert.Contains("  first  u1  @0+1  = 1\n", text);
        Assert.Matches(@"  items  item\[\]  @1  count ≥ \d+, pending", text);
        Assert.Contains("  last  u1", text);
    }

    [Fact]
    public void ANodeAskedForByItselfIsSettledSoItIsNotLeftPending()
    {
        const string ksy = """
            meta:
              id: counted
            seq:
              - id: items
                type: item
                repeat: eos
            types:
              item:
                seq:
                  - id: size
                    type: u1
                  - id: body
                    size: size
            """;
        var bytes = Enumerable.Range(0, 400).SelectMany(_ => new byte[] { 1, 9 }).ToArray();
        using var format = new OpenedFormat(ksy, bytes);

        var text = Queries.List(format.Session, "items", 0, 0, 10, CancellationToken.None, new CallLimits(1 << 20, 25));

        Assert.Equal("items  item[]  @0  count 400", text);
    }

    [Fact]
    public void AnObjectAskedForIsNotSettledSoListingTheRootDoesNotWalkItsRepeats()
    {
        // Settling the root would walk 'items' to find the root's end: on a multi-gigabyte file that is
        // the whole settling time spent on every open, for a repeat nobody asked about.
        const string ksy = """
            meta:
              id: counted
            seq:
              - id: first
                type: u1
              - id: items
                type: item
                repeat: eos
            types:
              item:
                seq:
                  - id: size
                    type: u1
                  - id: body
                    size: size
            """;
        var bytes = Enumerable.Range(0, 400).SelectMany(_ => new byte[] { 1, 9 }).ToArray();
        using var format = new OpenedFormat(ksy, bytes);

        var text = Queries.List(format.Session, null, 1, 0, 10, CancellationToken.None, new CallLimits(1 << 20, 25));

        Assert.Matches(@"  items  item\[\]  @1  count ≥ \d+, pending", text);
    }
}
