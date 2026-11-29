using Ksyrt.Mcp.Listing;
using Ksyrt.Mcp.Tests.Support;

namespace Ksyrt.Mcp.Tests.Listing;

public class NodeListingTests
{
    private const string Ksy = """
        meta:
          id: table
          endian: le
        seq:
          - id: groups
            type: group
            repeat: expr
            repeat-expr: 3
          - id: rows
            type: row
            repeat: expr
            repeat-expr: 120
        types:
          group:
            seq:
              - id: cells
                type: u1
                repeat: expr
                repeat-expr: 30
          row:
            seq:
              - id: id
                type: u1
        """;

    private static readonly byte[] Bytes = [.. Enumerable.Range(0, 90 + 120).Select(i => (byte)i)];

    [Fact]
    public void AnArraysElementsAreAWindowAndTheLineSaysWhichAndHowManyMore()
    {
        using var format = new OpenedFormat(Ksy, Bytes);

        var text = Queries.List(format.Session, "rows", 1, 0, 3, CancellationToken.None);

        Assert.Equal("rows  row[]  @90+120  count 120  [0..2]\n  [0]  row  @90+1\n  [1]  row  @91+1\n  [2]  row  @92+1\n  ... 117 more", text);
    }

    [Fact]
    public void SkipAndTakeApplyToTheArrayAtThePath()
    {
        using var format = new OpenedFormat(Ksy, Bytes);

        var text = Queries.List(format.Session, "/rows", 1, 10, 2, CancellationToken.None);

        Assert.Equal("rows  row[]  @90+120  count 120  [10..11]\n  [10]  row  @100+1\n  [11]  row  @101+1\n  ... 108 more", text);
    }

    [Fact]
    public void AWindowThatEndsTheArrayHasNoMore()
    {
        using var format = new OpenedFormat(Ksy, Bytes);

        var text = Queries.List(format.Session, "rows", 1, 118, 5, CancellationToken.None);

        Assert.Equal("rows  row[]  @90+120  count 120  [118..119]\n  [118]  row  @208+1\n  [119]  row  @209+1", text);
    }

    [Fact]
    public void AWindowPastTheEndShowsNoElements()
    {
        using var format = new OpenedFormat(Ksy, Bytes);

        Assert.Equal("rows  row[]  @90+120  count 120", Queries.List(format.Session, "rows", 1, 500, 5, CancellationToken.None));
    }

    [Fact]
    public void AnArrayAtTheDepthLimitHasNoWindow()
    {
        using var format = new OpenedFormat(Ksy, Bytes);

        var text = Queries.List(format.Session, null, 1, 0, 2, CancellationToken.None);

        Assert.Equal("table  @0\n  groups  group[]  @0+90  count 3\n  rows  row[]  @90+120  count 120", text);
    }

    [Fact]
    public void ArraysDeeperDownShowTheirFirstTakeAndSayHowManyMore()
    {
        using var format = new OpenedFormat(Ksy, Bytes);

        var text = Queries.List(format.Session, null, 4, 5, 2, CancellationToken.None);
        var lines = text.Split('\n');

        // The window applies to the array at the path - the root is not one - so skip does not reach the arrays below it.
        Assert.Contains("  groups  group[]  @0+90  count 3  [0..1]", lines);
        Assert.Contains("    [0]  group  @0+30", lines);
        Assert.Contains("      cells  u1[]  @0+30  count 30  [0..1]", lines);
        Assert.Contains("        [0]  u1  @0+1  = 0", lines);
        Assert.Contains("        ... 28 more", lines);
        Assert.Contains("    ... 1 more", lines);
    }

    private const string Long = """
        meta:
          id: long
          endian: le
        seq:
          - id: groups
            type: group
            repeat: expr
            repeat-expr: 3
        types:
          group:
            seq:
              - id: cells
                type: u2
                repeat: expr
                repeat-expr: 1000
        """;

    private static readonly byte[] LongBytes = new byte[3 * 2000];

    [Fact]
    public void AListingStopsAtAWholeLineWithinTheCapAndSaysHowToAskForLess()
    {
        using var format = new OpenedFormat(Long, LongBytes);

        var text = Queries.List(format.Session, null, 4, 0, 1000, CancellationToken.None);

        Assert.True(text.Length <= ListingWriter.Cap, $"{text.Length} characters");
        Assert.True(text.Length > ListingWriter.Cap - 400, $"{text.Length} characters: it stopped long before the cap");
        Assert.EndsWith("\n... truncated: list / with a smaller depth or take", text);
        var lines = text.Split('\n');
        Assert.All(lines[..^1], line => Assert.Matches(@"^ *(\S.*  @\d+|\.\.\. \d+ more|[\w\[\]]+  \S+.*)$", line));
    }

    [Fact]
    public void ATruncatedListingNamesThePathItWasAskedFor()
    {
        using var format = new OpenedFormat(Long, LongBytes);

        var text = Queries.List(format.Session, "groups", 4, 0, 1000, CancellationToken.None);

        Assert.True(text.Length <= ListingWriter.Cap);
        Assert.EndsWith("... truncated: list /groups with a smaller depth or take", text);
    }

    [Fact]
    public void AListingThatFitsIsNotMarkedTruncated()
    {
        using var format = new OpenedFormat(Ksy, Bytes);

        Assert.DoesNotContain("truncated", Queries.List(format.Session, null, 2, 0, 5, CancellationToken.None));
    }
}
