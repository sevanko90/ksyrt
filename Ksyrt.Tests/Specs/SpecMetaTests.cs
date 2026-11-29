using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

public class SpecMetaTests
{
    [Fact]
    public void EveryKey_IsRead()
    {
        var spec = KsySpec.Load("""
            meta:
              id: full_meta
              title: Full meta
              application:
                - Tool one
                - Tool two
              file-extension: fm
              xref:
                mime: application/x-full
                wikidata: Q42
              tags:
                - archive
              license: CC0-1.0
              ks-version: 0.9
              ks-debug: true
              ks-opaque-types: true
              imports:
                - common/header
                - /abs/footer
              encoding: UTF-8
              endian: be
              bit-endian: le
              -host: anything
            """);

        // Only the two imports, which nothing was given to find: the keys themselves are all read clean.
        Assert.All(spec.Diagnostics, diagnostic => Assert.Equal(SpecProblem.ImportNotFound, diagnostic.Problem));
        Assert.Equal(2, spec.Diagnostics.Count);
        var meta = spec.Meta!;
        Assert.Equal("full_meta", meta.Id);
        Assert.Equal("Full meta", meta.Title);
        Assert.Equal(["Tool one", "Tool two"], meta.Applications);
        Assert.Equal(["fm"], meta.FileExtensions);
        Assert.Equal("Q42", meta.Xref!.FindScalar("wikidata")!.Text);
        Assert.Equal(["archive"], meta.Tags);
        Assert.Equal("CC0-1.0", meta.License);
        Assert.Equal("0.9", meta.KsVersion);
        Assert.True(meta.KsDebug);
        Assert.True(meta.KsOpaqueTypes);
        Assert.Equal(["common/header", "/abs/footer"], meta.Imports.Select(import => import.Text));
        Assert.Equal(new SpecPosition(19, 7), meta.Imports[1].Position);
        Assert.Equal("UTF-8", meta.Encoding);
        Assert.Equal(SpecByteOrder.Big, meta.Endian!.Fixed);
        Assert.False(meta.Endian.IsSwitch);
        Assert.Equal(new SpecPosition(21, 11), meta.Endian.Position);
        Assert.Equal(SpecByteOrder.Little, meta.BitEndian);
        Assert.Equal(new SpecPosition(2, 3), meta.Position);
    }

    [Fact]
    public void AbsentKeys_ReadAsAbsent()
    {
        var meta = KsySpec.Load("meta:\n  id: bare\n").Meta!;

        Assert.Null(meta.Title);
        Assert.Empty(meta.Applications);
        Assert.Empty(meta.Imports);
        Assert.False(meta.KsDebug);
        Assert.Null(meta.Endian);
        Assert.Null(meta.BitEndian);
        Assert.Null(meta.Xref);
    }

    [Fact]
    public void AQuotedVersion_AndASingleImport_AreRead()
    {
        var meta = KsySpec.Load("meta:\n  id: v\n  ks-version: '0.10'\n  imports: one\n").Meta!;

        Assert.Equal("0.10", meta.KsVersion);
        Assert.Equal("one", Assert.Single(meta.Imports).Text);
    }

    [Fact]
    public void TheSwitchedEndian_KeepsItsExpressionsPositioned()
    {
        var spec = KsySpec.Load("""
            meta:
              id: switched
              endian:
                switch-on: _parent.indicator
                -note: kept
                cases:
                  '[0x49, 0x49]': le
                  0x4d: be
                  _: be
            """);

        Assert.Empty(spec.Diagnostics);
        var endian = spec.Meta!.Endian!;
        Assert.True(endian.IsSwitch);
        Assert.Null(endian.Fixed);
        Assert.Equal("_parent.indicator", endian.SwitchOn!.Text);
        Assert.Equal(new SpecPosition(4, 16), endian.SwitchOn.Position);
        Assert.Equal(["[0x49, 0x49]", "0x4d", "_"], endian.Cases.Select(@case => @case.Match.Text));
        Assert.Equal([SpecByteOrder.Little, SpecByteOrder.Big, SpecByteOrder.Big], endian.Cases.Select(@case => @case.Order));
        Assert.Equal(SpecScalarStyle.SingleQuoted, endian.Cases[0].Match.Style);
        Assert.Equal(new SpecPosition(8, 7), endian.Cases[1].Match.Position);
        Assert.Equal("-note", endian.Map!.ExtensionEntries.Single().Key.Text);
    }

    [Theory]
    [InlineData("endian: middle", SpecProblem.MalformedValue, 3, 11)]
    [InlineData("endian: [le]", SpecProblem.WrongNodeKind, 3, 11)]
    [InlineData("bit-endian: LE", SpecProblem.MalformedValue, 3, 15)]
    [InlineData("bit-endian: {a: b}", SpecProblem.WrongNodeKind, 3, 15)]
    [InlineData("ks-debug: yes", SpecProblem.MalformedValue, 3, 13)]
    [InlineData("ks-opaque-types: 1", SpecProblem.MalformedValue, 3, 20)]
    [InlineData("ks-version: banana", SpecProblem.MalformedValue, 3, 15)]
    [InlineData("ks-version: 0.9.1.2", SpecProblem.MalformedValue, 3, 15)]
    [InlineData("title: [a, b]", SpecProblem.WrongNodeKind, 3, 10)]
    [InlineData("xref: mime", SpecProblem.WrongNodeKind, 3, 9)]
    [InlineData("tags: archive", SpecProblem.WrongNodeKind, 3, 9)]
    [InlineData("imports: {a: b}", SpecProblem.WrongNodeKind, 3, 12)]
    [InlineData("application: [[nested]]", SpecProblem.WrongNodeKind, 3, 17)]
    [InlineData("identifier: oops", SpecProblem.UnknownKey, 3, 3)]
    public void AMalformedKey_IsADiagnosticAtItsValue_AndTheRestLoads(string line, SpecProblem problem, int row, int column)
    {
        var spec = KsySpec.Load($"meta:\n  id: m\n  {line}\n  license: Still here\n");

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(problem, diagnostic.Problem);
        Assert.Equal(new SpecPosition(row, column), diagnostic.Position);
        Assert.Equal("m", spec.Root.Name);
        Assert.Equal("Still here", spec.Meta!.License);
    }

    [Fact]
    public void ASwitchedEndian_MissingItsParts_IsADiagnosticEach()
    {
        var spec = KsySpec.Load("""
            meta:
              id: m
              endian:
                switch-of: x
            """);

        Assert.Equal(
            [SpecProblem.UnknownKey, SpecProblem.MissingKey, SpecProblem.MissingKey],
            spec.Diagnostics.Select(diagnostic => diagnostic.Problem));
        Assert.Equal(new SpecPosition(4, 5), spec.Diagnostics[0].Position);
        Assert.Null(spec.Meta!.Endian);
    }

    [Fact]
    public void ASwitchedEndiansBadCase_IsADiagnostic_AndTheOtherCasesLoad()
    {
        var spec = KsySpec.Load("""
            meta:
              id: m
              endian:
                switch-on: x
                cases:
                  1: le
                  2: little
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.MalformedValue, diagnostic.Problem);
        Assert.Equal(new SpecPosition(7, 10), diagnostic.Position);
        Assert.Equal("1", Assert.Single(spec.Meta!.Endian!.Cases).Match.Text);
    }

    [Fact]
    public void AnInvalidId_IsADiagnostic_ButStillNamesTheType()
    {
        var spec = KsySpec.Load("meta:\n  id: Bad-Name\n");

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.InvalidName, diagnostic.Problem);
        Assert.Equal(new SpecPosition(2, 7), diagnostic.Position);
        Assert.Equal("Bad-Name", spec.Root.Name);
    }
}
