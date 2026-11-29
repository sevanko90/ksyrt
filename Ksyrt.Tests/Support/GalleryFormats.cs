using Ksyrt.Specs;
using Ksyrt.Storage;

namespace Ksyrt.Tests.Support;

/// <summary>One sample file of the gallery: a format, and a file of that format.</summary>
/// <param name="Format">The format's name, as its folder under <c>Gallery/samples</c>.</param>
/// <param name="Name">The file's name.</param>
public sealed record GallerySample(string Format, string Name)
{
    /// <summary>Where the file is, beside the test assembly.</summary>
    public string Path => System.IO.Path.Combine(GalleryFormats.Root, "samples", this.Format, this.Name);

    /// <summary>Where the reference compiler's dump of the file is, if one has been made.</summary>
    public string ReferencePath => System.IO.Path.Combine(GalleryFormats.Root, "reference", this.Format, this.Name + ".json");

    /// <summary>The file's bytes.</summary>
    public byte[] ReadBytes() => File.ReadAllBytes(this.Path);

    /// <summary>The format and file, as one name for a test case.</summary>
    public override string ToString() => $"{this.Format}/{this.Name}";
}

/// <summary>
/// The format gallery (<c>Gallery</c>, see its README): formats from Kaitai's format library, a
/// few sample files of each, and the reference compiler's dump of every sample.
/// </summary>
public static class GalleryFormats
{
    /// <summary>Each format's spec, relative to <c>Gallery/formats</c>.</summary>
    public static IReadOnlyDictionary<string, string> Specs { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["avi"] = "media/avi.ksy",
        ["bmp"] = "image/bmp.ksy",
        ["elf"] = "executable/elf.ksy",
        ["gif"] = "image/gif.ksy",
        ["gzip"] = "archive/gzip.ksy",
        ["ico"] = "image/ico.ksy",
        ["mach_o"] = "executable/mach_o.ksy",
        ["microsoft_pe"] = "executable/microsoft_pe.ksy",
        ["ogg"] = "media/ogg.ksy",
        ["png"] = "image/png.ksy",
        ["quicktime_mov"] = "media/quicktime_mov.ksy",
        ["sqlite3"] = "database/sqlite3.ksy",
        ["wav"] = "media/wav.ksy",
        ["zip"] = "archive/zip.ksy",
    };

    /// <summary>The folder of the gallery beside the test assembly.</summary>
    public static string Root { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "Gallery");

    /// <summary>Every sample of every format, in name order.</summary>
    public static IReadOnlyList<GallerySample> Samples { get; } = Specs.Keys
        .Order(StringComparer.Ordinal)
        .SelectMany(format => Directory.EnumerateFiles(System.IO.Path.Combine(Root, "samples", format))
            .Select(file => new GallerySample(format, System.IO.Path.GetFileName(file))))
        .ToList();

    /// <summary>The samples as theory data.</summary>
    public static TheoryData<string, string> SampleData
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var sample in Samples)
            {
                data.Add(sample.Format, sample.Name);
            }

            return data;
        }
    }

    /// <summary>The spec of <paramref name="format"/>, loaded with the gallery's formats as the place absolute imports are found.</summary>
    /// <param name="format">A name from <see cref="Specs"/>.</param>
    public static KsySpec Load(string format)
    {
        var folder = System.IO.Path.Combine(Root, "formats");
        var path = System.IO.Path.Combine(folder, Specs[format]);
        return KsySpec.Load(File.ReadAllText(path), new SpecOptions { ImportResolver = new DirectoryImportResolver(System.IO.Path.GetDirectoryName(path)!, folder) });
    }

    /// <summary>The sample <paramref name="name"/> of <paramref name="format"/>.</summary>
    public static GallerySample Sample(string format, string name) => new(format, name);
}
