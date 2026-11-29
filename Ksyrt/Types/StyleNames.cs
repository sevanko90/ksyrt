using System;
using System.Collections.Generic;
using Ksyrt.Attributes;
using Ksyrt.Expressions;
using Ksyrt.Specs;

namespace Ksyrt.Types;

/// <summary>
/// Kaitai's style guide for the names of attributes that only say how big or how many another is:
/// <c>len_foo</c> for the byte size of <c>foo</c>, <c>num_foos</c> for the count of a repeat, rather than
/// <c>size_of_foo</c>. An attribute is named so only when it is read by one attribute, in one key, and
/// nothing else in the spec mentions it - a name used otherwise says something more than a size.
/// </summary>
internal sealed class StyleNames
{
    private readonly List<(AttributeDefinition Attribute, List<KsExpression> Expressions)> readers = [];

    /// <summary>Gathers every expression of every attribute of <paramref name="compiled"/>, which is what a name is checked against.</summary>
    /// <param name="compiled">The spec.</param>
    public StyleNames(CompiledSpec compiled)
    {
        foreach (var attribute in compiled.AllAttributes())
        {
            var expressions = new List<KsExpression>();
            foreach (var expression in attribute.GetPlan().AllExpressions())
            {
                expressions.Add(expression);
            }

            this.readers.Add((attribute, expressions));
        }
    }

    /// <summary>The warning for <paramref name="attribute"/> if its name should be <c>len_</c> or <c>num_</c> of the attribute that reads it; null otherwise.</summary>
    /// <param name="attribute">An attribute or instance.</param>
    public SpecDiagnostic? Suggest(AttributeDefinition attribute)
    {
        const string Prefix = "size_of_";
        if (!attribute.Name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        AttributeDefinition? only = null;
        foreach (var (reader, expressions) in this.readers)
        {
            if (!Mentions(expressions, attribute.Name))
            {
                continue;
            }

            if (only is not null)
            {
                return null;
            }

            only = reader;
        }

        if (only is null || !ReferenceEquals(only.Owner, attribute.Owner))
        {
            return null;
        }

        var plan = only.GetPlan();
        var asSize = plan.Element?.SizeExpression is { } size && Mentions([size], attribute.Name);
        var asCount = plan.RepeatCount is { } count && Mentions([count], attribute.Name);
        if (asSize == asCount)
        {
            return null;
        }

        var (suggested, what) = asSize ? ("len_" + only.Name, "a byte size") : ("num_" + only.Name, "a repeat count");
        var at = attribute.IsInstance ? attribute.Source.Position : attribute.Source.Map.FindEntry("id")?.Content.Position ?? attribute.Source.Position;
        return new SpecDiagnostic(
            SpecProblem.StyleName,
            at,
            $"Use '{suggested}' instead of '{attribute.Name}', given that it is only used as {what} of '{only.Name}'.",
            Severity: SpecSeverity.Warning);
    }

    private static bool Mentions(IEnumerable<KsExpression> expressions, string name)
    {
        foreach (var expression in expressions)
        {
            var text = expression.Text;
            for (var at = text.IndexOf(name, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
            {
                var before = at == 0 || !IsNameCharacter(text[at - 1]);
                var after = at + name.Length >= text.Length || !IsNameCharacter(text[at + name.Length]);
                if (before && after)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
