using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Ksyrt.Tests.Support;

/// <summary>
/// Compares two JSON dumps structurally: objects by their members in order, arrays by their elements,
/// strings and literals exactly, integers by value and floats bit for bit. What it finds is a list of
/// differences, each at a path (<c>/sections/0/body/crc32</c>), so a test can name each one.
/// </summary>
public static class JsonAgreement
{
    /// <summary>Every place <paramref name="ours"/> differs from <paramref name="reference"/>, at most <paramref name="limit"/> of them.</summary>
    /// <param name="reference">The reference compiler's dump.</param>
    /// <param name="ours">Ksyrt's dump.</param>
    /// <param name="limit">How many differences to stop at.</param>
    public static List<string> Differences(JsonElement reference, JsonElement ours, int limit = 50)
    {
        var found = new List<string>();
        Compare(string.Empty, reference, ours, found, limit);
        return found;
    }

    /// <summary>Whether <paramref name="json"/> is one complete JSON value (a reference ksdump stopped in the middle of is not).</summary>
    public static bool TryParse(ReadOnlyMemory<byte> json, out JsonDocument document)
    {
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 1000 });
            return true;
        }
        catch (JsonException)
        {
            document = null!;
            return false;
        }
    }

    private static void Compare(string path, JsonElement reference, JsonElement ours, List<string> found, int limit)
    {
        if (found.Count >= limit)
        {
            return;
        }

        if (reference.ValueKind != ours.ValueKind && !(IsBoolean(reference) && IsBoolean(ours)))
        {
            found.Add($"{Name(path)}: the reference has {Describe(reference)}, Ksyrt has {Describe(ours)}");
            return;
        }

        switch (reference.ValueKind)
        {
            case JsonValueKind.Object:
                CompareObjects(path, reference, ours, found, limit);
                break;
            case JsonValueKind.Array:
                CompareArrays(path, reference, ours, found, limit);
                break;
            case JsonValueKind.Number:
                if (!SameNumber(reference.GetRawText(), ours.GetRawText()))
                {
                    found.Add($"{Name(path)}: the reference has {reference.GetRawText()}, Ksyrt has {ours.GetRawText()}");
                }

                break;
            case JsonValueKind.String:
                if (reference.GetString() != ours.GetString())
                {
                    found.Add($"{Name(path)}: the reference has {Describe(reference)}, Ksyrt has {Describe(ours)}");
                }

                break;
            case JsonValueKind.True or JsonValueKind.False:
                if (reference.ValueKind != ours.ValueKind)
                {
                    found.Add($"{Name(path)}: the reference has {reference.ValueKind}, Ksyrt has {ours.ValueKind}");
                }

                break;
        }
    }

    private static void CompareObjects(string path, JsonElement reference, JsonElement ours, List<string> found, int limit)
    {
        using var left = reference.EnumerateObject().GetEnumerator();
        using var right = ours.EnumerateObject().GetEnumerator();
        while (true)
        {
            var hasLeft = left.MoveNext();
            var hasRight = right.MoveNext();
            if (!hasLeft && !hasRight)
            {
                return;
            }

            if (hasLeft != hasRight || left.Current.Name != right.Current.Name)
            {
                found.Add($"{Name(path)}: the reference's next member is {(hasLeft ? left.Current.Name : "(none)")}, Ksyrt's is {(hasRight ? right.Current.Name : "(none)")}");
                return;
            }

            Compare(path + "/" + left.Current.Name, left.Current.Value, right.Current.Value, found, limit);
        }
    }

    private static void CompareArrays(string path, JsonElement reference, JsonElement ours, List<string> found, int limit)
    {
        var count = Math.Min(reference.GetArrayLength(), ours.GetArrayLength());
        if (reference.GetArrayLength() != ours.GetArrayLength())
        {
            found.Add($"{Name(path)}: the reference has {reference.GetArrayLength()} elements, Ksyrt has {ours.GetArrayLength()}");
        }

        for (var i = 0; i < count; i++)
        {
            Compare(path + "/" + i.ToString(CultureInfo.InvariantCulture), reference[i], ours[i], found, limit);
        }
    }

    private static bool IsBoolean(JsonElement element) => element.ValueKind is JsonValueKind.True or JsonValueKind.False;

    private static string Name(string path) => path.Length == 0 ? "/" : path;

    private static string Describe(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => "\"" + element.GetString() + "\"",
        JsonValueKind.Object or JsonValueKind.Array => element.ValueKind.ToString(),
        _ => element.GetRawText(),
    };

    /// <summary>Integers by value, whatever their size; anything with a fraction or an exponent as the double it reads as, bit for bit.</summary>
    private static bool SameNumber(string reference, string ours)
    {
        if (IsInteger(reference) && IsInteger(ours))
        {
            return BigInteger.Parse(reference, CultureInfo.InvariantCulture) == BigInteger.Parse(ours, CultureInfo.InvariantCulture);
        }

        return BitConverter.DoubleToInt64Bits(double.Parse(reference, CultureInfo.InvariantCulture))
            == BitConverter.DoubleToInt64Bits(double.Parse(ours, CultureInfo.InvariantCulture));
    }

    private static bool IsInteger(string number) => number.AsSpan().IndexOfAny(".eE") < 0;
}
