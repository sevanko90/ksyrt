using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Tests.Support;

namespace Ksyrt.Mcp.Tests.Tools;

public sealed class KsyrtToolsTests : IDisposable
{
    private const string Ksy = """
        meta:
          id: pair
          endian: le
        seq:
          - id: left
            type: u2
          - id: right
            type: u2
          - id: tag
            type: strz
            encoding: UTF-8
        """;

    private readonly TempFolder folder = new();
    private readonly string file;

    public KsyrtToolsTests()
    {
        this.file = this.folder.Write("pair.bin", [1, 0, 2, 0, (byte)'h', (byte)'i', 0]);
    }

    public void Dispose() => this.folder.Dispose();

    private static async Task<string> HandleOf(InMemoryServer server, Dictionary<string, object?> arguments)
    {
        var (text, isError) = await server.CallAsync("open", arguments);
        Assert.False(isError, text);
        return text.Split('\n').Single(line => line.StartsWith("handle ", StringComparison.Ordinal))["handle ".Length..];
    }

    [Fact]
    public async Task TheServerOffersTheSixToolsAndNoOthers()
    {
        await using var server = await InMemoryServer.StartAsync();

        var tools = await server.Client.ListToolsAsync();

        Assert.Equal(["close", "get", "hex", "list", "locate", "open"], tools.Select(tool => tool.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Description)));
    }

    [Fact]
    public async Task OpenReturnsAHandleAndTheRootToDepthOne()
    {
        await using var server = await InMemoryServer.StartAsync();

        var (text, isError) = await server.CallAsync("open", new() { ["file"] = this.file, ["spec_text"] = Ksy });

        Assert.False(isError);
        Assert.Equal("handle t1\npair  @0\n  left  u2  @0+2  = 1\n  right  u2  @2+2  = 2\n  tag  str  @4+3  = \"hi\"", text);
    }

    [Fact]
    public async Task OpenWithASpecFileResolvesImportsFromItsFolderThenTheImportDirs()
    {
        this.folder.Write("specs/main.ksy", "meta:\n  id: main\n  imports:\n    - local\n    - /shared/common\nseq:\n  - id: a\n    type: local\n  - id: b\n    type: common\n");
        this.folder.Write("specs/local.ksy", "meta:\n  id: local\n  endian: le\nseq:\n  - id: x\n    type: u1\n");
        this.folder.Write("libs/shared/common.ksy", "meta:\n  id: common\n  endian: le\nseq:\n  - id: y\n    type: u1\n");
        await using var server = await InMemoryServer.StartAsync();

        var (text, isError) = await server.CallAsync("open", new()
        {
            ["file"] = this.file,
            ["spec_file"] = Path.Combine(this.folder.Path, "specs", "main.ksy"),
            ["import_dirs"] = new[] { Path.Combine(this.folder.Path, "libs") },
        });

        Assert.False(isError, text);
        Assert.DoesNotContain("error", text);
        Assert.Contains("  a  local  @0+1", text);
        Assert.Contains("  b  common  @1+1", text);
    }

    [Fact]
    public async Task ASpecWithAnErrorShowsItsDiagnosticAndTheTreeIsStillOpen()
    {
        await using var server = await InMemoryServer.StartAsync();

        var (text, isError) = await server.CallAsync("open", new()
        {
            ["file"] = this.file,
            ["spec_text"] = "meta:\n  id: pair\n  endian: le\nseq:\n  - id: left\n    type: u2\n  - id: right\n    type: missing_type\n",
        });

        Assert.False(isError, "a problem in the spec is in the answer, not a tool error");
        var lines = text.Split('\n');
        Assert.Matches(@"^error \d+:\d+: .*missing_type", lines[0]);
        var handle = lines.Single(line => line.StartsWith("handle ", StringComparison.Ordinal))["handle ".Length..];
        var (listing, listError) = await server.CallAsync("list", new() { ["handle"] = handle });
        Assert.False(listError);
        Assert.Contains("  left  u2  @0+2  = 1", listing);
        Assert.Matches(@"  right  \S+  ! SpecError: .*missing_type", listing);
    }

    [Fact]
    public async Task ListGetLocateAndHexAnswerThroughTheHandle()
    {
        await using var server = await InMemoryServer.StartAsync();
        var handle = await HandleOf(server, new() { ["file"] = this.file, ["spec_text"] = Ksy });

        var (listing, _) = await server.CallAsync("list", new() { ["handle"] = handle, ["path"] = "/tag", ["depth"] = 0 });
        var (value, _) = await server.CallAsync("get", new() { ["handle"] = handle, ["path"] = "tag" });
        var (located, _) = await server.CallAsync("locate", new() { ["handle"] = handle, ["offset"] = "0x5" });
        var (raw, _) = await server.CallAsync("hex", new() { ["handle"] = handle, ["offset"] = "0", ["length"] = 16 });

        Assert.Equal("tag  str  @4+3  = \"hi\"", listing);
        Assert.Equal("/tag  str  @4+3  = \"hi\"\nvalue: \"hi\"", value);
        Assert.Equal("/  pair  @0\n/tag  str  @4+3  = \"hi\"", located);
        Assert.Equal("00000000  01 00 02 00 68 69 00", raw);
    }

    [Fact]
    public async Task CloseReleasesTheHandle()
    {
        await using var server = await InMemoryServer.StartAsync();
        var handle = await HandleOf(server, new() { ["file"] = this.file, ["spec_text"] = Ksy });

        var (closed, closeError) = await server.CallAsync("close", new() { ["handle"] = handle });
        var (after, afterError) = await server.CallAsync("list", new() { ["handle"] = handle });

        Assert.False(closeError);
        Assert.Equal("closed t1", closed);
        Assert.True(afterError);
        Assert.Contains("is closed", after);
    }

    [Fact]
    public async Task ABadHandleIsAToolErrorSayingHowToGetOne()
    {
        await using var server = await InMemoryServer.StartAsync();

        var (text, isError) = await server.CallAsync("list", new() { ["handle"] = "t42" });

        Assert.True(isError);
        Assert.Contains("There is no tree 't42'", text);
        Assert.Contains("open", text);
    }

    [Fact]
    public async Task ABadPathOrArgumentIsAToolErrorSayingWhatIsAccepted()
    {
        await using var server = await InMemoryServer.StartAsync();
        var handle = await HandleOf(server, new() { ["file"] = this.file, ["spec_text"] = Ksy });

        var (path, pathError) = await server.CallAsync("get", new() { ["handle"] = handle, ["path"] = "lefft" });
        var (depth, depthError) = await server.CallAsync("list", new() { ["handle"] = handle, ["depth"] = 99 });
        var (offset, offsetError) = await server.CallAsync("hex", new() { ["handle"] = handle, ["offset"] = "soon" });

        Assert.True(pathError);
        Assert.Contains("members are left, right, tag", path);
        Assert.True(depthError);
        Assert.Contains("0 to 16", depth);
        Assert.True(offsetError);
        Assert.Contains("0x", offset);
    }

    [Fact]
    public async Task AFileThatIsNotThereAndASpecGivenTwiceAreToolErrors()
    {
        await using var server = await InMemoryServer.StartAsync();

        var (missing, missingError) = await server.CallAsync("open", new() { ["file"] = this.file + ".nope", ["spec_text"] = Ksy });
        var (twice, twiceError) = await server.CallAsync("open", new() { ["file"] = this.file, ["spec_text"] = Ksy, ["spec_file"] = "x.ksy" });

        Assert.True(missingError);
        Assert.Contains("nope", missing);
        Assert.True(twiceError);
        Assert.Contains("exactly one", twice);
    }

    [Fact]
    public async Task RootsRefuseFilesAndSpecsAndImportDirsOutsideThem()
    {
        var root = Path.Combine(this.folder.Path, "root");
        Directory.CreateDirectory(root);
        var inside = this.folder.Write("root/in.bin", [1, 0, 2, 0, 0]);
        var spec = this.folder.Write("outside.ksy", Ksy);
        await using var server = await InMemoryServer.StartAsync(new FileRoots([root]));

        var (outsideFile, fileError) = await server.CallAsync("open", new() { ["file"] = this.file, ["spec_text"] = Ksy });
        var (outsideSpec, specError) = await server.CallAsync("open", new() { ["file"] = inside, ["spec_file"] = spec });
        var (outsideDirs, dirsError) = await server.CallAsync("open", new() { ["file"] = inside, ["spec_text"] = Ksy, ["import_dirs"] = new[] { this.folder.Path } });
        var (allowed, allowedError) = await server.CallAsync("open", new() { ["file"] = inside, ["spec_text"] = Ksy });

        Assert.True(fileError);
        Assert.Contains("'file'", outsideFile);
        Assert.True(specError);
        Assert.Contains("'spec_file'", outsideSpec);
        Assert.True(dirsError);
        Assert.Contains("'import_dirs'", outsideDirs);
        Assert.False(allowedError, allowed);
    }

    [Fact]
    public async Task CallsOnSeveralHandlesAtOnceAllAnswer()
    {
        await using var server = await InMemoryServer.StartAsync();
        var first = await HandleOf(server, new() { ["file"] = this.file, ["spec_text"] = Ksy });
        var second = await HandleOf(server, new() { ["file"] = this.file, ["spec_text"] = Ksy });

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => server.CallAsync("list", new() { ["handle"] = i % 2 == 0 ? first : second, ["depth"] = 1 })));

        Assert.All(answers, answer => Assert.Equal("pair  @0\n  left  u2  @0+2  = 1\n  right  u2  @2+2  = 2\n  tag  str  @4+3  = \"hi\"", answer.Text));
    }
}
