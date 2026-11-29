using System.Collections.Generic;
using Ksyrt.Expressions;
using Ksyrt.Specs;

namespace Ksyrt.Types;

/// <summary>
/// How a type reads the numbers that name no byte order: the nearest <c>meta/endian</c> of the
/// type or the types it is written inside, fixed or switched. A switch is evaluated in the type
/// that declares it; a type that inherits one asks its parent object, which is what Kaitai's
/// compiled parsers do by passing <c>_is_le</c> down.
/// </summary>
internal sealed class EndianPlan
{
    private EndianPlan(TypeDefinition? definer, SpecEndian? spec)
    {
        this.Definer = definer;
        this.Spec = spec;
    }

    /// <summary>The type whose <c>meta/endian</c> applies; null when none does.</summary>
    public TypeDefinition? Definer { get; }

    /// <summary>The <c>endian</c> key that applies; null when none does, and a number with no byte order is an error.</summary>
    public SpecEndian? Spec { get; }

    /// <summary>Whether the byte order is decided at run time by a <c>switch-on</c>.</summary>
    public bool IsSwitched => this.Spec is { IsSwitch: true };

    /// <summary>The <c>switch-on</c> expression, in the definer's scope; null when not switched or when it did not compile.</summary>
    public KsExpression? On { get; private set; }

    /// <summary>The compiled case keys, each paired with its entry of <see cref="Little"/>.</summary>
    public KsExpression[] Keys { get; private set; } = [];

    /// <summary>For each case, whether it chooses little-endian.</summary>
    public bool[] Little { get; private set; } = [];

    /// <summary>Whether the switch has a <c>_</c> case, which takes any value no other case does.</summary>
    public bool HasElse { get; private set; }

    /// <summary>Whether the <c>_</c> case chooses little-endian.</summary>
    public bool ElseLittle { get; private set; }

    /// <summary>Why the switch did not compile; null when it did, or when there is none.</summary>
    public string? Problem => this.Diagnostic?.Message;

    /// <summary><see cref="Problem"/> as the spec's diagnostic, at the expression that did not compile; null when there is none.</summary>
    public SpecDiagnostic? Diagnostic { get; private set; }

    /// <summary>The plan <paramref name="type"/> reads numbers by.</summary>
    public static EndianPlan Build(TypeDefinition type)
    {
        for (var scope = type; scope is not null; scope = scope.LexicalParent)
        {
            if (scope.Source.Meta?.Endian is not { } spec)
            {
                continue;
            }

            var plan = new EndianPlan(scope, spec);
            if (spec.IsSwitch && ReferenceEquals(scope, type))
            {
                plan.CompileSwitch(type, spec);
            }

            return plan;
        }

        return new EndianPlan(null, null);
    }

    private void CompileSwitch(TypeDefinition type, SpecEndian spec)
    {
        var scope = new TypeScope(type);
        var on = KsExpression.Compile(spec.SwitchOn!.Text, scope);
        if (!on.Succeeded)
        {
            this.Diagnostic = Attributes.AttributeCompiler.FailedExpression(spec.SwitchOn, on.Diagnostics, $"The endian switch-on '{spec.SwitchOn.Text}' does not compile: {Describe(on.Diagnostics)}");
            return;
        }

        var keys = new List<KsExpression>();
        var little = new List<bool>();
        foreach (var @case in spec.Cases)
        {
            if (@case.Match.Text == "_" && @case.Match.Style == SpecScalarStyle.Plain)
            {
                this.ElseLittle = @case.Order == SpecByteOrder.Little;
                this.HasElse = true;
                continue;
            }

            var key = KsExpression.Compile(@case.Match.Text, scope);
            if (!key.Succeeded)
            {
                this.Diagnostic = Attributes.AttributeCompiler.FailedExpression(@case.Match, key.Diagnostics, $"The endian case '{@case.Match.Text}' does not compile: {Describe(key.Diagnostics)}");
                return;
            }

            keys.Add(key.Expression!);
            little.Add(@case.Order == SpecByteOrder.Little);
        }

        this.On = on.Expression;
        this.Keys = [.. keys];
        this.Little = [.. little];
    }

    internal static string Describe(IReadOnlyList<ExpressionDiagnostic> diagnostics)
        => diagnostics.Count == 0 ? "no reason given" : diagnostics[0].Message;
}
