using System.IO.Pipelines;
using Ksyrt.Mcp.Commands;
using Ksyrt.Mcp.Files;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Ksyrt.Mcp.Tests.Support;

/// <summary>The server and an SDK client joined by a pair of pipes, in this process: every call crosses the protocol.</summary>
internal sealed class InMemoryServer : IAsyncDisposable
{
    private readonly IHost host;

    private InMemoryServer(IHost host, McpClient client)
    {
        this.host = host;
        this.Client = client;
    }

    /// <summary>The client, connected and initialised.</summary>
    public McpClient Client { get; }

    /// <summary>Starts the server over <paramref name="roots"/> and connects a client to it.</summary>
    public static async Task<InMemoryServer> StartAsync(FileRoots? roots = null)
    {
        var toServer = new Pipe();
        var fromServer = new Pipe();
        var host = ServerHost.Build(roots ?? new FileRoots([]), server => server.WithStreamServerTransport(toServer.Reader.AsStream(), fromServer.Writer.AsStream()));
        await host.StartAsync();
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), fromServer.Reader.AsStream()));
        return new InMemoryServer(host, client);
    }

    /// <summary>Calls <paramref name="tool"/> and returns its text, and whether the server said it was an error.</summary>
    public async Task<(string Text, bool IsError)> CallAsync(string tool, Dictionary<string, object?> arguments)
    {
        var result = await this.Client.CallToolAsync(tool, arguments);
        var blocks = result.Content.OfType<TextContentBlock>().ToList();
        Assert.Single(blocks);
        return (blocks[0].Text, result.IsError ?? false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await this.Client.DisposeAsync();
        await this.host.StopAsync();
        this.host.Dispose();
    }
}
