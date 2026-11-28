using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

public class SpecEnumTests
{
    [Fact]
    public void Members_TakeEveryIntegerForm()
    {
        var spec = KsySpec.Load("""
            meta:
              id: forms
            enums:
              forms:
                0: zero
                0x1f: hex
                0o17: octal
                0b101: binary
                1_000: underscored
                -1: negative
                -9223372036854775808: long_min
                18446744073709551615: ulong_max
            """);

        Assert.Empty(spec.Diagnostics);
        var forms = spec.Root.Enums[0];
        Assert.Equal(
            [(Int128)0, 31, 15, 5, 1000, -1, long.MinValue, ulong.MaxValue],
            forms.Members.Select(member => member.Number));
        Assert.Equal("0x1f", forms.Members[1].Key.Text);
        Assert.Equal(new SpecPosition(6, 5), forms.Members[1].Position);
        Assert.Null(forms.Members[0].Map);
    }

    [Fact]
    public void TheLongForm_KeepsDocAndDashKeys()
    {
        var spec = KsySpec.Load("""
            meta:
              id: fancy
            enums:
              animal:
                4:
                  id: dog
                  doc: A member of genus Canis.
                  doc-ref: https://example.com/dog
                  -orig-id: MH_CANINE
                12: chicken
            """);

        Assert.Empty(spec.Diagnostics);
        var dog = spec.Root.Enums[0].Members[0];
        Assert.Equal("dog", dog.Id);
        Assert.Equal("A member of genus Canis.", dog.Doc);
        Assert.Equal(["https://example.com/dog"], dog.DocRefs);
        Assert.Equal("MH_CANINE", ((SpecScalar)dog.ExtensionEntries.Single().Content).Text);
        Assert.Empty(spec.Root.Enums[0].Members[1].ExtensionEntries);
    }

    [Fact]
    public void Lookups_ByNumberAndName_SmallAndLarge()
    {
        var members = string.Join('\n', Enumerable.Range(0, 40).Select(i => $"    0x{i * 3:x}: m{i}"));
        var spec = KsySpec.Load($"meta:\n  id: big\nenums:\n  big:\n{members}\n  small:\n    1: one\n    2: two\n");

        var big = spec.Root.FindEnum("big")!;
        Assert.True(big.TryFindMember(39 * 3, out var last));
        Assert.Equal("m39", last.Id);
        Assert.False(big.TryFindMember(1, out _));
        Assert.Equal(30, big.FindMember("m10")!.Number);

        var small = spec.Root.FindEnum("small")!;
        Assert.True(small.TryFindMember(2, out var two));
        Assert.Equal("two", two.Id);
        Assert.False(small.TryFindMember(3, out _));
        Assert.Null(small.FindMember("three"));
    }

    [Theory]
    [InlineData("abc: name", SpecProblem.MalformedValue, 7, 5)]
    [InlineData("'5': name", SpecProblem.MalformedValue, 7, 5)]
    [InlineData("2:", SpecProblem.MissingKey, 7, 5)]
    [InlineData("0x1: again", SpecProblem.DuplicateName, 7, 5)]
    [InlineData("2: Dog", SpecProblem.InvalidName, 7, 8)]
    [InlineData("2: [a]", SpecProblem.WrongNodeKind, 7, 8)]
    [InlineData("2: { doc: no id }", SpecProblem.MissingKey, 7, 8)]
    [InlineData("2: { id: two, colour: red }", SpecProblem.UnknownKey, 7, 19)]
    public void AMalformedMember_IsADiagnostic_AndTheOthersLoad(string line, SpecProblem problem, int row, int column)
    {
        var spec = KsySpec.Load($"meta:\n  id: e\nenums:\n  kind:\n    1: one\n    3: three\n    {line}\n");

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(problem, diagnostic.Problem);
        Assert.Equal(new SpecPosition(row, column), diagnostic.Position);
        var kind = spec.Root.Enums[0];
        Assert.Equal("one", kind.FindMember("one")!.Id);
        Assert.True(kind.TryFindMember(3, out _));
    }
}
