using Ksyrt.Specs;

namespace Ksyrt.Tests.Conformance;

/// <summary>One assertion of a case: an expression and either the expression it equals or the error evaluating it ends in.</summary>
/// <param name="Actual">The expression, evaluated in the top-level type.</param>
/// <param name="Expected">The expression it must equal; null when <paramref name="Exception"/> is given.</param>
/// <param name="Exception">The name of the error evaluating <paramref name="Actual"/> must end in; null when <paramref name="Expected"/> is given.</param>
public sealed record KstAssert(string Actual, string? Expected, string? Exception);

/// <summary>
/// One case of the suite's language-neutral expectations (<c>spec/ks/*.kst</c>): which spec, which
/// input, and either the assertions that must hold of what is read (<see cref="Asserts"/>: an
/// <c>actual</c> expression, evaluated in the top-level type, against an <c>expected</c> one) or
/// the error reading it must end in (<see cref="Exception"/>).
/// </summary>
/// <param name="Id">The case's id, which is also the name of its <c>.ksy</c>.</param>
/// <param name="Data">The name of the input file under <c>src/</c>.</param>
/// <param name="Asserts">The assertions, as (actual, expected) expression text.</param>
/// <param name="Exception">The name of the error expected, without the type argument the runtimes append; null when none is.</param>
/// <param name="Imports">The specs the case imports; empty for most.</param>
public sealed record KstCase(string Id, string Data, IReadOnlyList<KstAssert> Asserts, string? Exception, IReadOnlyList<string> Imports)
{
    private static readonly Lazy<IReadOnlyList<string>> AllIds = new(() => Directory
        .EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Conformance", "spec", "ks"), "*.kst")
        .Select(path => Path.GetFileNameWithoutExtension(path))
        .Order(StringComparer.Ordinal)
        .ToList());

    /// <summary>Every case id, in ordinal order.</summary>
    public static IReadOnlyList<string> Ids => AllIds.Value;

    /// <summary>The cases as theory data.</summary>
    public static TheoryData<string> IdData
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var id in Ids)
            {
                data.Add(id);
            }

            return data;
        }
    }

    /// <summary>The bytes of <c>src/<paramref name="name"/></c>.</summary>
    public static byte[] ReadInput(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Conformance", "src", name));

    /// <summary>Reads the case <paramref name="id"/>.</summary>
    public static KstCase Read(string id)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Conformance", "spec", "ks", id + ".kst"));
        var diagnostics = new List<SpecDiagnostic>();
        var document = YamlTreeReader.Read(new StringReader(text), diagnostics) as SpecMap
            ?? throw new InvalidDataException($"{id}.kst is not a map.");
        Assert.Empty(diagnostics);

        var asserts = new List<KstAssert>();
        if (document.Find("asserts") is SpecList list)
        {
            foreach (var element in list.Elements.OfType<SpecMap>())
            {
                asserts.Add(new KstAssert(element.FindScalar("actual")!.Text, element.FindScalar("expected")?.Text, element.FindScalar("exception")?.Text));
            }
        }

        string? exception = document.Find("exception") switch
        {
            SpecScalar scalar => scalar.Text,
            SpecMap map => map.FindScalar("type")?.Text,
            _ => null,
        };
        if (exception is not null && exception.IndexOf('<', StringComparison.Ordinal) is var angle and >= 0)
        {
            exception = exception[..angle];
        }

        var imports = document.Find("imports") is SpecList imported
            ? imported.Elements.OfType<SpecScalar>().Select(scalar => scalar.Text).ToList()
            : [];
        return new KstCase(id, document.FindScalar("data")!.Text, asserts, exception, imports);
    }
}
