using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Streams;
using Ksyrt.Specs;

namespace Ksyrt.Types;

/// <summary>
/// A <see cref="KsySpec"/> resolved for reading: its types as <see cref="TypeDefinition"/>s,
/// which know their attributes, enums and what names mean. Made once per loaded spec and kept
/// for as long as the spec is, so opening the same spec over any number of inputs compiles
/// each attribute at most once (and only the attributes something looks at).
/// </summary>
internal sealed class CompiledSpec
{
    private static readonly ConditionalWeakTable<KsySpec, CompiledSpec> Cache = new();

    private Dictionary<TypeDefinition, List<AttributeDefinition>>? usages;
    private string? fingerprint;

    private CompiledSpec(KsySpec source)
    {
        this.Source = source;
        this.HasImports = source.Meta?.Imports.Count > 0;
        this.Root = new TypeDefinition(this, source.Root, null);
    }

    /// <summary>The spec this was made from.</summary>
    public KsySpec Source { get; }

    /// <summary>The top-level type.</summary>
    public TypeDefinition Root { get; }

    /// <summary>Whether the spec names imports in its <c>meta</c>.</summary>
    public bool HasImports { get; }

    /// <summary>
    /// The top-level type of the imported spec whose <c>meta/id</c> is <paramref name="name"/>, or, when
    /// the spec has <c>ks-opaque-types</c>, the one the host supplied for that name; null when there is none.
    /// What Kaitai's compiler finds in its table of every spec loaded, so an import's own imports are visible too.
    /// </summary>
    /// <param name="name">The first name of a type reference.</param>
    public TypeDefinition? FindExternalType(string name)
    {
        foreach (var imported in this.Source.Imports)
        {
            if (string.Equals(imported.Root.Name, name, StringComparison.Ordinal))
            {
                return For(imported).Root;
            }
        }

        return this.Source.Meta?.KsOpaqueTypes == true && this.Source.OpaqueTypes is { } opaque && opaque.TryGetValue(name, out var supplied)
            ? For(supplied).Root
            : null;
    }

    /// <summary>A SHA-256 of the spec as <c>ToYaml</c> writes it, then each import's identity and YAML in identity order, in hex; worked out once. A snapshot made before an import changed is not adopted.</summary>
    public string Fingerprint
    {
        get
        {
            var known = Volatile.Read(ref this.fingerprint);
            if (known is null)
            {
                known = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(this.FingerprintText())));
                Volatile.Write(ref this.fingerprint, known);
            }

            return known;
        }
    }

    private string FingerprintText()
    {
        var text = new System.Text.StringBuilder(this.Source.ToYaml());
        foreach (var imported in this.Source.Imports)
        {
            text.Append('\n').Append(imported.Identity).Append('\n').Append(imported.ToYaml());
        }

        return text.ToString();
    }

    /// <summary>The compiled form of <paramref name="spec"/>, made on first use and kept with it.</summary>
    public static CompiledSpec For(KsySpec spec) => Cache.GetValue(spec, static loaded => new CompiledSpec(loaded));

    /// <summary>Every type of the spec, the top-level one first, nested ones after the type that holds them.</summary>
    public IEnumerable<TypeDefinition> AllTypes()
    {
        var pending = new Stack<TypeDefinition>();
        pending.Push(this.Root);
        while (pending.Count > 0)
        {
            var type = pending.Pop();
            yield return type;
            for (var i = type.Nested.Count - 1; i >= 0; i--)
            {
                pending.Push(type.Nested[i]);
            }
        }
    }

    /// <summary>
    /// Compiles every attribute and reports what is wrong with each: a problem that stops it
    /// being placed, or a feature it uses that is not supported yet. What the reading of a spec
    /// finds lazily, one attribute at a time, found all at once.
    /// </summary>
    public IReadOnlyList<(AttributeDefinition Attribute, KsError Error)> Check()
    {
        var found = new List<(AttributeDefinition, KsError)>();
        foreach (var type in this.AllTypes())
        {
            if (type.Source.Meta?.Encoding is { } encoding && KsEncoding.Find(encoding) is null && type.Seq.Count + type.Instances.Count > 0)
            {
                found.Add(((type.Seq.Count > 0 ? type.Seq[0] : type.Instances[0]), KsError.Spec($"The encoding '{encoding}' of 'meta/encoding' is not known.")));
            }

            foreach (var attribute in type.Seq)
            {
                Check(attribute, found);
            }

            foreach (var attribute in type.Instances)
            {
                Check(attribute, found);
            }
        }

        return found;
    }

    /// <summary>What <c>_parent</c> is in <paramref name="type"/>; see <see cref="TypeDefinition.GetParentType"/>.</summary>
    public KsType? ParentTypeOf(TypeDefinition type)
    {
        var holders = new List<TypeDefinition>();
        var unknown = false;
        if (this.Usages().TryGetValue(type, out var attributes))
        {
            foreach (var attribute in attributes)
            {
                var map = attribute.Source.Map;
                if (map.Find("parent") is not SpecScalar parent)
                {
                    AddDistinct(holders, attribute.Owner);
                    continue;
                }

                if (parent.TryGetBoolean(out var flag))
                {
                    if (flag)
                    {
                        AddDistinct(holders, attribute.Owner);
                    }

                    continue;
                }

                var scope = new AttributeScope(attribute.Owner, map.Find("repeat") is not null);
                var compiled = KsExpression.Compile(parent.Text, scope);
                if (compiled.Expression?.ResultType is { Kind: KsTypeKind.UserType } resultType)
                {
                    AddDistinct(holders, (TypeDefinition)resultType.UserType!);
                }
                else
                {
                    unknown = true;
                }
            }
        }

        if (holders.Count == 0)
        {
            return unknown ? KsType.Any : null;
        }

        return holders.Count == 1 && !unknown ? KsType.UserTypeOf(holders[0]) : KsType.Any;
    }

    private static void AddDistinct(List<TypeDefinition> list, TypeDefinition type)
    {
        if (!list.Contains(type))
        {
            list.Add(type);
        }
    }

    private static void Check(AttributeDefinition attribute, List<(AttributeDefinition, KsError)> found)
    {
        var plan = attribute.GetPlan();
        if (plan.Problem is not null)
        {
            found.Add((attribute, plan.Problem));
        }

        if (plan.Unsupported is not null)
        {
            found.Add((attribute, plan.Unsupported));
        }

        if (plan.Element?.EncodingProblem is { } encodingProblem)
        {
            found.Add((attribute, KsError.Spec(encodingProblem)));
        }
    }

    /// <summary>For each type, the attributes that hold it - which is what makes the types of its <c>_parent</c>.</summary>
    private Dictionary<TypeDefinition, List<AttributeDefinition>> Usages()
    {
        var known = Volatile.Read(ref this.usages);
        if (known is not null)
        {
            return known;
        }

        known = [];
        foreach (var type in this.AllTypes())
        {
            foreach (var attribute in type.Seq)
            {
                Collect(attribute, known);
            }

            foreach (var attribute in type.Instances)
            {
                Collect(attribute, known);
            }
        }

        Volatile.Write(ref this.usages, known);
        return known;
    }

    private static void Collect(AttributeDefinition attribute, Dictionary<TypeDefinition, List<AttributeDefinition>> into)
    {
        switch (attribute.Source.Map.Find("type"))
        {
            case SpecScalar reference:
                Add(attribute, reference.Text, into);
                break;
            case SpecMap { } switched when switched.Find("cases") is SpecMap cases:
                foreach (var entry in cases.Entries)
                {
                    if (entry.Content is SpecScalar caseType)
                    {
                        Add(attribute, caseType.Text, into);
                    }
                }

                break;
        }
    }

    private static void Add(AttributeDefinition attribute, string text, Dictionary<TypeDefinition, List<AttributeDefinition>> into)
    {
        var parsed = ExpressionParser.ParseReference(text);
        if (!parsed.Succeeded || attribute.Owner.LookUpType(parsed.Path) is not { } user)
        {
            return;
        }

        if (!into.TryGetValue(user, out var list))
        {
            into[user] = list = [];
        }

        if (!list.Contains(attribute))
        {
            list.Add(attribute);
        }
    }
}
