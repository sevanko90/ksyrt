using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Sessions;
using Ksyrt.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace Ksyrt.Mcp.Commands;

/// <summary>The MCP server as a host: the tools, the table of open trees and the log, wired by hand.</summary>
internal static class ServerHost
{
    /// <summary>What the server tells a client about itself, for the model that reads it.</summary>
    private const string Instructions = "Reads binary files with Kaitai Struct (.ksy) specs. open a file with a spec to get a handle, then list, get, locate and hex through it; close it when done. To explore an unknown format, write a spec as spec_text, open it, read what fails on its nodes, and open again with a better one.";

    /// <summary>
    /// Builds the server. Logging goes to standard error, because standard output is the protocol's channel; the
    /// trees are closed when the host is disposed. The tools are registered by type and the arguments are
    /// written by the source-generated <see cref="ToolJson"/>: nothing is found by scanning the assembly.
    /// </summary>
    /// <param name="roots">Where files may be read from.</param>
    /// <param name="transport">Adds the transport: standard input and output for the program, a pair of streams for a test.</param>
    public static IHost Build(FileRoots roots, Action<IMcpServerBuilder> transport)
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Services.AddSingleton(roots);
        builder.Services.AddSingleton<SessionTable>();
        var server = builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation { Name = "ksyrt-mcp", Version = Version };
                options.ServerInstructions = Instructions;
            })
            .WithTools<KsyrtTools>(ToolJson.Default.Options);
        transport(server);
        return builder.Build();
    }

    /// <summary>The server's version, which is the core's.</summary>
    public static string Version { get; } = typeof(ServerHost).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
