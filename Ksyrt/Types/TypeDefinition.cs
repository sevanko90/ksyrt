using System;
using System.Collections.Generic;
using System.Threading;
using Ksyrt.Attributes;
using Ksyrt.Expressions;
using Ksyrt.Specs;

namespace Ksyrt.Types;

/// <summary>
/// A user type of a compiled spec: its attributes, instances, parameters, enums and nested
/// types, and what a name means inside it. It is what the expression checker sees of a type
/// (<see cref="IExpressionUserType"/>), so two <see cref="KsType"/>s are the same user type
/// exactly when they hold the same definition.
///
/// <para>Built whole and eagerly but shallowly - names, slots, who contains whom - and filled in
/// lazily: an attribute's type is worked out when something asks for it, and its expressions are
/// compiled when it is first placed. Everything lazy is a pure function of the spec, published
/// once, so two threads asking at once can only do the work twice.</para>
/// </summary>
internal sealed class TypeDefinition : IExpressionUserType
{
    [ThreadStatic]
    private static List<TypeDefinition>? sizing;

    [ThreadStatic]
    private static List<TypeDefinition>? findingParents;

    private readonly AttributeDefinition[] seq;
    private readonly AttributeDefinition[] instances;
    private readonly ParamDefinition[] parameters;
    private readonly EnumDefinition[] enums;
    private readonly TypeDefinition[] nested;
    private KsType? parentType;
    private bool parentTypeKnown;
    private EndianPlan? endian;
    private long staticBitSize = Unknown;
    private int[]? firstReaders;

    private const long Unknown = long.MinValue;
    private const long NotStatic = long.MinValue + 1;

    public TypeDefinition(CompiledSpec compiled, SpecType source, TypeDefinition? lexicalParent)
    {
        this.Compiled = compiled;
        this.Source = source;
        this.LexicalParent = lexicalParent;

        this.seq = new AttributeDefinition[source.Seq.Count];
        for (var i = 0; i < this.seq.Length; i++)
        {
            this.seq[i] = new AttributeDefinition(this, source.Seq[i], i);
        }

        this.instances = new AttributeDefinition[source.Instances.Count];
        for (var i = 0; i < this.instances.Length; i++)
        {
            this.instances[i] = new AttributeDefinition(this, source.Instances[i], i);
        }

        this.parameters = new ParamDefinition[source.Params.Count];
        for (var i = 0; i < this.parameters.Length; i++)
        {
            this.parameters[i] = new ParamDefinition(this, source.Params[i], i);
        }

        this.enums = new EnumDefinition[source.Enums.Count];
        for (var i = 0; i < this.enums.Length; i++)
        {
            this.enums[i] = new EnumDefinition(source.Enums[i]);
        }

        this.nested = new TypeDefinition[source.Types.Count];
        for (var i = 0; i < this.nested.Length; i++)
        {
            this.nested[i] = new TypeDefinition(compiled, source.Types[i], this);
        }
    }

    /// <summary>The spec this type is part of.</summary>
    public CompiledSpec Compiled { get; }

    /// <summary>The type as the spec has it.</summary>
    public SpecType Source { get; }

    /// <summary>The type this one is written inside; null for the top-level type.</summary>
    public TypeDefinition? LexicalParent { get; }

    /// <inheritdoc/>
    public string Name => this.Source.Name;

    /// <summary>The <c>seq</c> attributes, in order.</summary>
    public IReadOnlyList<AttributeDefinition> Seq => this.seq;

    /// <summary>The instances, in file order.</summary>
    public IReadOnlyList<AttributeDefinition> Instances => this.instances;

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<ParamDefinition> Params => this.parameters;

    /// <summary>The enums declared in this type.</summary>
    public IReadOnlyList<EnumDefinition> Enums => this.enums;

    /// <summary>The types declared in this type.</summary>
    public IReadOnlyList<TypeDefinition> Nested => this.nested;

    /// <inheritdoc/>
    public long? StaticBitSize
    {
        get
        {
            var known = Volatile.Read(ref this.staticBitSize);
            if (known == Unknown)
            {
                known = this.ComputeStaticBitSize();
                Volatile.Write(ref this.staticBitSize, known);
            }

            return known == NotStatic ? null : known;
        }
    }

    /// <summary>
    /// The default text encoding for <c>str</c> attributes that give none: the nearest
    /// <c>meta/encoding</c> of this type or the types it is written inside; null when there is none.
    /// </summary>
    public string? DefaultEncoding
    {
        get
        {
            for (var type = this; type is not null; type = type.LexicalParent)
            {
                if (type.Source.Meta?.Encoding is { } encoding)
                {
                    return encoding;
                }
            }

            return null;
        }
    }

    /// <summary>Whether bit-sized integers without <c>le</c> or <c>be</c> read least significant bit first: the nearest <c>meta/bit-endian</c>, big by default.</summary>
    public bool BitsAreLittleEndian
    {
        get
        {
            for (var type = this; type is not null; type = type.LexicalParent)
            {
                if (type.Source.Meta?.BitEndian is { } order)
                {
                    return order == SpecByteOrder.Little;
                }
            }

            return false;
        }
    }

    /// <summary>How numbers without <c>le</c> or <c>be</c> are read in this type: the nearest <c>meta/endian</c>.</summary>
    public EndianPlan Endianness
    {
        get
        {
            var plan = Volatile.Read(ref this.endian);
            if (plan is null)
            {
                plan = EndianPlan.Build(this);
                Volatile.Write(ref this.endian, plan);
            }

            return plan;
        }
    }

    /// <summary>The attribute, instance or parameter called <paramref name="name"/> and its slot, as expressions in this type see it.</summary>
    public bool TryResolveMember(string name, out KsNameBinding binding)
    {
        for (var i = 0; i < this.seq.Length; i++)
        {
            if (string.Equals(this.seq[i].Name, name, StringComparison.Ordinal))
            {
                var type = this.seq[i].GetMemberType();
                binding = type is null
                    ? default
                    : new KsNameBinding(type, Slots.Make(Slots.Seq, i), Slots.Make(Slots.SeqSize, i));
                return type is not null;
            }
        }

        for (var i = 0; i < this.instances.Length; i++)
        {
            if (string.Equals(this.instances[i].Name, name, StringComparison.Ordinal))
            {
                var type = this.instances[i].GetMemberType();
                binding = type is null
                    ? default
                    : new KsNameBinding(type, Slots.Make(Slots.Instance, i), this.instances[i].HasPlace ? Slots.Make(Slots.InstanceSize, i) : -1);
                return type is not null;
            }
        }

        for (var i = 0; i < this.parameters.Length; i++)
        {
            if (string.Equals(this.parameters[i].Name, name, StringComparison.Ordinal))
            {
                binding = new KsNameBinding(this.parameters[i].GetParamType(), Slots.Make(Slots.Param, i));
                return true;
            }
        }

        switch (name)
        {
            case "_io":
                binding = new KsNameBinding(KsType.Stream, Slots.Io);
                return true;
            case "_root":
                binding = new KsNameBinding(KsType.UserTypeOf(this.Compiled.Root), Slots.Root);
                return true;
            case "_parent":
                var parent = this.GetParentType();
                binding = parent is null ? default : new KsNameBinding(parent, Slots.Parent);
                return parent is not null;
            case "_is_le":
                binding = new KsNameBinding(KsType.Boolean, Slots.IsLittleEndian);
                return this.Endianness.IsSwitched;
            case "_sizeof":
                binding = new KsNameBinding(KsType.Integer, Slots.SelfSize);
                return true;
        }

        binding = default;
        return false;
    }

    /// <summary>
    /// The type <paramref name="path"/> names as Kaitai searches for it from here: the first
    /// name among this type's own nested types, then this type's own name, then the same
    /// in each type this one is written inside; later names through the nested types of what
    /// was found. Null when there is none.
    /// </summary>
    public TypeDefinition? LookUpType(IReadOnlyList<string> path)
    {
        for (var scope = this; scope is not null; scope = scope.LexicalParent)
        {
            var found = scope.FindNested(path[0]);
            if (found is null && string.Equals(scope.Name, path[0], StringComparison.Ordinal))
            {
                found = scope;
            }

            if (found is null)
            {
                continue;
            }

            // Kaitai searches for each later name the way it did for the first - from the type found,
            // outwards - so a path may name a type that is a sibling of one it passes through.
            for (var i = 1; i < path.Count && found is not null; i++)
            {
                found = found.LookUpType([path[i]]);
            }

            return found;
        }

        return null;
    }

    /// <summary>The enum <paramref name="path"/> names, searched for from here as Kaitai does; null when there is none.</summary>
    public EnumDefinition? LookUpEnum(IReadOnlyList<string> path)
    {
        if (path.Count > 1)
        {
            var owner = this.LookUpType(new ArraySegment<string>([.. path], 0, path.Count - 1));
            return owner?.FindEnum(path[^1]);
        }

        for (var scope = this; scope is not null; scope = scope.LexicalParent)
        {
            if (scope.FindEnum(path[0]) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>The nested type called <paramref name="name"/>, or null.</summary>
    public TypeDefinition? FindNested(string name)
    {
        foreach (var type in this.nested)
        {
            if (string.Equals(type.Name, name, StringComparison.Ordinal))
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>The enum called <paramref name="name"/> declared in this type, or null.</summary>
    public EnumDefinition? FindEnum(string name)
    {
        foreach (var definition in this.enums)
        {
            if (string.Equals(definition.Name, name, StringComparison.Ordinal))
            {
                return definition;
            }
        }

        return null;
    }

    /// <summary>The enum <paramref name="source"/> became, from this type or one it is written inside.</summary>
    public EnumDefinition? DefinitionOf(SpecEnum source)
    {
        foreach (var definition in this.enums)
        {
            if (ReferenceEquals(definition.Source, source))
            {
                return definition;
            }
        }

        return null;
    }

    /// <summary>The attribute or instance called <paramref name="name"/>, or null.</summary>
    public AttributeDefinition? FindAttribute(string name)
    {
        foreach (var attribute in this.seq)
        {
            if (string.Equals(attribute.Name, name, StringComparison.Ordinal))
            {
                return attribute;
            }
        }

        foreach (var attribute in this.instances)
        {
            if (string.Equals(attribute.Name, name, StringComparison.Ordinal))
            {
                return attribute;
            }
        }

        return null;
    }

    /// <summary>
    /// What <c>_parent</c> is in this type: the one type that holds it as an attribute, <c>any</c>
    /// when several do (or one overrides the parent with an expression of no single type), and null
    /// when nothing does - the top-level type, whose <c>_parent</c> is a type error.
    /// </summary>
    public KsType? GetParentType()
    {
        if (Volatile.Read(ref this.parentTypeKnown))
        {
            return this.parentType;
        }

        var inProgress = findingParents ??= [];
        if (inProgress.Contains(this))
        {
            return KsType.Any;
        }

        inProgress.Add(this);
        try
        {
            var found = this.Compiled.ParentTypeOf(this);
            this.parentType = found;
            Volatile.Write(ref this.parentTypeKnown, true);
            return found;
        }
        finally
        {
            inProgress.Remove(this);
        }
    }

    /// <summary>
    /// The first <c>seq</c> attribute that needs the instance at <paramref name="instanceIndex"/>,
    /// directly in one of its expressions or through other instances those read; -1 when no attribute
    /// does. It decides where the stream is for <c>_io.pos</c> in an instance's expressions: Kaitai's
    /// parsers read an instance when first asked, and a <c>seq</c> that asks for it
    /// (<c>repeat-expr: count</c> where <c>count</c> is an instance) asks while it is being read, at
    /// that attribute; an instance nothing in the sequence needs is read after the sequence, at its end.
    /// A function of the spec alone, so it does not depend on the order things are read in.
    /// </summary>
    public int FirstSeqReaderOf(int instanceIndex)
    {
        var known = Volatile.Read(ref this.firstReaders);
        if (known is null)
        {
            known = new int[this.instances.Length];
            Array.Fill(known, -1);
            for (var k = 0; k < this.seq.Length; k++)
            {
                var seen = new HashSet<int>();
                var pending = new Stack<AttributePlan>();
                pending.Push(this.seq[k].GetPlan());
                while (pending.Count > 0)
                {
                    foreach (var expression in pending.Pop().AllExpressions())
                    {
                        foreach (var slot in expression.NamesRead())
                        {
                            if (Slots.KindOf(slot) == Slots.Instance && Slots.IndexOf(slot) < this.instances.Length && seen.Add(slot))
                            {
                                var reached = Slots.IndexOf(slot);
                                if (known[reached] < 0)
                                {
                                    known[reached] = k;
                                }

                                pending.Push(this.instances[reached].GetPlan());
                            }
                        }
                    }
                }
            }

            Volatile.Write(ref this.firstReaders, known);
        }

        return instanceIndex < known.Length ? known[instanceIndex] : -1;
    }

    /// <summary>The same type's name, for messages.</summary>
    public override string ToString() => this.Name;

    private long ComputeStaticBitSize()
    {
        var inProgress = sizing ??= [];
        if (inProgress.Contains(this))
        {
            return NotStatic;
        }

        inProgress.Add(this);
        try
        {
            long total = 0;
            foreach (var attribute in this.seq)
            {
                if (attribute.StaticBits is not { } bits)
                {
                    return NotStatic;
                }

                total += bits;
            }

            return total;
        }
        finally
        {
            inProgress.Remove(this);
        }
    }
}
