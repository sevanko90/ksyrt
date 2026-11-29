using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ksyrt.Mcp.Commands;
using Ksyrt.Mcp.Tests.Support;

namespace Ksyrt.Mcp.Tests.Published;

/// <summary>
/// The trimmed, single-file binary itself, which no other test exercises: set <c>KSYRT_MCP_EXE</c> to a
/// <c>dotnet publish</c> output to run these. They hold it to the in-process answer, so anything the trimmer removed
/// that the program needed - the YAML loader, imports, the code pages, the SDK's JSON - shows as a difference or a crash.
/// </summary>
public class PublishedBinaryTests
{
    private static string Png => Gallery.Sample("png");

    private static string PngSpec => Gallery.Spec("image/png.ksy");

    private static async Task<(int Code, string Output, string Errors)> InProcessAsync(params string[] args)
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        var code = await CommandLine.RunAsync(args, output, errors);
        return (code, output.ToString(), errors.ToString());
    }

    private static Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(PublishedFactAttribute.Executable!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start)!;
    }

    private static async Task<(int Code, string Output, string Errors)> PublishedAsync(params string[] args)
    {
        using var process = Start(args);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output, await errors);
    }

    private static async Task AgreeAsync(params string[] args)
    {
        var expected = await InProcessAsync(args);
        var published = await PublishedAsync(args);

        Assert.Equal(expected, published);
    }

    [PublishedFact]
    public async Task ListGetLocateAndHexAgreeWithTheInProcessAnswersOverPng()
    {
        await AgreeAsync("list", Png, PngSpec, "--depth", "3");
        await AgreeAsync("list", Png, PngSpec, "chunks", "--skip", "1", "--take", "1");
        await AgreeAsync("get", Png, PngSpec, "ihdr.color_type");
        await AgreeAsync("get", Png, PngSpec, "magic", "--max-bytes", "5");
        await AgreeAsync("locate", Png, PngSpec, "0x18");
        await AgreeAsync("hex", Png, "0", "70");
    }

    [PublishedFact]
    public async Task ASubcommandOverAFormatWithImportsAgreesToo()
    {
        var zip = Gallery.Sample("zip");
        var spec = Gallery.Spec("archive/zip.ksy");

        await AgreeAsync("list", zip, spec, "--import-dir", Gallery.Formats, "--depth", "2");
        await AgreeAsync("check", spec, "--import-dir", Gallery.Formats);
    }

    [PublishedFact]
    public async Task UsageErrorsKeepTheirExitCodeAndStreams()
    {
        var (code, output, errors) = await PublishedAsync("list", "only-one");

        Assert.Equal(2, code);
        Assert.Equal(string.Empty, output);
        Assert.Contains("usage:", errors);
    }

    [PublishedTheory]
    [MemberData(nameof(GallerySpecs))]
    public async Task CheckOfEveryGallerySpecAgreesWithTheInProcessCheck(string spec)
    {
        // The YAML loader, the imports and Check, all under trimming.
        var path = Gallery.Spec(spec);

        var expected = await InProcessAsync("check", path, "--import-dir", Gallery.Formats);
        var published = await PublishedAsync("check", path, "--import-dir", Gallery.Formats);

        Assert.Equal(0, published.Code);
        Assert.Equal(expected, published);
    }

    public static TheoryData<string> GallerySpecs => Gallery.SpecData;

    [PublishedFact]
    public async Task AStringInALegacyEncodingIsReadUnderTrimmingAndInvariantGlobalization()
    {
        using var folder = new TempFolder();
        var spec = folder.Write("legacy.ksy", """
            meta:
              id: legacy
            seq:
              - id: dos
                type: str
                size: 4
                encoding: IBM437
              - id: japanese
                type: str
                size: 4
                encoding: SJIS
              - id: windows
                type: str
                size: 2
                encoding: windows-1252
            """);
        var file = folder.Write("legacy.bin", [0x80, 0x81, 0x82, 0x83, 0x93, 0xFA, 0x96, 0x7B, 0x80, 0xE9]);

        var (code, output, errors) = await PublishedAsync("list", file, spec);

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, errors);
        Assert.Contains("= \"Çüéâ\"", output);
        Assert.Contains("= \"日本\"", output);
        Assert.Contains("= \"€é\"", output);
    }

    [PublishedFact]
    public async Task OneMcpSessionOverStdioInitialisesListsOpensListsGetsAndCloses()
    {
        using var process = Start();
        var lines = new LineReader(process.StandardOutput);

        var initialised = await Exchange(process, lines, 1, "initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "published-test", version = "1" } });
        Assert.Equal("ksyrt-mcp", initialised.GetProperty("serverInfo").GetProperty("name").GetString());
        await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await process.StandardInput.FlushAsync();

        var tools = await Exchange(process, lines, 2, "tools/list", new { });
        Assert.Equal(
            ["close", "get", "hex", "list", "locate", "open"],
            tools.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));

        var opened = await Call(process, lines, 3, "open", new { file = Png, spec_file = PngSpec });
        Assert.Contains("handle t1\npng  @0\n  magic  bytes  @0+8  = 89 50 4E 47 0D 0A 1A 0A", opened);

        var listed = await Call(process, lines, 4, "list", new { handle = "t1", path = "ihdr", depth = 1 });
        Assert.StartsWith("ihdr  ihdr_chunk  @16+13\n  width  u4  @16+4  = 16", listed);

        var got = await Call(process, lines, 5, "get", new { handle = "t1", path = "/ihdr/color_type" });
        Assert.StartsWith("/ihdr/color_type  enum color_type  @25+1  = 2 (truecolor)", got);

        var closed = await Call(process, lines, 6, "close", new { handle = "t1" });
        Assert.Equal("closed t1", closed);

        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, process.ExitCode);
    }

    private static async Task<string> Call(Process process, LineReader lines, int id, string tool, object arguments)
    {
        var result = await Exchange(process, lines, id, "tools/call", new { name = tool, arguments });
        Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), result.ToString());
        return result.GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    private static async Task<JsonElement> Exchange(Process process, LineReader lines, int id, string method, object parameters)
    {
        var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
        await process.StandardInput.WriteLineAsync(request);
        await process.StandardInput.FlushAsync();

        // Standard output is the protocol's alone: every line is a JSON-RPC message, and the one with this id is the answer.
        while (true)
        {
            var line = await lines.ReadAsync(TimeSpan.FromSeconds(30));
            using var message = JsonDocument.Parse(line);
            if (message.RootElement.TryGetProperty("id", out var answered) && answered.ValueKind == JsonValueKind.Number && answered.GetInt32() == id)
            {
                Assert.False(message.RootElement.TryGetProperty("error", out var error), error.ToString());
                return message.RootElement.GetProperty("result").Clone();
            }
        }
    }

    /// <summary>Reads lines from a stream, giving up on a silent server rather than hanging the run.</summary>
    private sealed class LineReader(StreamReader reader)
    {
        public async Task<string> ReadAsync(TimeSpan limit)
        {
            using var timeout = new CancellationTokenSource(limit);
            return await reader.ReadLineAsync(timeout.Token) ?? throw new InvalidOperationException("The server closed its output.");
        }
    }
}
