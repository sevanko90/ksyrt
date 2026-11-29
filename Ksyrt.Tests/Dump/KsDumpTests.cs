using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ksyrt.Budgets;
using Ksyrt.Dump;
using Ksyrt.Input;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Dump;

/// <summary>The shape <see cref="KsDump"/> writes, one feature at a time.</summary>
public class KsDumpTests
{
    private static string Dump(string ksy, byte[] bytes, KsDumpOptions? options = null)
    {
        using var tree = OpenedSpec.Over(ksy, bytes);
        return Dump(tree.Root, options);
    }

    private static string Dump(KsNode node, KsDumpOptions? options = null)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            KsDump.Write(node, writer, options);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    [Fact]
    public void AnObject_IsItsSeqInOrder_ThenItsInstances()
    {
        const string Ksy = """
            meta: {id: t, endian: le}
            seq:
              - {id: b, type: u1}
              - {id: a, type: u2}
            instances:
              twice: {value: b * 2}
              at_end: {pos: 3, type: u1}
            """;

        Assert.Equal("""{"a":513,"at_end":9,"b":7,"twice":14}""", Dump(Ksy, [7, 1, 2, 9]));
    }

    [Fact]
    public void ANestedObject_AndARepeat_AreAnObjectAndAnArray()
    {
        const string Ksy = """
            meta: {id: t}
            seq:
              - {id: n, type: u1}
              - {id: items, type: item, repeat: expr, repeat-expr: n}
            types:
              item:
                seq:
                  - {id: x, type: u1}
            """;

        Assert.Equal("""{"items":[{"x":5},{"x":6}],"n":2}""", Dump(Ksy, [2, 5, 6]));
    }

    [Fact]
    public void AnEnum_IsItsName_OrItsNumberWhenNoMemberHasIt()
    {
        const string Ksy = """
            meta: {id: t}
            seq:
              - {id: known, type: u1, enum: animal}
              - {id: unknown, type: u1, enum: animal}
            enums:
              animal:
                1: cat
            """;

        Assert.Equal("""{"known":"animal_cat","unknown":9}""", Dump(Ksy, [1, 9]));
    }

    [Fact]
    public void AStringBooleanAndBytes_AreWhatTheyAre()
    {
        const string Ksy = """
            meta: {id: t, encoding: UTF-8}
            seq:
              - {id: s, type: str, size: 2}
              - {id: flag, type: b1}
              - {id: pad, type: b7}
              - {id: raw, size: 2}
            """;

        Assert.Equal("""{"flag":true,"pad":1,"raw":"01 FF","s":"hi"}""", Dump(Ksy, [(byte)'h', (byte)'i', 0x81, 1, 255]));
    }

    [Fact]
    public void Bytes_AreUpperCaseHexadecimalPairs_AndNoBytesIsEmpty()
    {
        const string Ksy = "meta: {id: t}\nseq:\n  - {id: raw, size: 3}\n";

        Assert.Equal("""{"raw":"01 FF 10"}""", Dump(Ksy, [1, 255, 16]));
    }

    [Fact]
    public void NoBytes_IsAnEmptyString_AndANodeNoSwitchCaseMatches_IsNullInAnArray()
    {
        const string Ksy = """
            meta: {id: t}
            seq:
              - {id: empty, size: 0}
              - {id: kinds, type: u1, repeat: expr, repeat-expr: 2}
              - id: values
                type:
                  switch-on: kinds[_index]
                  cases:
                    1: u1
                repeat: expr
                repeat-expr: 2
            """;

        Assert.Equal("""{"empty":"","kinds":[1,2],"values":[7,null]}""", Dump(Ksy, [1, 2, 7]));
    }

    [Fact]
    public void ANodeWithNoValue_IsLeftOutOfItsObject_AndNullInAnArray()
    {
        const string Ksy = """
            meta: {id: t}
            seq:
              - {id: present, type: u1}
              - {id: skipped, type: u1, if: present == 0}
              - {id: matched, type: u1}
            """;

        Assert.Equal("""{"matched":2,"present":1}""", Dump(Ksy, [1, 2]));
    }

    [Fact]
    public void Floats_AreNumbers_AndTheOnesJsonHasNoNumberForAreStrings()
    {
        const string Ksy = "meta: {id: t, endian: le}\nseq:\n  - {id: a, type: f8}\n  - {id: b, type: f8}\n  - {id: c, type: f8}\n  - {id: d, type: f4}\n";
        var bytes = new List<byte>();
        foreach (var number in new[] { 1.5, double.NaN, double.NegativeInfinity })
        {
            bytes.AddRange(BitConverter.GetBytes(number));
        }

        bytes.AddRange(BitConverter.GetBytes(0.1f));

        Assert.Equal("""{"a":1.5,"b":"NaN","c":"-Infinity","d":0.10000000149011612}""", Dump(Ksy, [.. bytes]));
    }

    [Fact]
    public void AnIntegerOver_Int64_IsWrittenInFull()
    {
        const string Ksy = "meta: {id: t, endian: le}\nseq:\n  - {id: big, type: u8}\n  - {id: small, type: s8}\n";

        Assert.Equal("""{"big":18446744073709551615,"small":-1}""", Dump(Ksy, [.. Enumerable.Repeat((byte)255, 16)]));
    }

    [Fact]
    public void AFailedNode_IsItsError_AndItsSiblingsAreStillWritten()
    {
        const string Ksy = "meta: {id: t}\nseq:\n  - {id: magic, contents: [1, 2]}\n  - {id: after, type: u1}\n";

        var dumped = Dump(Ksy, [9, 9, 7]);

        Assert.StartsWith("""{"after":7,"magic":"<error> ValidationNotEqualError""", dumped);
    }

    [Fact]
    public void ANodeShortOfBytesInAnInputStillArriving_IsIncomplete()
    {
        const string Ksy = "meta: {id: t, endian: le}\nseq:\n  - {id: a, type: u1}\n  - {id: b, type: u4}\n";
        var input = new GrowingInput([1, 2, 3, 4, 5], arrived: 3);
        using var tree = OpenedSpec.Over(Ksy, input);

        Assert.Equal("""{"a":1,"b":"<incomplete>"}""", Dump(tree.Root));

        input.ArriveAllAndSettle();
        Assert.Equal("""{"a":1,"b":84148994}""", Dump(tree.Root));
    }

    [Fact]
    public void ANodeUnderABudget_IsPendingWhereItRanOut_AndTheMarkersAreTheOptions()
    {
        const string Ksy = """
            meta: {id: t}
            seq:
              - {id: items, type: item, repeat: eos}
            types:
              item:
                seq:
                  - {id: len, type: u1}
                  - {id: body, size: len}
            """;
        using var tree = OpenedSpec.Over(Ksy, [.. Enumerable.Repeat((byte)0, 200)]);
        var budget = new KsBudget(bytesRead: 1 << 20, steps: 10);

        var dumped = Dump(tree.Root.Budgeted(budget), new KsDumpOptions { PendingMarker = "..." });

        Assert.StartsWith("""{"items":[{"body":"","len":0},""", dumped);
        Assert.EndsWith(""","..."]}""", dumped);
        Assert.True(dumped.Length < 400);
    }

    [Fact]
    public void ARepeatThatRunsOutOfInput_EndsWithTheMarker_WhileItsInputIsStillArriving()
    {
        const string Ksy = "meta: {id: t, endian: be}\nseq:\n  - {id: items, type: u2, repeat: expr, repeat-expr: 3}\n";
        var input = new GrowingInput([0, 1, 0, 2, 0, 3], arrived: 3);
        using var tree = OpenedSpec.Over(Ksy, input);

        Assert.Equal("""{"items":[1,"<incomplete>"]}""", Dump(tree.Root));
    }

    [Fact]
    public void ARepeatThatFailsPartWay_EndsWithItsErrorOnce()
    {
        const string Ksy = "meta: {id: t, endian: be}\nseq:\n  - {id: n, type: u1}\n  - {id: items, type: u2, repeat: expr, repeat-expr: n}\n";

        var dumped = Dump(Ksy, [200, 0, 1, 0, 2, 7]);

        Assert.Equal(1, dumped.Split("EndOfStreamError").Length - 1);
        Assert.StartsWith("""{"items":[1,2,"<error> EndOfStreamError""", dumped);
    }

    [Fact]
    public void ABudgetedDumpOfTheWholeTree_NeverThrows_EvenWithNoBudgetAtAll()
    {
        const string Ksy = "meta: {id: t}\nseq:\n  - {id: n, type: u1}\n  - {id: items, type: u1, repeat: expr, repeat-expr: n}\n";
        using var tree = OpenedSpec.Over(Ksy, [3, 1, 2, 3]);

        var dumped = Dump(tree.Root.Budgeted(new KsBudget(0, 0)));

        Assert.Equal("""{"items":"<pending>","n":"<pending>"}""", dumped);
    }

    [Fact]
    public void ADumpIsStreamed_ItNeverNeedsMoreThanTheBytesItWrites()
    {
        // A megabyte of bytes goes out as numbers without being gathered into an array first.
        const string Ksy = "meta: {id: t}\nseq:\n  - {id: raw, size-eos: true}\n";
        var input = new CountingInput(new MemoryInput(new byte[1 << 20]));
        using var tree = OpenedSpec.Over(Ksy, input);

        var dumped = Dump(tree.Root);

        Assert.Equal("{\"raw\":\"".Length + (3 * (1 << 20)) - 1 + "\"}".Length, dumped.Length);
    }
}
