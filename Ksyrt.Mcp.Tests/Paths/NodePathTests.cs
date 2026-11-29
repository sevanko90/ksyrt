using Ksyrt.Mcp.Paths;
using Ksyrt.Mcp.Tests.Support;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Tests.Paths;

public class NodePathTests
{
    private const string Ksy = """
        meta:
          id: file
          endian: le
        seq:
          - id: header
            type: header
          - id: entries
            type: entry
            repeat: expr
            repeat-expr: 3
        types:
          header:
            seq:
              - id: magic
                size: 2
          entry:
            seq:
              - id: name
                type: u1
        """;

    [Theory]
    [InlineData("header.magic")]
    [InlineData("/header/magic")]
    public void BothFormsGiveTheSameSteps(string path)
    {
        var steps = NodePath.Parse(path);

        Assert.Equal([PathStep.OfMember("header"), PathStep.OfMember("magic")], steps);
    }

    [Fact]
    public void ElementsAreWrittenInBracketsOrAsNumbers()
    {
        var expected = new[] { PathStep.OfMember("entries"), PathStep.OfElement(2), PathStep.OfMember("name") };

        Assert.Equal(expected, NodePath.Parse("entries[2].name"));
        Assert.Equal(expected, NodePath.Parse("/entries/2/name"));
        Assert.Equal([PathStep.OfMember("a"), PathStep.OfElement(1), PathStep.OfElement(4)], NodePath.Parse("a[1][4]"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("/")]
    public void TheEmptyPathAndTheSlashAreTheRoot(string? path)
    {
        Assert.Empty(NodePath.Parse(path));
    }

    [Theory]
    [InlineData("header..magic")]
    [InlineData("header.")]
    [InlineData(".header")]
    [InlineData("entries[x]")]
    [InlineData("entries[")]
    [InlineData("entries[2")]
    [InlineData("entries[-1]")]
    [InlineData("entries[2]name")]
    [InlineData("header magic")]
    [InlineData("/header/mag ic")]
    [InlineData("/header/-1")]
    [InlineData("entries[99999999999999999999]")]
    public void BadInputIsAToolErrorThatSaysWhatIsAccepted(string path)
    {
        var error = Assert.Throws<McpException>(() => NodePath.Parse(path));

        Assert.Contains("header.entries[3].name", error.Message);
        Assert.Contains("/header/entries/3/name", error.Message);
    }

    [Fact]
    public void FindsANodeInEitherForm()
    {
        using var format = new OpenedFormat(Ksy, 0x4D, 0x5A, 7, 8, 9);
        var root = format.Session.Tree.Root;

        Assert.Equal("/header/magic", NodePath.Find(root, "header.magic").Path);
        Assert.Equal("/entries/1/name", NodePath.Find(root, "entries[1].name").Path);
        Assert.Equal("/entries/1/name", NodePath.Find(root, "/entries/1/name").Path);
        Assert.Equal(8, NodePath.Find(root, "/entries/1/name").AsInteger());
        Assert.Equal(root, NodePath.Find(root, ""));
        Assert.Equal(root, NodePath.Find(root, "/"));
    }

    [Fact]
    public void AMissingMemberIsAnErrorNamingTheMembersItCouldHaveBeen()
    {
        using var format = new OpenedFormat(Ksy, 0x4D, 0x5A, 7, 8, 9);

        var atRoot = Assert.Throws<McpException>(() => NodePath.Find(format.Session.Tree.Root, "heder"));
        var inside = Assert.Throws<McpException>(() => NodePath.Find(format.Session.Tree.Root, "header.maigc"));

        Assert.Contains("header, entries", atRoot.Message);
        Assert.Contains("'heder'", atRoot.Message);
        Assert.Contains("/header", inside.Message);
        Assert.Contains("magic", inside.Message);
    }

    [Fact]
    public void ElementsOfAnythingButAnArrayAreRefused()
    {
        using var format = new OpenedFormat(Ksy, 0x4D, 0x5A, 7, 8, 9);
        var root = format.Session.Tree.Root;

        Assert.Contains("is not an array", Assert.Throws<McpException>(() => NodePath.Find(root, "header[0]")).Message);
        Assert.Contains("is an array", Assert.Throws<McpException>(() => NodePath.Find(root, "entries.name")).Message);
    }

    [Fact]
    public void AnElementPastTheEndIsAnErrorSayingHowManyThereAre()
    {
        using var format = new OpenedFormat(Ksy, 0x4D, 0x5A, 7, 8, 9);

        var error = Assert.Throws<McpException>(() => NodePath.Find(format.Session.Tree.Root, "entries[3]"));

        Assert.Contains("3 elements", error.Message);
        Assert.Contains("0..2", error.Message);
    }

    [Fact]
    public void ThroughANodeThatHasNoMembersIsAnErrorSayingSo()
    {
        using var format = new OpenedFormat(Ksy, 0x4D, 0x5A, 7, 8, 9);

        var error = Assert.Throws<McpException>(() => NodePath.Find(format.Session.Tree.Root, "entries[0].name.x"));

        Assert.Contains("no members", error.Message);
    }
}
