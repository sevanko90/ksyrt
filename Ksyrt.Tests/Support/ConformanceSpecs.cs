namespace Ksyrt.Tests.Support;

/// <summary>
/// A folder of <c>.ksy</c> files vendored from Kaitai's test suite (<c>Conformance</c>, see its
/// README), copied beside the test assembly by the build.
/// </summary>
public sealed class ConformanceSpecs
{
    private ConformanceSpecs(string folderName)
    {
        this.Folder = Path.Combine(AppContext.BaseDirectory, "Conformance", folderName);
        this.All = Directory
            .EnumerateFiles(this.Folder, "*.ksy", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(this.Folder, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The suite's specs, one per language feature (<c>formats/</c>).</summary>
    public static ConformanceSpecs Formats { get; } = new("formats");

    /// <summary>The suite's deliberately broken specs (<c>formats_err/</c>).</summary>
    public static ConformanceSpecs Errors { get; } = new("formats_err");

    /// <summary><see cref="Formats"/> as theory data.</summary>
    public static TheoryData<string> FormatNames => Formats.Names();

    /// <summary><see cref="Errors"/> as theory data.</summary>
    public static TheoryData<string> ErrorNames => Errors.Names();

    /// <summary>The folder holding them.</summary>
    public string Folder { get; }

    /// <summary>Every spec, as a path relative to <see cref="Folder"/> with <c>/</c> separators, in ordinal order.</summary>
    public IReadOnlyList<string> All { get; }

    /// <summary>The text of the spec at <paramref name="name"/>.</summary>
    public string Read(string name) => File.ReadAllText(Path.Combine(this.Folder, name));

    private TheoryData<string> Names()
    {
        var names = new TheoryData<string>();
        foreach (var name in this.All)
        {
            names.Add(name);
        }

        return names;
    }
}
