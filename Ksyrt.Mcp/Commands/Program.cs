using System.Text;

namespace Ksyrt.Mcp.Commands;

/// <summary>The program's entry point.</summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // UTF-8 without a byte-order mark on both streams, whatever the console's code page: strings from a file may be any text.
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        using var errors = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true };
        return await CommandLine.RunAsync(args, output, errors);
    }
}
