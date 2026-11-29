using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ksyrt.Dump;
using Ksyrt.Input;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Dump;

/// <summary>
/// Ksyrt's dump of each gallery sample agrees with the reference compiler's: the same members in the
/// same order with the same values, floats bit for bit. A difference that is not in
/// <c>Gallery/differences.txt</c> fails, and so does a listed one that is gone. A reference that
/// <c>ksdump</c> stopped in the middle of (it raises at its first error and prints nothing complete) is
/// met by Ksyrt reporting an error somewhere in its dump.
///
/// <para>The reference dumps need the compiler's GPL tools, which run only in the container of
/// <c>tools/gallery-reference</c>; until they are committed these tests are skipped, and the shape
/// <see cref="KsDump"/> writes is the one ksdump's documentation and source describe, not yet checked
/// against its output.</para>
/// </summary>
public class GalleryAgreementTests
{
    private static readonly Lazy<HashSet<string>> Listed = new(() => File
        .ReadAllLines(Path.Combine(GalleryFormats.Root, "differences.txt"))
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line[..line.IndexOf(": ", StringComparison.Ordinal)])
        .ToHashSet(StringComparer.Ordinal));

    [ReferencesTheory]
    [MemberData(nameof(GalleryFormats.SampleData), MemberType = typeof(GalleryFormats))]
    public void TheDump_AgreesWithTheReference_ExceptWhereListed(string format, string name)
    {
        var sample = GalleryFormats.Sample(format, name);
        Assert.True(File.Exists(sample.ReferencePath), $"{sample} has no reference dump: run tools/gallery-reference/make-references.sh.");
        var ours = DumpOf(sample);

        if (!JsonAgreement.TryParse(File.ReadAllBytes(sample.ReferencePath), out var reference))
        {
            Assert.Contains("<error>", Encoding.UTF8.GetString(ours), StringComparison.Ordinal);
            return;
        }

        using (reference)
        {
            using var dumped = JsonDocument.Parse(ours);
            var differences = JsonAgreement.Differences(reference.RootElement, dumped.RootElement);
            var unlisted = differences.Where(difference => !Listed.Value.Contains(KeyOf(sample, difference))).ToList();
            Assert.True(unlisted.Count == 0, string.Join(Environment.NewLine, unlisted));

            var found = differences.Select(difference => KeyOf(sample, difference)).ToHashSet(StringComparer.Ordinal);
            var gone = Listed.Value.Where(key => key.StartsWith(sample + " ", StringComparison.Ordinal) && !found.Contains(key)).ToList();
            Assert.True(gone.Count == 0, "Listed in differences.txt but no longer a difference: " + string.Join(", ", gone));
        }
    }

    [Fact]
    public void TheComparison_SeesEachKindOfDifference()
    {
        using var reference = JsonDocument.Parse("""{"a":1,"b":[1,2,3],"c":{"d":1.5,"e":"x"},"f":true,"g":18446744073709551615}""");
        using var same = JsonDocument.Parse("""{"a":1,"b":[1,2,3],"c":{"d":1.50,"e":"x"},"f":true,"g":18446744073709551615}""");
        using var different = JsonDocument.Parse("""{"a":2,"b":[1,2],"c":{"d":1.6,"e":"y"},"f":false,"g":1}""");
        using var reordered = JsonDocument.Parse("""{"b":[1,2,3],"a":1}""");

        Assert.Empty(JsonAgreement.Differences(reference.RootElement, same.RootElement));
        Assert.Equal(
            ["/a", "/b", "/c/d", "/c/e", "/f", "/g"],
            JsonAgreement.Differences(reference.RootElement, different.RootElement).Select(difference => difference[..difference.IndexOf(':', StringComparison.Ordinal)]));
        Assert.Single(JsonAgreement.Differences(reference.RootElement, reordered.RootElement));
    }

    [Fact]
    public void ADifferenceInAFloat_IsFoundToTheLastBit()
    {
        using var reference = JsonDocument.Parse("""{"x":0.1}""");
        using var ours = JsonDocument.Parse("""{"x":0.10000000000000002}""");

        Assert.Single(JsonAgreement.Differences(reference.RootElement, ours.RootElement));
    }

    /// <summary>The line of <c>differences.txt</c> that lists a difference: the sample and the path it is at.</summary>
    private static string KeyOf(GallerySample sample, string difference) => $"{sample} {difference[..difference.IndexOf(':', StringComparison.Ordinal)]}";

    private static byte[] DumpOf(GallerySample sample)
    {
        var spec = GalleryFormats.Load(sample.Format);
        using var tree = spec.Open(new MemoryInput(sample.ReadBytes()));
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            KsDump.Write(tree.Root, writer);
        }

        return buffer.ToArray();
    }
}
