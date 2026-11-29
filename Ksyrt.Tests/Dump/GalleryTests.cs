using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ksyrt.Dump;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;
using Ksyrt.Types;

namespace Ksyrt.Tests.Dump;

/// <summary>The gallery's formats and samples, read by Ksyrt alone: they load, they check, and each sample dumps whole.</summary>
public class GalleryTests
{
    /// <summary>
    /// Whether a sample's dump may hold an error: the reference compiler stopped at one (it left an <c>.error.txt</c>), or
    /// <c>differences.txt</c> lists a place Ksyrt does not read. A sample is valid, so any other error is a bug in Ksyrt.
    /// </summary>
    private static bool MayHoldAnError(GallerySample sample)
        => File.Exists(sample.ReferencePath.Replace(".json", ".error.txt", StringComparison.Ordinal))
           || File.ReadLines(Path.Combine(GalleryFormats.Root, "differences.txt")).Any(line => line.StartsWith(sample + " ", StringComparison.Ordinal));

    [Fact]
    public void TheGalleryIsThere() => Assert.Equal(14, GalleryFormats.Samples.Count);

    [Theory]
    [MemberData(nameof(GalleryFormats.SampleData), MemberType = typeof(GalleryFormats))]
    public void TheSpec_LoadsClean_AndChecksWithoutAnError_ButForWhatIsNotSupported(string format, string name)
    {
        _ = name;
        var spec = GalleryFormats.Load(format);

        Assert.True(spec.Diagnostics.Count == 0, string.Join(Environment.NewLine, spec.Diagnostics));
        var errors = spec.Check().Where(found => found.Severity == SpecSeverity.Error && found.Problem != SpecProblem.UnsupportedFeature).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [Theory]
    [MemberData(nameof(GalleryFormats.SampleData), MemberType = typeof(GalleryFormats))]
    public void ASample_DumpsAsJson_WithNoErrorButTheKnownOnes(string format, string name)
    {
        var sample = GalleryFormats.Sample(format, name);
        var spec = GalleryFormats.Load(format);
        using var tree = spec.Open(new MemoryInput(sample.ReadBytes()));
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            KsDump.Write(tree.Root, writer);
        }

        var text = Encoding.UTF8.GetString(buffer.ToArray());
        using var parsed = JsonDocument.Parse(text);
        Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
        Assert.DoesNotContain("<pending>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<incomplete>", text, StringComparison.Ordinal);
        if (!MayHoldAnError(sample))
        {
            Assert.DoesNotContain("<error>", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(GalleryFormats.SampleData), MemberType = typeof(GalleryFormats))]
    public void ASampleOpenedAtItsStartInsideALargerInput_DumpsTheSame(string format, string name)
    {
        var sample = GalleryFormats.Sample(format, name);
        var spec = GalleryFormats.Load(format);
        var bytes = sample.ReadBytes();
        var padded = new byte[bytes.Length + 777];
        bytes.CopyTo(padded, 777);

        using var alone = spec.Open(new MemoryInput(bytes));
        using var inside = spec.Open(new MemoryInput(padded), at: 777);

        Assert.Equal(DumpOf(alone), DumpOf(inside));
    }

    private static string DumpOf(KsTree tree)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            KsDump.Write(tree.Root, writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
