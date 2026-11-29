using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

public class SpecLanguageTests
{
    private const string TwoDotZeroEnum = """
        meta: {id: t}
        seq:
          - {id: kind, type: u1}
        enums:
          animal:
            type: u1
            values:
              1: dog
              2: cat
        """;

    [Fact]
    public void ATwoDotZeroEnum_GivesTheOneDiagnostic_AndNothingElse()
    {
        var spec = KsySpec.Load(TwoDotZeroEnum);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.UnsupportedLanguage, diagnostic.Problem);
        Assert.Contains("Kaitai Struct 2.0 specs are not supported yet", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(new SpecPosition(5, 3), diagnostic.Position);
    }

    [Theory]
    [InlineData("2.0")]
    [InlineData("2")]
    [InlineData("3.1.4")]
    public void KsVersionTwoOrAbove_GivesTheOneDiagnostic_AndNothingElse(string version)
    {
        var spec = KsySpec.Load($"meta:\n  id: t\n  ks-version: '{version}'\nseq:\n  - id: a\n    type: u1\n");

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.UnsupportedLanguage, diagnostic.Problem);
        Assert.Equal(new SpecPosition(3, 15), diagnostic.Position);
    }

    [Fact]
    public void BothSignsOfTwoDotZero_AreStillOneDiagnostic()
    {
        var spec = KsySpec.Load("meta:\n  id: t\n  ks-version: 2.0\nenums:\n  animal:\n    type: u1\n    values:\n      1: dog\n");

        Assert.Equal(SpecProblem.UnsupportedLanguage, Assert.Single(spec.Diagnostics).Problem);
    }

    [Theory]
    [InlineData("0.9")]
    [InlineData("0.11")]
    [InlineData("1.0")]
    public void AnEarlierVersion_IsDeclaredAndOneDotX(string version)
    {
        var spec = KsySpec.Load($"meta:\n  id: t\n  ks-version: '{version}'\n");

        Assert.Empty(spec.Diagnostics);
        Assert.Equal(KsLanguage.V1, spec.Language);
        Assert.Equal(KsLanguageSource.Declared, spec.LanguageSource);
    }

    [Fact]
    public void AnOldFormEnum_InfersTheLanguage_WhenNothingDeclaresIt()
    {
        var spec = KsySpec.Load("meta: {id: t}\nenums:\n  animal:\n    1: dog\n");

        Assert.Empty(spec.Diagnostics);
        Assert.Equal(KsLanguage.V1, spec.Language);
        Assert.Equal(KsLanguageSource.Inferred, spec.LanguageSource);
    }

    [Fact]
    public void ASpecWithNoSignOfItsLanguage_AssumesOneDotX()
    {
        var spec = KsySpec.Load("meta: {id: t}\nseq:\n  - {id: a, type: u1}\n");

        Assert.Equal(KsLanguage.V1, spec.Language);
        Assert.Equal(KsLanguageSource.Assumed, spec.LanguageSource);
    }

    [Fact]
    public void ATwoDotZeroSpec_StillReadsAsOneDotXForNow()
    {
        var spec = KsySpec.Load(TwoDotZeroEnum);

        Assert.Equal(KsLanguage.V1, spec.Language);
        Assert.Equal(KsLanguageSource.Inferred, spec.LanguageSource);
        Assert.Empty(spec.Root.Enums);
    }
}
