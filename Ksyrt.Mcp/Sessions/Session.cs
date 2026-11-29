using Ksyrt.Mcp.Files;
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Tree;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Sessions;

/// <summary>
/// One opened file with its spec: the mapped input and the tree over it, both of which the session
/// opened and so disposes - the tree first, then the input (the ownership table in the plan). What a
/// call works out is kept in the tree's memos for the next call, which is what a resident server is for.
/// </summary>
internal sealed class Session : IDisposable
{
    private Session(string name, string file, LoadedSpec loaded, MappedInputSource input, KsTree tree)
    {
        this.Name = name;
        this.File = file;
        this.Problems = loaded.Problems;
        this.Input = input;
        this.Tree = tree;
    }

    /// <summary>What the client calls it: <c>t1</c>, <c>t2</c> and so on.</summary>
    public string Name { get; }

    /// <summary>The path of the file that was opened, as resolved.</summary>
    public string File { get; }

    /// <summary>What is wrong with the spec, from the load and from <c>Check</c>.</summary>
    public IReadOnlyList<SpecDiagnostic> Problems { get; }

    /// <summary>The mapped file.</summary>
    public MappedInputSource Input { get; }

    /// <summary>The spec opened over <see cref="Input"/>.</summary>
    public KsTree Tree { get; }

    /// <summary>One call at a time on a tree: closing it while another call reads it is the race the server owns.</summary>
    public SemaphoreSlim Gate { get; } = new(1);

    /// <summary>When the session was last used, from the table's clock; the least recent is closed first.</summary>
    public long LastUsed { get; set; }

    /// <summary>Whether the session has been disposed; checked under <see cref="Gate"/>.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Maps <paramref name="file"/>, loads the spec and opens the tree. Reads no attribute.</summary>
    /// <param name="name">The session's name.</param>
    /// <param name="roots">Where files may be read from.</param>
    /// <param name="file">The file to read.</param>
    /// <param name="specFile">A path to a <c>.ksy</c> file, or null when the spec is text.</param>
    /// <param name="specText">The spec's YAML, or null when it is a file.</param>
    /// <param name="importDirs">More folders to find imports in; null for none.</param>
    /// <exception cref="McpException">A path is outside the roots, or the file or spec file cannot be read, or the spec is not given exactly once.</exception>
    public static Session Open(string name, FileRoots roots, string file, string? specFile, string? specText, IReadOnlyList<string>? importDirs)
    {
        var path = roots.Allow(file, "file");
        var loaded = SpecLoader.Load(roots, specFile, specText, importDirs);
        MappedInputSource input;
        try
        {
            input = new MappedInputSource(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new McpException($"Cannot open '{file}': {e.Message}");
        }

        return new Session(name, path, loaded, input, loaded.Spec.Open(input));
    }

    /// <summary>Disposes the tree, then the input it read.</summary>
    public void Dispose()
    {
        this.IsClosed = true;
        this.Tree.Dispose();
        this.Input.Dispose();
    }
}
