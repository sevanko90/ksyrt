using System;
using System.Collections.Generic;
using System.Threading;
using Ksyrt.Expressions;
using Ksyrt.Specs;
using Ksyrt.Types;

namespace Ksyrt.Attributes;

/// <summary>
/// A <c>seq</c> attribute or an instance of a type, as the object graph works with it: its name
/// and slot, the type expressions see it as, and - compiled the first time it is placed or read
/// - its <see cref="AttributePlan"/>. What the attribute means is a pure function of the spec, so
/// every lazy field is computed once and published; two threads asking together can only do the
/// work twice.
/// </summary>
internal sealed class AttributeDefinition
{
    [ThreadStatic]
    private static List<AttributeDefinition>? resolving;

    private KsType? memberType;
    private AttributePlan? plan;
    private ValueInstanceCompilation? valueCompilation;
    private Repeats.LookBackInfo? lookBack;

    public AttributeDefinition(TypeDefinition owner, SpecAttribute source, int index)
    {
        this.Owner = owner;
        this.Source = source;
        this.Index = index;
        this.Name = source.Id ?? $"_unnamed{index}";
        this.IsValueInstance = source.Map.Find("value") is not null;
    }

    /// <summary>The type the attribute belongs to.</summary>
    public TypeDefinition Owner { get; }

    /// <summary>The attribute as the spec has it.</summary>
    public SpecAttribute Source { get; }

    /// <summary>Its place among the type's <c>seq</c> attributes or its instances.</summary>
    public int Index { get; }

    /// <summary>The attribute's <c>id</c>; <c>_unnamedN</c> for a <c>seq</c> attribute with none.</summary>
    public string Name { get; }

    /// <summary>Whether it is an instance rather than a <c>seq</c> attribute.</summary>
    public bool IsInstance => this.Source.Role == SpecAttributeRole.Instance;

    /// <summary>Whether it is a value instance: computed from an expression, read from nothing.</summary>
    public bool IsValueInstance { get; }

    /// <summary>Whether it has a place in the input: a <c>seq</c> attribute or a positioned instance.</summary>
    public bool HasPlace => !this.IsValueInstance;

    /// <summary>The slot the attribute's value is read by.</summary>
    public int Slot => Slots.Make(this.IsInstance ? Slots.Instance : Slots.Seq, this.Index);

    /// <summary>
    /// The type the attribute has for expressions: the element's type, an enum when it has one, an
    /// array when it repeats, <c>any</c> when a switch's cases do not agree. Worked out from the
    /// attribute's type keys alone - without compiling its expressions - so attributes whose
    /// expressions name each other do not wait on each other. Null only for a value instance
    /// whose own value, through a chain of other instances, depends on itself.
    /// </summary>
    public KsType? GetMemberType()
    {
        var known = Volatile.Read(ref this.memberType);
        if (known is not null)
        {
            return known;
        }

        var inProgress = resolving ??= [];
        if (inProgress.Contains(this))
        {
            return null;
        }

        inProgress.Add(this);
        try
        {
            known = AttributeCompiler.MemberTypeOf(this);
            Volatile.Write(ref this.memberType, known);
            return known;
        }
        finally
        {
            inProgress.Remove(this);
        }
    }

    /// <summary>The attribute compiled; never null, never throws: what could not be compiled is in <see cref="AttributePlan.Problem"/>.</summary>
    public AttributePlan GetPlan()
    {
        var known = Volatile.Read(ref this.plan);
        if (known is not null)
        {
            return known;
        }

        known = AttributeCompiler.Compile(this);
        Volatile.Write(ref this.plan, known);
        return known;
    }

    /// <summary>What the elements of this repeated attribute read of earlier elements of the same array; worked out once.</summary>
    public Repeats.LookBackInfo GetLookBack()
    {
        var known = Volatile.Read(ref this.lookBack);
        if (known is null)
        {
            known = Repeats.LookBackInfo.Of(this);
            Volatile.Write(ref this.lookBack, known);
        }

        return known;
    }

    /// <summary>The <c>value</c> expression of a value instance compiled in the type's scope, or why it did not compile.</summary>
    public ValueInstanceCompilation GetValueCompilation()
    {
        var known = Volatile.Read(ref this.valueCompilation);
        if (known is not null)
        {
            return known;
        }

        known = AttributeCompiler.CompileValue(this);
        Volatile.Write(ref this.valueCompilation, known);
        return known;
    }

    /// <summary>The size in bits of the attribute when every object has the same; null when it varies or is unknown.</summary>
    public long? StaticBits
    {
        get
        {
            if (!this.HasPlace)
            {
                return null;
            }

            var compiled = this.GetPlan();
            if (compiled.Problem is not null || compiled.If is not null || compiled.Element is null || compiled.Element.FixedBits < 0)
            {
                return null;
            }

            return compiled.Repeat switch
            {
                RepeatKind.None => compiled.Element.FixedBits,
                RepeatKind.Count when compiled.StaticCount >= 0 => compiled.StaticCount * compiled.Element.FixedBits,
                _ => null,
            };
        }
    }

    /// <summary>The attribute's name.</summary>
    public override string ToString() => this.Name;
}

/// <summary>A value instance's expression compiled, or why it did not.</summary>
/// <param name="Expression">The expression; null when it did not compile.</param>
/// <param name="Problem">Why it did not; null when it did.</param>
internal sealed record ValueInstanceCompilation(KsExpression? Expression, SpecDiagnostic? Problem);
