using System.ComponentModel;
using Ksyrt.Mcp.Listing;
using Ksyrt.Mcp.Sessions;
using ModelContextProtocol.Server;

namespace Ksyrt.Mcp.Tools;

/// <summary>
/// The server's tools: thin, each one checks its arguments and asks a session. A bad handle, path or
/// argument is a tool error (<c>McpException</c>); nothing about the file or the spec is - it is in the
/// answer, on the node it belongs to. Every answer is one block of text, a line a node.
/// </summary>
[McpServerToolType]
internal sealed class KsyrtTools(SessionTable sessions)
{
    private const string NodeLines = "One line a node, two spaces between fields, indented two spaces a level: name, type, @offset+length (@offset.bit+bits b for a bit field), then = value. A node with no value says absent (a false if), pending (this call's budget ran out: ask for that node by itself), incomplete (bytes past the end), or ! Code: message (an error on that node only).";

    /// <summary>Opens a file with a spec and returns a handle.</summary>
    [McpServerTool(Name = "open", ReadOnly = true, Idempotent = true)]
    [Description("Opens a binary file with a Kaitai Struct (.ksy) spec and returns a handle, the spec's problems, and the top of the structure. Give the spec as spec_file (a path) or spec_text (the YAML itself): to explore an unknown format, write a spec, open it, read what fails, fix it and open again. The spec's problems come first, one line each with line:column; a spec with errors still opens, and its broken attributes fail on their own nodes. " + NodeLines)]
    public async Task<string> Open(
        [Description("Path of the file to read.")] string file,
        [Description("Path of the .ksy file. Give this or spec_text.")] string? spec_file = null,
        [Description("The .ksy spec as YAML text. Give this or spec_file.")] string? spec_text = null,
        [Description("More folders to look for imports in, after the spec file's own folder.")] string[]? import_dirs = null,
        CancellationToken stopping = default)
    {
        var session = await Task.Run(() => sessions.OpenAsync(file, spec_file, spec_text, import_dirs), CancellationToken.None);
        return await sessions.RunAsync(session.Name, opened => Queries.Open(opened, stopping), stopping);
    }

    /// <summary>Lists a node and what is under it.</summary>
    [McpServerTool(Name = "list", ReadOnly = true, Idempotent = true)]
    [Description("Lists a node and its children to a depth. path is header.entries[3].name or /header/entries/3/name (a path a listing printed works as is); empty is the root. An array's elements are windowed by skip and take (the window applies to the array at path; arrays deeper down show their first take elements and say how many more there are). " + NodeLines)]
    public Task<string> List(
        [Description("A handle from open.")] string handle,
        [Description("The node to list; the root when empty.")] string? path = null,
        [Description("How many levels under the node to list, 0 to 16.")] int depth = 1,
        [Description("For an array: the first element to show.")] long skip = 0,
        [Description("How many elements of an array to show, 1 to 1000.")] int take = Limits.DefaultTake,
        CancellationToken stopping = default)
        => sessions.RunAsync(handle, session => Queries.List(session, path, depth, skip, take, stopping), stopping);

    /// <summary>Shows one node in full.</summary>
    [McpServerTool(Name = "get", ReadOnly = true, Idempotent = true)]
    [Description("Shows one node in full: its line, its doc from the spec, its value unshortened (a string whole; bytes as hex pairs, 32 a row with the offset, up to max_bytes), its error with the cause, and for a processed attribute the raw bytes it was decoded from.")]
    public Task<string> Get(
        [Description("A handle from open.")] string handle,
        [Description("The node: header.entries[3].name or /header/entries/3/name.")] string path,
        [Description("The most bytes of a bytes value to show, 1 to 4096.")] int max_bytes = Limits.MaxBytes,
        CancellationToken stopping = default)
        => sessions.RunAsync(handle, session => Queries.Get(session, path, max_bytes, stopping), stopping);

    /// <summary>Finds the nodes holding a byte.</summary>
    [McpServerTool(Name = "locate", ReadOnly = true, Idempotent = true)]
    [Description("Finds which nodes hold the byte at an offset: the path from the root down, outermost first, one line each.")]
    public Task<string> Locate(
        [Description("A handle from open.")] string handle,
        [Description("The byte's offset from the start of the file, as text: decimal (4096) or hexadecimal (0x1000).")] string offset,
        CancellationToken stopping = default)
        => sessions.RunAsync(handle, session => Queries.Locate(session, offset, stopping), stopping);

    /// <summary>Shows raw bytes.</summary>
    [McpServerTool(Name = "hex", ReadOnly = true, Idempotent = true)]
    [Description("Shows raw bytes of the file, 16 a row with the offset, for what the spec does not cover.")]
    public Task<string> Hex(
        [Description("A handle from open.")] string handle,
        [Description("The first byte's offset, as text: decimal (4096) or hexadecimal (0x1000).")] string offset,
        [Description("How many bytes, 1 to 4096.")] int length = 256,
        CancellationToken stopping = default)
        => sessions.RunAsync(handle, session => Queries.Hex(session.Tree.Input, offset, length), stopping);

    /// <summary>Closes a tree.</summary>
    [McpServerTool(Name = "close", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("Closes a handle and releases its file. The server keeps at most 16 open and closes the least recently used when another is opened.")]
    public async Task<string> Close([Description("A handle from open.")] string handle)
        => await sessions.CloseAsync(handle) ? $"closed {handle}" : $"{handle} was already closed";
}
