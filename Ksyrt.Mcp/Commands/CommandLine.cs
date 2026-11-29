using System.Globalization;
using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Listing;
using Ksyrt.Mcp.Sessions;
using Ksyrt.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Commands;

/// <summary>
/// The command line. With no subcommand it runs the stdio server; a subcommand runs one query and exits,
/// for an agent with a shell and no MCP client, and for the smoke tests. The answers are the tools' own:
/// the same rendering, budgets and caps. Output goes to standard output, a usage error to standard error with exit code 2.
/// </summary>
internal static class CommandLine
{
    private const int UsageError = 2;

    private const string Usage = """
        usage:
          ksyrt-mcp [--root <dir>]...                 run the MCP server on standard input and output
          ksyrt-mcp list <file> <spec> [path] [--depth n] [--skip n] [--take n]
          ksyrt-mcp get <file> <spec> <path> [--max-bytes n]
          ksyrt-mcp locate <file> <spec> <offset>
          ksyrt-mcp hex <file> <offset> [length]
          ksyrt-mcp check <spec>
        options for every subcommand: --import-dir <dir> (repeatable: where imports are looked for after the spec's folder),
        --root <dir> (repeatable: files must lie under one). Offsets are decimal or 0x and hexadecimal.
        """;

    /// <summary>Runs the program's command line and returns its exit code.</summary>
    /// <param name="args">The program's arguments.</param>
    /// <param name="output">Where answers go.</param>
    /// <param name="errors">Where usage errors and the server's notices go.</param>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter errors)
    {
        try
        {
            var parsed = Arguments.Parse(args);
            if (parsed.Positional.Count == 0 && !parsed.AskedForHelp)
            {
                return await RunServerAsync(parsed, errors);
            }

            if (parsed.AskedForHelp)
            {
                output.Write(Usage + "\n");
                return 0;
            }

            var answer = Answer(parsed);
            output.Write(answer + "\n");
            return 0;
        }
        catch (McpException e)
        {
            errors.Write($"ksyrt-mcp: {e.Message}\n{(e is UsageException ? Usage + "\n" : string.Empty)}");
            return UsageError;
        }
    }

    private static async Task<int> RunServerAsync(Arguments parsed, TextWriter errors)
    {
        var roots = new FileRoots(parsed.Roots);
        if (!roots.IsRestricted)
        {
            errors.Write("ksyrt-mcp: no --root given, so any file this process can read may be opened.\n");
        }

        using var host = ServerHost.Build(roots, server => server.WithStdioServerTransport());
        await host.RunAsync();
        return 0;
    }

    private static string Answer(Arguments parsed)
    {
        var roots = new FileRoots(parsed.Roots);
        var words = parsed.Positional;
        var none = CancellationToken.None;
        switch (words[0])
        {
            case "check":
                Expect(parsed, 2, 2, "check <spec>");
                var loaded = SpecLoader.Load(roots, words[1], null, parsed.ImportDirs);
                var problems = Queries.Problems(loaded.Problems).ToList();
                return problems.Count == 0 ? "ok: no problems" : string.Join('\n', problems);
            case "hex":
                Expect(parsed, 3, 4, "hex <file> <offset> [length]");
                using (var input = OpenInput(roots, words[1]))
                {
                    return Queries.Hex(input, words[2], words.Count > 3 ? Number(words[3], "length") : 256);
                }

            case "list":
                Expect(parsed, 3, 4, "list <file> <spec> [path]");
                using (var session = Open(roots, parsed))
                {
                    return Queries.List(session, words.Count > 3 ? words[3] : null, (int)parsed.Integer("depth", 1), parsed.Integer("skip", 0), (int)parsed.Integer("take", Limits.DefaultTake), none);
                }

            case "get":
                Expect(parsed, 4, 4, "get <file> <spec> <path>");
                using (var session = Open(roots, parsed))
                {
                    return Queries.Get(session, words[3], (int)parsed.Integer("max-bytes", Limits.MaxBytes), none);
                }

            case "locate":
                Expect(parsed, 4, 4, "locate <file> <spec> <offset>");
                using (var session = Open(roots, parsed))
                {
                    return Queries.Locate(session, words[3], none);
                }

            default:
                throw new UsageException($"unknown subcommand '{words[0]}'");
        }
    }

    private static Session Open(FileRoots roots, Arguments parsed)
        => Session.Open("t1", roots, parsed.Positional[1], parsed.Positional[2], null, parsed.ImportDirs);

    private static MappedInputSource OpenInput(FileRoots roots, string file)
    {
        var path = roots.Allow(file, "file");
        try
        {
            return new MappedInputSource(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new McpException($"Cannot open '{file}': {e.Message}");
        }
    }

    private static void Expect(Arguments parsed, int least, int most, string form)
    {
        if (parsed.Positional.Count < least || parsed.Positional.Count > most)
        {
            throw new UsageException($"{parsed.Positional[0]} takes: {form}");
        }
    }

    private static int Number(string text, string name)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : throw new UsageException($"{name} must be a whole number, not '{text}'");

    /// <summary>A mistake in how the program was called, which is answered with the usage.</summary>
    private sealed class UsageException(string message) : McpException(message);

    /// <summary>The command line taken apart: words, and the options that start with <c>--</c>.</summary>
    private sealed class Arguments
    {
        private readonly Dictionary<string, string> numbers = new(StringComparer.Ordinal);

        public List<string> Positional { get; } = [];

        public List<string> Roots { get; } = [];

        public List<string> ImportDirs { get; } = [];

        public bool AskedForHelp { get; private set; }

        public static Arguments Parse(string[] args)
        {
            var parsed = new Arguments();
            for (var i = 0; i < args.Length; i++)
            {
                var word = args[i];
                if (word is "-h" or "--help")
                {
                    parsed.AskedForHelp = true;
                }
                else if (!word.StartsWith("--", StringComparison.Ordinal))
                {
                    parsed.Positional.Add(word);
                }
                else if (word is "--root" or "--import-dir" or "--depth" or "--skip" or "--take" or "--max-bytes")
                {
                    if (++i >= args.Length)
                    {
                        throw new UsageException($"{word} needs a value");
                    }

                    parsed.Take(word[2..], args[i]);
                }
                else
                {
                    throw new UsageException($"unknown option '{word}'");
                }
            }

            return parsed;
        }

        public long Integer(string name, long fallback)
        {
            if (!this.numbers.TryGetValue(name, out var text))
            {
                return fallback;
            }

            return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : throw new UsageException($"--{name} must be a whole number, not '{text}'");
        }

        private void Take(string name, string text)
        {
            switch (name)
            {
                case "root":
                    this.Roots.Add(text);
                    break;
                case "import-dir":
                    this.ImportDirs.Add(text);
                    break;
                default:
                    this.numbers[name] = text;
                    break;
            }
        }
    }
}
