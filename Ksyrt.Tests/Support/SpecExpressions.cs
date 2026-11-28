using Ksyrt.Specs;

namespace Ksyrt.Tests.Support;

/// <summary>
/// Every scalar of a loaded spec that holds an expression, found by walking its keys as the KSY
/// reference places them: in each type (nested ones included) its <c>to-string</c> and a switched
/// <c>meta/endian</c>'s <c>switch-on</c> and case keys; in each attribute and instance <c>if</c>,
/// <c>size</c>, <c>repeat-expr</c>, <c>repeat-until</c>, <c>pos</c>, <c>value</c>, <c>io</c>,
/// <c>parent</c>, <c>valid</c> (short, or its <c>eq</c>, <c>min</c>, <c>max</c>, <c>expr</c> and
/// <c>any-of</c> elements) and a switched <c>type</c>'s <c>switch-on</c> and case keys; and, as
/// references with arguments, every <c>type</c> (a case's included) and <c>process</c>.
/// <c>encoding</c>, <c>contents</c>, <c>terminator</c>, <c>pad-right</c> and <c>enum</c> are not
/// expressions. Step 4 reads these keys itself; this walk is for the corpus tests.
/// </summary>
public static class SpecExpressions
{
    private static readonly string[] AttributeKeys = ["if", "size", "repeat-expr", "repeat-until", "pos", "value", "io", "parent"];

    /// <summary>Every expression and reference in <paramref name="spec"/>, with where it is.</summary>
    public static IEnumerable<SpecExpression> In(KsySpec spec) => InType(spec.Root);

    private static IEnumerable<SpecExpression> InType(SpecType type)
    {
        var path = $"/types/{type.Name}";
        if (type.ToStringExpression is { } toString)
        {
            yield return new(path + "/to-string", toString, IsReference: false);
        }

        if (type.Meta?.Endian is { IsSwitch: true } endian)
        {
            yield return new(path + "/meta/endian/switch-on", endian.SwitchOn!, IsReference: false);
            foreach (var @case in endian.Cases)
            {
                yield return new(path + "/meta/endian/cases", @case.Match, IsReference: false);
            }
        }

        foreach (var attribute in type.Seq.Concat(type.Instances))
        {
            var at = $"{path}/{(attribute.Role == SpecAttributeRole.Seq ? "seq" : "instances")}/{attribute.Id ?? attribute.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            foreach (var key in AttributeKeys)
            {
                if (attribute.Map.FindScalar(key) is { } scalar)
                {
                    yield return new($"{at}/{key}", scalar, IsReference: false);
                }
            }

            switch (attribute.Find("valid"))
            {
                case SpecScalar shortForm:
                    yield return new($"{at}/valid", shortForm, IsReference: false);
                    break;
                case SpecMap valid:
                    foreach (var key in new[] { "eq", "min", "max", "expr" })
                    {
                        if (valid.FindScalar(key) is { } scalar)
                        {
                            yield return new($"{at}/valid/{key}", scalar, IsReference: false);
                        }
                    }

                    if (valid.Find("any-of") is SpecList anyOf)
                    {
                        foreach (var element in anyOf.Elements.OfType<SpecScalar>())
                        {
                            yield return new($"{at}/valid/any-of", element, IsReference: false);
                        }
                    }

                    break;
            }

            switch (attribute.Find("type"))
            {
                case SpecScalar reference:
                    yield return new($"{at}/type", reference, IsReference: true);
                    break;
                case SpecMap switched:
                    if (switched.FindScalar("switch-on") is { } switchOn)
                    {
                        yield return new($"{at}/type/switch-on", switchOn, IsReference: false);
                    }

                    if (switched.Find("cases") is SpecMap cases)
                    {
                        foreach (var @case in cases.Entries)
                        {
                            yield return new($"{at}/type/cases", @case.Key, IsReference: false);
                            if (@case.Content is SpecScalar caseType)
                            {
                                yield return new($"{at}/type/cases/{@case.Key.Text}", caseType, IsReference: true);
                            }
                        }
                    }

                    break;
            }

            if (attribute.Map.FindScalar("process") is { } process)
            {
                yield return new($"{at}/process", process, IsReference: true);
            }
        }

        foreach (var nested in type.Types)
        {
            foreach (var found in InType(nested))
            {
                yield return found;
            }
        }
    }
}

/// <summary>One expression (or reference with arguments) of a spec.</summary>
/// <param name="Path">Where it is, as a path of keys.</param>
/// <param name="Scalar">The scalar holding its text.</param>
/// <param name="IsReference">Whether it is a <c>type</c> or <c>process</c> reference rather than an expression.</param>
public sealed record SpecExpression(string Path, SpecScalar Scalar, bool IsReference);
