namespace Ksyrt.Mcp.Tests.Support;

/// <summary>A folder of files for one test, deleted with it.</summary>
public sealed class TempFolder : IDisposable
{
    /// <summary>Makes an empty folder under the system's temporary one.</summary>
    public TempFolder()
    {
        this.Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ksyrt-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.Path);
    }

    /// <summary>The folder's full path, as the system spells it.</summary>
    public string Path { get; }

    /// <summary>Writes a file called <paramref name="name"/> and returns its path.</summary>
    public string Write(string name, byte[] bytes)
    {
        var path = System.IO.Path.Combine(this.Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Writes a text file called <paramref name="name"/> and returns its path.</summary>
    public string Write(string name, string text) => this.Write(name, System.Text.Encoding.UTF8.GetBytes(text));

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            Directory.Delete(this.Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
