using System;
using System.Collections.Generic;
using Ksyrt.Attributes;
using Ksyrt.Expressions;
using Ksyrt.Specs;
using Ksyrt.Streams;

namespace Ksyrt.Types;

/// <summary>
/// Compiles every attribute and instance of a spec at once, and reports what is wrong with each
/// at the place in the file it is wrong: what reading finds lazily, one attribute at a time,
/// found all together. Reads nothing; the answers are the ones reading would give.
/// </summary>
internal static class SpecChecker
{
    /// <summary>Every problem of <paramref name="compiled"/>, types in file order and each type's own checks before its attributes'.</summary>
    /// <param name="compiled">The spec to check.</param>
    public static List<SpecDiagnostic> Run(CompiledSpec compiled)
    {
        var found = new List<SpecDiagnostic>();
        var style = new StyleNames(compiled);
        foreach (var type in compiled.AllTypes())
        {
            CheckType(type, found);
            foreach (var parameter in type.Params)
            {
                CheckParam(parameter, found);
            }

            foreach (var attribute in type.Seq)
            {
                CheckAttribute(attribute, style, found);
            }

            foreach (var attribute in type.Instances)
            {
                CheckAttribute(attribute, style, found);
            }
        }

        return found;
    }

    private static void CheckType(TypeDefinition type, List<SpecDiagnostic> found)
    {
        var endianness = type.Endianness;
        if (ReferenceEquals(endianness.Definer, type) && endianness.Diagnostic is { } endianProblem)
        {
            found.Add(endianProblem);
        }

        if (type.Source.Meta?.Map.FindScalar("encoding") is { } encoding)
        {
            CheckEncodingName(encoding, found);
        }

        if (type.Source.ToStringExpression is { } text)
        {
            var compiled = KsExpression.Compile(text.Text, new TypeScope(type));
            if (!compiled.Succeeded)
            {
                found.Add(AttributeCompiler.FailedExpression(text, compiled.Diagnostics, $"'to-string' ({text.Text}): {EndianPlan.Describe(compiled.Diagnostics)}"));
            }
            else if (compiled.Expression!.ResultType.Kind != KsTypeKind.String)
            {
                found.Add(new SpecDiagnostic(SpecProblem.TypeMismatch, text.Position, $"'to-string' ({text.Text}) must be a string, not {compiled.Expression.ResultType}."));
            }
        }
    }

    private static void CheckParam(ParamDefinition parameter, List<SpecDiagnostic> found)
    {
        if (parameter.Source.Map.FindScalar("type") is { } named && parameter.GetParamType().Kind == KsTypeKind.Any
            && named.Text.Replace("[]", string.Empty, StringComparison.Ordinal) is not ("any" or "struct" or "io"))
        {
            found.Add(new SpecDiagnostic(SpecProblem.UnknownType, named.Position, $"The type '{named.Text}' of the parameter '{parameter.Name}' is not defined here."));
        }
    }

    private static void CheckAttribute(AttributeDefinition attribute, StyleNames style, List<SpecDiagnostic> found)
    {
        var plan = attribute.GetPlan();
        if (plan.Diagnostic is not null)
        {
            found.Add(plan.Diagnostic);
        }

        if (plan.UnsupportedDiagnostic is not null)
        {
            found.Add(plan.UnsupportedDiagnostic);
        }

        if (attribute.Source.Map.FindScalar("encoding") is { } encoding)
        {
            CheckEncodingName(encoding, found);
        }
        else if (plan.Element?.EncodingProblem is { } missing && attribute.Owner.DefaultEncoding is null)
        {
            found.Add(new SpecDiagnostic(SpecProblem.MissingKey, attribute.Source.Position, missing));
        }

        if (attribute.IsValueInstance && NotStaticSizeOf(attribute) is { } dynamic)
        {
            found.Add(dynamic);
        }

        if (style.Suggest(attribute) is { } suggestion)
        {
            found.Add(suggestion);
        }
    }

    /// <summary>
    /// The error for a value instance that is just <c>_sizeof</c> or <c>name._sizeof</c> of something whose size depends on what
    /// is read, which Kaitai's compiler refuses (the size is a constant of the generated code). Ksyrt would read the size, so
    /// this is a check on the spec and not on reading; <c>_sizeof</c> inside a larger expression is not looked at.
    /// </summary>
    private static SpecDiagnostic? NotStaticSizeOf(AttributeDefinition attribute)
    {
        if (attribute.Source.Map.FindScalar("value") is not { IsNull: false } text)
        {
            return null;
        }

        var parsed = ExpressionParser.Parse(text.Text);
        switch (parsed.Syntax)
        {
            case NameSyntax { Name: "_sizeof" } when attribute.Owner.StaticBitSize is null:
                return new SpecDiagnostic(SpecProblem.NoStaticSize, text.Position, $"The size of '{attribute.Owner.Name}' depends on what is read, so it has no '_sizeof' to derive.");
            case MemberSyntax { MemberName: "_sizeof", Target: NameSyntax target }
                when attribute.Owner.FindAttribute(target.Name) is { HasPlace: true, StaticBits: null }:
                return new SpecDiagnostic(SpecProblem.NoStaticSize, text.Position, $"The size of '{target.Name}' depends on what is read, so it has no '_sizeof' to derive.");
            default:
                return null;
        }
    }

    private static void CheckEncodingName(SpecScalar name, List<SpecDiagnostic> found)
    {
        if (KsEncoding.Find(name.Text) is null)
        {
            found.Add(new SpecDiagnostic(SpecProblem.UnknownEncoding, name.Position, $"The encoding '{name.Text}' is not one this runtime knows.", Severity: SpecSeverity.Warning));
        }
        else if (KsEncoding.CanonicalName(name.Text) is { } canonical && !string.Equals(canonical, name.Text, StringComparison.Ordinal))
        {
            found.Add(new SpecDiagnostic(SpecProblem.NonCanonicalEncoding, name.Position, $"Write the encoding '{canonical}' instead of '{name.Text}'.", Severity: SpecSeverity.Warning));
        }
    }
}
