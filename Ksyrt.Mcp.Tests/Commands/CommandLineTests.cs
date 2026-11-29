using Ksyrt.Mcp.Commands;
using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Listing;
using Ksyrt.Mcp.Sessions;
using Ksyrt.Mcp.Tests.Support;

namespace Ksyrt.Mcp.Tests.Commands;

public sealed class CommandLineTests : IDisposable
{
    private readonly TempFolder folder = new();

    public void Dispose() => this.folder.Dispose();

    private static async Task<(int Code, string Output, string Errors)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        var code = await CommandLine.RunAsync(args, output, errors);
        return (code, output.ToString(), errors.ToString());
    }

    private static string Png => Gallery.Sample("png");

    private static string PngSpec => Gallery.Spec("image/png.ksy");

    [Fact]
    public async Task ListGivesWhatTheListToolGives()
    {
        using var session = Session.Open("t1", new FileRoots([]), Png, PngSpec, null, null);

        var (code, output, errors) = await RunAsync("list", Png, PngSpec, "ihdr", "--depth", "1");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, errors);
        Assert.Equal(Queries.List(session, "ihdr", 1, 0, 50, CancellationToken.None) + "\n", output);
    }

    [Fact]
    public async Task ListTakesDepthSkipAndTake()
    {
        var (_, output, _) = await RunAsync("list", Png, PngSpec, "chunks", "--depth", "1", "--skip", "1", "--take", "1");

        Assert.StartsWith("chunks  chunk[]  @33  count 3  [1..1]\n  [1]  chunk  @67+599\n  ... 1 more", output);
    }

    [Fact]
    public async Task GetLocateAndHexAnswerAsTheirTools()
    {
        var get = await RunAsync("get", Png, PngSpec, "/magic", "--max-bytes", "4");
        var locate = await RunAsync("locate", Png, PngSpec, "0x10");
        var hex = await RunAsync("hex", Png, "8", "8");

        Assert.Equal("/magic  bytes  @0+8  = 89 50 4E 47 0D 0A 1A 0A\nvalue: 8 bytes\n00000000  89 50 4E 47\n... 4 more bytes: raise max_bytes (up to 4096) or use hex\n", get.Output);
        Assert.StartsWith("/  png  @0\n/ihdr  ihdr_chunk  @16+13\n/ihdr/width  u4  @16+4  = 16", locate.Output);
        Assert.Equal("00000008  00 00 00 0D 49 48 44 52\n", hex.Output);
    }

    [Fact]
    public async Task CheckSaysOkOrListsTheProblemsOneLineEach()
    {
        var good = await RunAsync("check", this.folder.Write("good.ksy", "meta:\n  id: good\n  endian: le\nseq:\n  - id: a\n    type: u1\n"));
        var bad = this.folder.Write("bad.ksy", "meta:\n  id: bad\nseq:\n  - id: a\n    type: nothing\n  - id: b\n    size: nope\n");
        var broken = await RunAsync("check", bad);

        Assert.Equal((0, "ok: no problems\n"), (good.Code, good.Output));
        Assert.Equal(0, broken.Code);
        var lines = broken.Output.TrimEnd('\n').Split('\n');
        Assert.True(lines.Length >= 2);
        Assert.All(lines, line => Assert.Matches(@"^(error|warning) \d+:\d+: ", line));
    }

    [Fact]
    public async Task ImportDirsAreWhereAbsoluteImportsAreFound()
    {
        var withoutDirs = await RunAsync("check", Gallery.Spec("archive/zip.ksy"));
        var withDirs = await RunAsync("check", Gallery.Spec("archive/zip.ksy"), "--import-dir", Gallery.Formats);

        Assert.Contains("/common/dos_datetime", withoutDirs.Output);
        Assert.DoesNotContain("/common/dos_datetime", withDirs.Output);
    }

    [Theory]
    [InlineData("frobnicate")]
    [InlineData("list", "only-one")]
    [InlineData("get", "a", "b")]
    [InlineData("locate", "a", "b")]
    [InlineData("hex", "a")]
    [InlineData("check")]
    [InlineData("check", "a", "b")]
    public async Task AUsageErrorIsOnStandardErrorWithExitCodeTwo(params string[] args)
    {
        var (code, output, errors) = await RunAsync(args);

        Assert.Equal(2, code);
        Assert.Equal(string.Empty, output);
        Assert.StartsWith("ksyrt-mcp: ", errors);
        Assert.Contains("usage:", errors);
    }

    [Theory]
    [InlineData("--depth")]
    [InlineData("--nope", "1")]
    [InlineData("--depth", "x")]
    public async Task AnOptionThatIsUnknownOrWithoutAValueIsAUsageError(params string[] options)
    {
        var (code, output, errors) = await RunAsync(["list", Png, PngSpec, .. options]);

        Assert.Equal(2, code);
        Assert.Equal(string.Empty, output);
        Assert.Contains("usage:", errors);
    }

    [Fact]
    public async Task AFileThatIsNotThereAndABadArgumentAreExitCodeTwoToo()
    {
        var missing = await RunAsync("list", Path.Combine(this.folder.Path, "no.bin"), PngSpec);
        var depth = await RunAsync("list", Png, PngSpec, "--depth", "99");

        Assert.Equal(2, missing.Code);
        Assert.Contains("no.bin", missing.Errors);
        Assert.Equal(2, depth.Code);
        Assert.Contains("0 to 16", depth.Errors);
    }

    [Fact]
    public async Task RootRestrictsTheFilesASubcommandMayRead()
    {
        var (code, _, errors) = await RunAsync("list", Png, PngSpec, "--root", this.folder.Path);

        Assert.Equal(2, code);
        Assert.Contains("outside", errors);
    }

    [Fact]
    public async Task HelpPrintsTheUsageOnStandardOutput()
    {
        var (code, output, errors) = await RunAsync("--help");

        Assert.Equal(0, code);
        Assert.Contains("ksyrt-mcp check <spec>", output);
        Assert.Equal(string.Empty, errors);
    }
}
