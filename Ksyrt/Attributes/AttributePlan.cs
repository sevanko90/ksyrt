using System.Collections.Generic;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Specs;

namespace Ksyrt.Attributes;

/// <summary>
/// An attribute compiled: every key read, every expression parsed and type-checked against the
/// names the attribute can see. Immutable, built once the first time the attribute is needed.
/// An attribute that cannot be compiled has a <see cref="Problem"/> and nothing else is
/// trusted; one that uses a feature not yet supported has <see cref="Unsupported"/>, which stops
/// its value but not the placing of what follows it.
/// </summary>
internal sealed class AttributePlan
{
    /// <summary>Why the attribute cannot be placed at all (an unknown type, a type error); null when it can.</summary>
    public KsError? Problem { get; init; }

    /// <summary>The unsupported feature the attribute uses; null when it uses none.</summary>
    public KsError? Unsupported { get; init; }

    /// <summary><see cref="Problem"/> as the spec's diagnostic, with its kind and where in the file it is; null when there is no problem.</summary>
    public SpecDiagnostic? Diagnostic { get; init; }

    /// <summary><see cref="Unsupported"/> as the spec's diagnostic, at the attribute; null when it uses nothing unsupported.</summary>
    public SpecDiagnostic? UnsupportedDiagnostic { get; init; }

    /// <summary>The <c>if</c> condition; null when there is none.</summary>
    public KsExpression? If { get; init; }

    /// <summary>The kind of repeat.</summary>
    public RepeatKind Repeat { get; init; }

    /// <summary>The <c>repeat-expr</c> count, for <see cref="RepeatKind.Count"/>.</summary>
    public KsExpression? RepeatCount { get; init; }

    /// <summary>The <c>repeat-until</c> condition, for <see cref="RepeatKind.Until"/>.</summary>
    public KsExpression? RepeatUntil { get; init; }

    /// <summary>The repeat count when it is a constant; -1 otherwise.</summary>
    public long StaticCount { get; init; } = -1;

    /// <summary>How an element is placed and read; null for a value instance.</summary>
    public ElementPlan? Element { get; init; }

    /// <summary>The <c>value</c> expression of a value instance; null for anything read from the input.</summary>
    public KsExpression? ValueExpression { get; init; }

    /// <summary>The <c>pos</c> expression of a positioned instance; null when there is none.</summary>
    public KsExpression? Position { get; init; }

    /// <summary>The <c>io</c> expression of a positioned instance; null when it reads the object's own stream.</summary>
    public KsExpression? Stream { get; init; }

    /// <summary>The <c>process</c> the attribute's bytes are decoded by before they are read; null when there is none.</summary>
    public Processing.ProcessPlan? Process { get; init; }

    /// <summary>The enum an integer element is wrapped in; null when there is none.</summary>
    public EnumDefinition? Enum { get; init; }

    /// <summary>The <c>valid</c> checks; null when there are none.</summary>
    public ValidationPlan? Valid { get; init; }

    /// <summary>
    /// Whether placing or reading the attribute evaluates any expression, and so needs an
    /// <see cref="Types.EvaluationContext"/>. An attribute of plain primitives does not, so
    /// placing a million of them does not make a million contexts.
    /// </summary>
    public bool NeedsContext { get; init; }

    /// <summary>Every expression the attribute evaluates, for working out what it depends on.</summary>
    public IEnumerable<KsExpression> AllExpressions()
    {
        foreach (var expression in new[] { this.If, this.RepeatCount, this.RepeatUntil, this.Position, this.Stream, this.ValueExpression, this.Element?.SizeExpression, this.Element?.ParentExpression })
        {
            if (expression is not null)
            {
                yield return expression;
            }
        }

        if (this.Element?.Switch is { } switched)
        {
            yield return switched.On;
            foreach (var key in switched.Keys)
            {
                yield return key;
            }

            foreach (var shape in switched.Shapes)
            {
                foreach (var argument in shape.Arguments)
                {
                    yield return argument;
                }
            }
        }

        if (this.Element?.Shape is { } single)
        {
            foreach (var argument in single.Arguments)
            {
                yield return argument;
            }
        }

        if (this.Process is { } process)
        {
            foreach (var argument in process.Arguments)
            {
                yield return argument;
            }
        }

        if (this.Valid is { } valid)
        {
            foreach (var check in valid.Checks)
            {
                if (check.Holds is not null)
                {
                    yield return check.Holds;
                }
            }
        }
    }

    /// <summary>The type of one element, after the enum is applied.</summary>
    public KsType ElementType { get; init; } = KsType.Any;

    /// <summary>The type of the whole attribute: the element's, or an array of it.</summary>
    public KsType MemberType { get; init; } = KsType.Any;
}
