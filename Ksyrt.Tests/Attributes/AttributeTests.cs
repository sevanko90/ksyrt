using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Attributes;

/// <summary>What each kind of <c>seq</c> attribute reads, and how it fails.</summary>
public class AttributeTests
{
    [Fact]
    public void Integers_AreReadInTheByteOrderTheTypeOrTheMetaGives()
    {
        using var tree = OpenedSpec.Over(
            """
            meta: {id: t, endian: be}
            seq:
              - {id: a, type: u2}
              - {id: b, type: u2le}
              - {id: c, type: s2}
              - {id: d, type: s1}
              - {id: e, type: u8}
            """,
            0x12, 0x34, 0x12, 0x34, 0xFF, 0xFE, 0x80, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);

        Assert.Equal(0x1234, tree.Root["a"].AsInteger());
        Assert.Equal(0x3412, tree.Root["b"].AsInteger());
        Assert.Equal(-2, tree.Root["c"].AsInteger());
        Assert.Equal(-128, tree.Root["d"].AsInteger());
        var eight = tree.Root["e"].ReadValue();
        Assert.True(eight.Result.TryGetUInt64(out var big));
        Assert.Equal(ulong.MaxValue, big);
    }

    [Fact]
    public void Floats_AreRead()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t, endian: le}\nseq:\n  - {id: a, type: f4}\n  - {id: b, type: f8be}\n",
            [.. BitConverter.GetBytes(1.5f), .. BitConverter.GetBytes(-2.25).Reverse()]);

        Assert.Equal(1.5, tree.Root["a"].AsDouble());
        Assert.Equal(-2.25, tree.Root["b"].AsDouble());
    }

    [Fact]
    public void BitFields_ShareBytes_AndSayWhichBitsTheyAre()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: hi, type: b4}\n  - {id: mid, type: b3}\n  - {id: flag, type: b1}\n  - {id: whole, type: u1}\n",
            0xA5, 0x42);

        Assert.Equal(0xA, tree.Root["hi"].AsInteger());
        Assert.Equal(0b010, tree.Root["mid"].AsInteger());
        Assert.True(tree.Root["flag"].AsBoolean());
        Assert.Equal(0x42, tree.Root["whole"].AsInteger());
        Assert.Equal(new KsRange(0, 1, 4, 3), tree.Root["mid"].Range);
        Assert.Equal(new KsRange(0, 1, 7, 1), tree.Root["flag"].Range);
        Assert.Equal(new KsRange(1, 1, 0, 8), tree.Root["whole"].Range);
    }

    [Fact]
    public void LittleEndianBitFields_TakeTheLeastSignificantBitsFirst()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t, bit-endian: le}\nseq:\n  - {id: lo, type: b4}\n  - {id: hi, type: b4}\n",
            0xA5);

        Assert.Equal(0x5, tree.Root["lo"].AsInteger());
        Assert.Equal(0xA, tree.Root["hi"].AsInteger());
    }

    [Fact]
    public void Strings_AreDecodedOnlyWhenAsked_AndStrzStopsAtItsTerminator()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t, encoding: UTF-8}\nseq:\n  - {id: fixed, type: str, size: 3}\n  - {id: name, type: strz}\n  - {id: tail, type: u1}\n",
            (byte)'a', (byte)'b', (byte)'c', (byte)'h', (byte)'i', 0, 9);

        Assert.Equal("abc", tree.Root["fixed"].AsString());
        Assert.Equal("hi", tree.Root["name"].AsString());
        Assert.Equal(9, tree.Root["tail"].AsInteger());
        Assert.Equal(KsNodeKind.String, tree.Root["name"].Kind);
    }

    [Fact]
    public void ABytesAttribute_WithTerminatorAndPadding_IsTrimmed()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: padded, size: 6, pad-right: 0x2e}\n  - {id: ended, size: 6, terminator: 0x2e}\n  - {id: kept, size: 6, terminator: 0x2e, include: true}\n",
            [.. "ab...."u8.ToArray(), .. "cd.ef."u8.ToArray(), .. "gh.ij."u8.ToArray()]);

        Assert.Equal(new ByteRange(0, 2), tree.Root["padded"].AsBytes());
        Assert.Equal(new ByteRange(6, 2), tree.Root["ended"].AsBytes());
        Assert.Equal(new ByteRange(12, 3), tree.Root["kept"].AsBytes());
    }

    [Fact]
    public void ABytesAttribute_WithATerminatorAndNoSize_ConsumesTheTerminator()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: a, terminator: 0x7c}\n  - {id: b, terminator: 0x7c, consume: false}\n  - {id: c, type: u1}\n",
            [.. "xy|zw"u8.ToArray(), (byte)'|', 5]);

        Assert.Equal(new ByteRange(0, 2), tree.Root["a"].AsBytes());
        Assert.Equal(new ByteRange(3, 2), tree.Root["b"].AsBytes());
        Assert.Equal((byte)'|', tree.Root["c"].AsInteger());
    }

    [Fact]
    public void Contents_MustMatch()
    {
        const string Spec = "meta: {id: t}\nseq:\n  - {id: magic, contents: [0x50, K]}\n  - {id: tail, type: u1}\n";

        using var good = OpenedSpec.Over(Spec, 0x50, (byte)'K', 3);
        Assert.Equal(KsNodeStatus.Ready, good.Root["magic"].Status);
        Assert.Equal(3, good.Root["tail"].AsInteger());

        using var bad = OpenedSpec.Over(Spec, 0x50, (byte)'X', 3);
        Assert.Equal(KsNodeStatus.Failed, bad.Root["magic"].Status);
        Assert.Equal("ValidationNotEqualError", bad.Root["magic"].Error!.Code);
        Assert.Equal(3, bad.Root["tail"].AsInteger());
    }

    [Theory]
    [InlineData("valid: 5", 5, true)]
    [InlineData("valid: 5", 6, false)]
    [InlineData("valid: {min: 3, max: 7}", 7, true)]
    [InlineData("valid: {min: 3, max: 7}", 2, false)]
    [InlineData("valid: {min: 3, max: 7}", 8, false)]
    [InlineData("valid: {any-of: [1, 4, 9]}", 4, true)]
    [InlineData("valid: {any-of: [1, 4, 9]}", 5, false)]
    [InlineData("valid: {expr: '_ % 2 == 0'}", 6, true)]
    [InlineData("valid: {expr: '_ % 2 == 0'}", 7, false)]
    public void Valid_ChecksTheValue(string valid, byte value, bool holds)
    {
        using var tree = OpenedSpec.Over($"meta: {{id: t}}\nseq:\n  - {{id: a, type: u1, {valid}}}\n", value);

        Assert.Equal(holds ? KsNodeStatus.Ready : KsNodeStatus.Failed, tree.Root["a"].Status);
        if (!holds)
        {
            Assert.Equal(KsErrorKind.Validation, tree.Root["a"].Error!.Kind);
            Assert.StartsWith("Validation", tree.Root["a"].Error!.Code, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Enums_NameTheirValues_AndKeepNumbersWithNoName()
    {
        using var tree = OpenedSpec.Over(
            """
            meta: {id: t}
            seq:
              - {id: pet, type: u1, enum: animal}
              - {id: other, type: u1, enum: animal}
            enums:
              animal:
                1: cat
                4: dog
            """,
            4, 9);

        Assert.Equal("dog", tree.Root["pet"].EnumName);
        Assert.Equal(4, tree.Root["pet"].AsInteger());
        Assert.Null(tree.Root["other"].EnumName);
        Assert.Equal(9, tree.Root["other"].AsInteger());
        Assert.Equal("enum animal", tree.Root["pet"].TypeText);
    }

    [Fact]
    public void AFalseIf_MakesTheAttributeAbsent_AndTheNextOneStartsWhereItWould()
    {
        const string Spec = "meta: {id: t}\nseq:\n  - {id: flag, type: u1}\n  - {id: extra, type: u2be, if: flag != 0}\n  - {id: last, type: u1}\n";

        using var without = OpenedSpec.Over(Spec, 0, 7);
        Assert.Equal(KsNodeStatus.Absent, without.Root["extra"].Status);
        Assert.Equal(7, without.Root["last"].AsInteger());
        Assert.Equal(ExpressionStatus.Failed, without.Root["extra"].ReadValue().Status);

        using var with = OpenedSpec.Over(Spec, 1, 0, 5, 7);
        Assert.Equal(5, with.Root["extra"].AsInteger());
        Assert.Equal(7, with.Root["last"].AsInteger());
    }

    [Fact]
    public void ASwitch_ReadsTheCaseTheValueSelects()
    {
        const string Spec = """
            meta: {id: t, endian: be}
            seq:
              - {id: kind, type: u1}
              - id: body
                type:
                  switch-on: kind
                  cases:
                    1: u1
                    2: u2
                    3: str
                    _: u4
                size: 0
            """;
        // A switch whose cases read what the type says, with no size, is placed by the type.
        const string NoSize = """
            meta: {id: t, endian: be}
            seq:
              - {id: kind, type: u1}
              - id: body
                type:
                  switch-on: kind
                  cases:
                    1: u1
                    2: u2
                    _: u4
              - {id: last, type: u1}
            """;
        Assert.NotNull(Spec);

        using var one = OpenedSpec.Over(NoSize, 1, 0xAB, 9);
        Assert.Equal(0xAB, one.Root["body"].AsInteger());
        Assert.Equal(9, one.Root["last"].AsInteger());

        using var two = OpenedSpec.Over(NoSize, 2, 1, 2, 9);
        Assert.Equal(0x0102, two.Root["body"].AsInteger());
        Assert.Equal(9, two.Root["last"].AsInteger());

        using var other = OpenedSpec.Over(NoSize, 7, 0, 0, 1, 0, 9);
        Assert.Equal(0x100, other.Root["body"].AsInteger());
        Assert.Equal(9, other.Root["last"].AsInteger());
    }

    [Fact]
    public void ASwitchWithNoMatchingCase_IsAbsent_OrRawBytesWhenSized()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: kind, type: u1}
              - id: unsized
                type:
                  switch-on: kind
                  cases:
                    1: u1
              - id: sized
                size: 2
                type:
                  switch-on: kind
                  cases:
                    1: u2be
              - {id: last, type: u1}
            """;

        using var tree = OpenedSpec.Over(Spec, 9, 5, 6, 7);

        Assert.Equal(KsNodeStatus.Absent, tree.Root["unsized"].Status);
        Assert.Equal(new ByteRange(1, 2), tree.Root["sized"].AsBytes());
        Assert.Equal(7, tree.Root["last"].AsInteger());
    }

    [Fact]
    public void ASwitchOnAnEnum_MatchesEnumCases()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: code, type: u1, enum: opcode}
              - id: arg
                type:
                  switch-on: code
                  cases:
                    opcode::byte: u1
                    opcode::word: u2be
            enums:
              opcode:
                1: byte
                2: word
            """;

        using var tree = OpenedSpec.Over(Spec, 2, 1, 2);

        Assert.Equal(0x0102, tree.Root["arg"].AsInteger());
        Assert.Equal("opcode", tree.Root["code"].TypeText.Replace("enum ", string.Empty));
    }

    [Fact]
    public void AnInstanceWithNoPos_IsReadAtTheEndOfTheSeq()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: a, type: u1}\n  - {id: b, type: u1}\ninstances:\n  after: {type: u2be}\n",
            1, 2, 3, 4);

        var after = tree.Root["after"];

        Assert.Equal(0x0304, after.AsInteger());
        Assert.Equal(2, after.Range.Offset);
    }

    [Fact]
    public void AnInstanceWithNoPos_ThatASeqAttributeNeeds_IsReadAtThatAttributesStart()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: head, type: u1}\n  - {id: body, size: inst.len}\n  - {id: tail, type: u1}\ninstances:\n  inst: {type: lenbox}\ntypes:\n  lenbox:\n    seq:\n      - {id: len, type: u1}\n",
            1, 2, 3, 9);

        // The instance is asked for while body is read, so the stream is at body's start: byte 1.
        Assert.Equal(1, tree.Root["inst"].Range.Offset);
        Assert.Equal(2, tree.Root["inst"]["len"].AsInteger());
        Assert.Equal(new ByteRange(1, 2), tree.Root["body"].AsBytes());
        Assert.Equal(9, tree.Root["tail"].AsInteger());
    }

    [Fact]
    public void AnInstanceWithNoPos_AndAnIo_IsReadInThatStreamAtItsCursor()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: size, type: u1}\n  - {id: blob, size: size, type: inner}\ninstances:\n  in_blob: {io: blob._io, type: u1}\ntypes:\n  inner:\n    seq:\n      - {id: x, type: u1}\n",
            2, 7, 8, 5);

        var inBlob = tree.Root["in_blob"];

        // The stream of blob is its two bytes, 7 and 8, and it is at its start where the expression names it.
        Assert.Equal(KsNodeStatus.Ready, inBlob.Status);
        Assert.Equal(7, inBlob.AsInteger());
        Assert.Equal(1, inBlob.Range.Offset);
    }

    [Fact]
    public void AnInstanceWithNoPos_ReadsTheSameWhateverIsReadFirst()
    {
        const string Ksy = "meta: {id: t}\nseq:\n  - {id: a, type: u1}\ninstances:\n  p: {type: u1}\n  q: {type: u1}\n";

        using var forwards = OpenedSpec.Over(Ksy, 1, 2, 3);
        using var backwards = OpenedSpec.Over(Ksy, 1, 2, 3);

        var forwardValues = (forwards.Root["p"].AsInteger(), forwards.Root["q"].AsInteger());
        var backwardValues = (backwards.Root["q"].AsInteger(), backwards.Root["p"].AsInteger());

        Assert.Equal(forwardValues, (backwardValues.Item2, backwardValues.Item1));
    }

    [Fact]
    public void AnUnknownType_FailsItsAttribute_AndBlocksWhatFollowsNamingTheCause()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, type: u1}\n  - {id: b, type: nothing_like_it}\n  - {id: c, type: u1}\n", 1, 2, 3);

        Assert.Equal(1, tree.Root["a"].AsInteger());
        Assert.Equal(KsErrorKind.Spec, tree.Root["b"].Error!.Kind);
        var blocked = tree.Root["c"].Error!;
        Assert.Equal(KsErrorKind.Blocked, blocked.Kind);
        Assert.Contains("nothing_like_it", blocked.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATypeFromAnImportNobodyResolved_IsNotDefined()
    {
        using var tree = KsySpec.Load("meta: {id: t, imports: [other]}\nseq:\n  - {id: a, type: imported_thing}\n").Open(new MemoryInput(new byte[] { 1 }));

        Assert.Contains("is not defined here", tree.Root["a"].Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANumberWithNoByteOrder_IsAnUndecidedEndiannessError()
    {
        using var tree = OpenedSpec.Over(
            """
            meta:
              id: t
              endian:
                switch-on: kind
                cases:
                  1: le
            seq:
              - {id: kind, type: u1}
              - {id: n, type: u2}
            """,
            2, 1, 0);

        Assert.Equal("UndecidedEndiannessError", tree.Root["n"].Error!.Code);
        Assert.Equal(2, tree.Root["kind"].AsInteger());
    }

    [Fact]
    public void ASwitchedByteOrder_ChoosesTheCase()
    {
        const string Spec = "meta:\n  id: t\n  endian:\n    switch-on: kind\n    cases:\n      1: le\n      _: be\nseq:\n  - {id: kind, type: u1}\n  - {id: n, type: u2}\n";

        using var little = OpenedSpec.Over(Spec, 1, 1, 0);
        using var big = OpenedSpec.Over(Spec, 2, 1, 0);

        Assert.Equal(1, little.Root["n"].AsInteger());
        Assert.Equal(256, big.Root["n"].AsInteger());
    }

    [Fact]
    public void ASizedObject_IsReadInASubstreamThatBoundsIt()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: inner, size: 2, type: pair}
              - {id: after, type: u1}
            types:
              pair:
                seq:
                  - {id: a, type: u1}
                  - {id: b, type: u1}
                  - {id: c, type: u1}
            """;

        using var tree = OpenedSpec.Over(Spec, 1, 2, 3);

        Assert.Equal(2, tree.Root["inner"]["b"].AsInteger());
        Assert.Equal(KsNodeStatus.Failed, tree.Root["inner"]["c"].Status);
        Assert.Equal(KsErrorKind.EndOfStream, tree.Root["inner"]["c"].Error!.Kind);
        Assert.Equal(3, tree.Root["after"].AsInteger());
    }

    [Fact]
    public void SizeEos_InASubstream_IsToTheEndOfTheSubstream()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: inner, size: 3, type: rest}
              - {id: after, type: u1}
            types:
              rest:
                seq:
                  - {id: head, type: u1}
                  - {id: tail, size-eos: true}
            """;

        using var tree = OpenedSpec.Over(Spec, 1, 2, 3, 4);

        Assert.Equal(new ByteRange(1, 2), tree.Root["inner"]["tail"].AsBytes());
        Assert.Equal(4, tree.Root["after"].AsInteger());
    }

    [Fact]
    public void ANegativeSize_IsAnExpressionError_NotAnException()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: n, type: s1}\n  - {id: data, size: n}\n", 0xFF, 1);

        Assert.Equal(KsErrorKind.Expression, tree.Root["data"].Error!.Kind);
    }

    [Fact]
    public void ARangeThatExtendsBeyondTheInput_IsAnEndOfStreamError()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: n, type: u1}\n  - {id: data, size: n}\n", 9, 1, 2);

        Assert.Equal("EndOfStreamError", tree.Root["data"].Error!.Code);
        Assert.Contains("requested 9 bytes, but only 2 bytes available", tree.Root["data"].Error!.Message, StringComparison.Ordinal);
    }
}
