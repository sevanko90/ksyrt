namespace Ksyrt.Mcp.Tests.Support;

/// <summary>The format gallery of the core's tests, copied beside this assembly.</summary>
public static class Gallery
{
    /// <summary>The gallery's folder.</summary>
    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "Gallery");

    /// <summary>The folder absolute imports (<c>/common/riff</c>) are found in.</summary>
    public static string Formats { get; } = Path.Combine(Root, "formats");

    /// <summary>Every spec of the gallery, imported ones included, in path order.</summary>
    public static IEnumerable<string> AllSpecs()
        => Directory.EnumerateFiles(Formats, "*.ksy", SearchOption.AllDirectories).Order(StringComparer.Ordinal);

    /// <summary>The spec <paramref name="relative"/> to the formats folder.</summary>
    public static string Spec(string relative) => Path.Combine(Formats, relative);

    /// <summary>The first sample of <paramref name="format"/>.</summary>
    public static string Sample(string format) => Directory.EnumerateFiles(Path.Combine(Root, "samples", format)).Order(StringComparer.Ordinal).First();

    /// <summary>The path of <paramref name="spec"/> as a theory's data.</summary>
    public static TheoryData<string> SpecData
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var spec in AllSpecs())
            {
                data.Add(Path.GetRelativePath(Formats, spec).Replace('\\', '/'));
            }

            return data;
        }
    }
}
