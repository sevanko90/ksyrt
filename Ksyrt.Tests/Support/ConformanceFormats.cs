namespace Ksyrt.Tests.Support;

/// <summary>
/// The <c>.ksy</c> files vendored from Kaitai's test suite (<c>Conformance/formats</c>), copied
/// beside the test assembly by the build.
/// </summary>
public static class ConformanceFormats
{
    /// <summary>The folder holding them.</summary>
    public static string Folder { get; } = Path.Combine(AppContext.BaseDirectory, "Conformance", "formats");

    /// <summary>Every vendored spec, as a path relative to <see cref="Folder"/> with <c>/</c> separators, in ordinal order.</summary>
    public static IReadOnlyList<string> All { get; } = Directory
        .EnumerateFiles(Folder, "*.ksy", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(Folder, path).Replace('\\', '/'))
        .Order(StringComparer.Ordinal)
        .ToList();

    /// <summary><see cref="All"/> as theory data.</summary>
    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var name in All)
            {
                names.Add(name);
            }

            return names;
        }
    }

    /// <summary>The text of the spec at <paramref name="name"/>.</summary>
    public static string Read(string name) => File.ReadAllText(Path.Combine(Folder, name));
}
