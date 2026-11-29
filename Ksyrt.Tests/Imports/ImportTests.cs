using Ksyrt.Imports;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Imports;

public class ImportTests
{
    private static KsySpec Load(string root, Dictionary<string, string> others, out DictionaryResolver resolver)
    {
        resolver = new DictionaryResolver(others);
        return KsySpec.Load(root, new SpecOptions { ImportResolver = resolver });
    }

    private static KsTree Open(KsySpec spec, params byte[] bytes) => spec.Open(new MemoryInput(bytes));

    [Fact]
    public void ARelativeImport_ProvidesItsTopLevelType()
    {
        var spec = Load(
            "meta: {id: main, imports: [other]}\nseq:\n  - {id: x, type: other}\n",
            new() { ["other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u1}\n" },
            out _);

        Assert.Empty(spec.Diagnostics);
        using var tree = Open(spec, 7);
        Assert.Equal(7, tree.Root["x"]["a"].AsInteger());
        Assert.Equal("mem:other", Assert.Single(spec.Imports).Identity);
    }

    [Fact]
    public void AnAbsoluteImport_IsAskedForAsWritten()
    {
        var spec = Load(
            "meta: {id: main, imports: [/common/other]}\nseq:\n  - {id: x, type: other}\n",
            new() { ["common/other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u1}\n" },
            out var resolver);

        Assert.Empty(spec.Diagnostics);
        Assert.Equal(["/common/other from (root)"], resolver.Requests);
    }

    [Fact]
    public void ANestedTypeAndAnEnum_AreReachedThroughDoubleColons()
    {
        var spec = Load(
            "meta: {id: main, endian: le, imports: [other]}\nseq:\n  - {id: x, type: other::inner}\n  - {id: kind, type: u1, enum: other::color}\n",
            new()
            {
                ["other"] = "meta: {id: other}\ntypes:\n  inner:\n    seq:\n      - {id: a, type: u1}\nenums:\n  color:\n    1: red\n",
            },
            out _);

        Assert.Empty(spec.Diagnostics);
        using var tree = Open(spec, 4, 1);
        Assert.Equal(4, tree.Root["x"]["a"].AsInteger());
        Assert.Equal("red", tree.Root["kind"].EnumName);
    }

    [Fact]
    public void ALocalTypeWinsOverAnImportedOneOfTheSameName()
    {
        var spec = Load(
            "meta: {id: main, imports: [other]}\nseq:\n  - {id: x, type: other}\ntypes:\n  other:\n    seq:\n      - {id: local, type: u2be}\n",
            new() { ["other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u1}\n" },
            out _);

        using var tree = Open(spec, 1, 2);
        Assert.Equal(0x0102, tree.Root["x"]["local"].AsInteger());
    }

    [Fact]
    public void AnImportedTypeKeepsItsOwnFilesEndianness()
    {
        var spec = Load(
            "meta: {id: main, endian: le, imports: [other]}\nseq:\n  - {id: mine, type: u2}\n  - {id: theirs, type: other}\n",
            new() { ["other"] = "meta: {id: other, endian: be}\nseq:\n  - {id: n, type: u2}\n" },
            out _);

        using var tree = Open(spec, 1, 2, 1, 2);
        Assert.Equal(0x0201, tree.Root["mine"].AsInteger());
        Assert.Equal(0x0102, tree.Root["theirs"]["n"].AsInteger());
    }

    [Fact]
    public void ACircularImport_LoadsBothAndStops_AndEachFileIsResolvedOnce()
    {
        var spec = Load(
            "meta: {id: a, imports: [b]}\nseq:\n  - {id: code, type: u1}\n  - {id: two, type: b}\n",
            new() { ["b"] = "meta: {id: b, imports: [a]}\nseq:\n  - {id: initial, type: u1}\n  - {id: back, type: a, if: initial == 0x41}\n", ["a"] = "meta: {id: a, imports: [b]}\nseq:\n  - {id: code, type: u1}\n  - {id: two, type: b}\n" },
            out var resolver);

        Assert.Empty(spec.Diagnostics);
        Assert.Equal(["b from (root)", "a from mem:b"], resolver.Requests);
        using var tree = Open(spec, 0x50, 0x41, 0x43, 0x4b);
        Assert.Equal(0x43, tree.Root["two"]["back"]["code"].AsInteger());
        Assert.Equal(0x4b, tree.Root["two"]["back"]["two"]["initial"].AsInteger());
    }

    [Fact]
    public void AnImportNotFound_IsADiagnosticAtItsEntry()
    {
        var spec = Load("meta:\n  id: main\n  imports:\n    - nothing_here\n    - there\n", new() { ["there"] = "meta: {id: there}\n" }, out _);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.ImportNotFound, diagnostic.Problem);
        Assert.Equal(new SpecPosition(4, 7), diagnostic.Position);
        Assert.Contains("nothing_here", diagnostic.Message, StringComparison.Ordinal);
        Assert.Null(diagnostic.Source);
        Assert.Single(spec.Imports);
    }

    [Fact]
    public void WithNoResolver_EveryImportIsADiagnostic()
    {
        var spec = KsySpec.Load("meta:\n  id: main\n  imports:\n    - one\n    - two\n");

        Assert.Equal(2, spec.Diagnostics.Count);
        Assert.All(spec.Diagnostics, diagnostic => Assert.Equal(SpecProblem.ImportNotFound, diagnostic.Problem));
        Assert.Empty(spec.Imports);
    }

    [Fact]
    public void AnImportedSpecsOwnProblems_AreReportedNamingTheIdentityTheyCameFrom()
    {
        var spec = Load("meta: {id: main, imports: [other]}\n", new() { ["other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u1, no_such_key: 1}\n" }, out _);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.UnknownKey, diagnostic.Problem);
        Assert.Equal("mem:other", diagnostic.Source);
        Assert.StartsWith("mem:other: ", diagnostic.ToString(), StringComparison.Ordinal);
    }

    private sealed class Throwing : IKsyImportResolver
    {
        public KsyImport? Resolve(string path, string? importer) => throw new IOException("disk on fire");
    }

    [Fact]
    public void AResolverThatThrows_IsAnImportNotFound_NotAnException()
    {
        var spec = KsySpec.Load("meta: {id: main, imports: [x]}\n", new SpecOptions { ImportResolver = new Throwing() });

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.ImportNotFound, diagnostic.Problem);
        Assert.Contains("disk on fire", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFingerprint_ChangesWhenAnImportsTextDoes()
    {
        const string Main = "meta: {id: main, imports: [other]}\nseq:\n  - {id: x, type: other}\n";
        var first = Load(Main, new() { ["other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u1}\n" }, out _);
        var same = Load(Main, new() { ["other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u1}\n" }, out _);
        var changed = Load(Main, new() { ["other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u2be}\n" }, out _);

        using var one = Open(first, 1, 2);
        using var two = Open(same, 1, 2);
        using var three = Open(changed, 1, 2);
        var snapshot = one.DetachIndex();

        Assert.Equal(snapshot.SpecFingerprint, two.DetachIndex().SpecFingerprint);
        Assert.NotEqual(snapshot.SpecFingerprint, three.DetachIndex().SpecFingerprint);
        using var adopting = changed.Open(new MemoryInput(new byte[] { 1, 2 }), new ReadOptions { KeptIndex = snapshot });
        Assert.False(adopting.AdoptedIndex);
    }

    [Fact]
    public void ObjectsOfAnImportedType_HaveNoParentOrRoot_AcrossTheSpecBoundary()
    {
        var spec = Load(
            "meta: {id: main, imports: [other]}\nseq:\n  - {id: x, type: other}\n",
            new() { ["other"] = "meta: {id: other}\nseq:\n  - {id: a, type: u1}\ninstances:\n  r:\n    value: _root.a\n" },
            out _);

        using var tree = Open(spec, 9);

        Assert.Equal(9, tree.Root["x"]["r"].AsInteger());
    }

    [Fact]
    public void AnOpaqueType_ComesFromTheSpecsOptions_ByItsName()
    {
        var hello = KsySpec.Load("meta: {id: hello_world}\nseq:\n  - {id: one, type: u1}\n");
        var spec = KsySpec.Load(
            "meta: {id: main, ks-opaque-types: true}\nseq:\n  - {id: hw, type: hello_world}\n",
            new SpecOptions { OpaqueTypes = new Dictionary<string, KsySpec> { ["hello_world"] = hello } });

        using var tree = Open(spec, 66);

        Assert.Equal(66, tree.Root["hw"]["one"].AsInteger());
    }

    [Fact]
    public void AnOpaqueTypeNobodySupplied_FailsItsAttribute_AndTheRestReads()
    {
        var spec = KsySpec.Load("meta: {id: main, ks-opaque-types: true}\nseq:\n  - {id: hw, type: hello_world}\n  - {id: after, type: u1}\n");

        using var tree = Open(spec, 66);

        Assert.Equal(KsNodeStatus.Failed, tree.Root["hw"].Status);
        Assert.Equal("The opaque type 'hello_world' is not supplied.", tree.Root["hw"].Error!.Message);
    }

    [Fact]
    public void OpaqueTypes_AreIgnoredWithoutTheMetaFlag()
    {
        var hello = KsySpec.Load("meta: {id: hello_world}\nseq:\n  - {id: one, type: u1}\n");
        var spec = KsySpec.Load(
            "meta: {id: main}\nseq:\n  - {id: hw, type: hello_world}\n",
            new SpecOptions { OpaqueTypes = new Dictionary<string, KsySpec> { ["hello_world"] = hello } });

        using var tree = Open(spec, 66);

        Assert.Equal(KsNodeStatus.Failed, tree.Root["hw"].Status);
    }
}
