using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Sessions;

namespace Ksyrt.Mcp.Tests.Support;

/// <summary>A spec written in a test, opened over bytes written to a file: a session, and the file's folder with it.</summary>
internal sealed class OpenedFormat : IDisposable
{
    private readonly TempFolder folder = new();

    /// <summary>Writes <paramref name="bytes"/> to a file and opens <paramref name="ksy"/> over it.</summary>
    public OpenedFormat(string ksy, params byte[] bytes)
    {
        this.File = this.folder.Write("data.bin", bytes);
        this.Session = Session.Open("t1", new FileRoots([]), this.File, null, ksy, null);
    }

    /// <summary>The file's path.</summary>
    public string File { get; }

    /// <summary>The session over it.</summary>
    public Session Session { get; }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.Session.Dispose();
        this.folder.Dispose();
    }
}
