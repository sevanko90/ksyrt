using System;
using System.Collections.Generic;
using Ksyrt.Repeats;
using Ksyrt.Specs;
using Ksyrt.Types;

namespace Ksyrt.Tree;

/// <summary>One repeated attribute of a spec and how its elements are found.</summary>
/// <param name="TypePath">The type the attribute is in: the spec's top-level type's name, then nested types joined by <c>::</c>.</param>
/// <param name="Name">The attribute's name.</param>
/// <param name="Access">How its elements are found.</param>
/// <param name="LookBack">What an element needs from earlier elements of the same array.</param>
public readonly record struct KsRepeatReport(string TypePath, string Name, RepeatAccess Access, LookBackKind LookBack);

/// <summary>Asking a spec how its repeats are read, before any input is opened.</summary>
public static class KsRepeatAnalysis
{
    /// <summary>
    /// Every repeated <c>seq</c> attribute and instance of <paramref name="spec"/>, by type path and
    /// name, in the order the types and attributes are written: how its elements are found
    /// (<see cref="RepeatAccess"/>) and what they need of earlier ones (<see cref="LookBackKind"/>).
    /// Reads no input. An attribute that does not compile is reported as a full-parse walk.
    /// A positioned instance that reaches a table through <c>pos:</c> is not a repeat and is not listed unless it repeats itself.
    /// </summary>
    /// <param name="spec">The spec to analyse.</param>
    public static IReadOnlyList<KsRepeatReport> AnalyseRepeats(this KsySpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var found = new List<KsRepeatReport>();
        var compiled = CompiledSpec.For(spec);
        Visit(compiled.Root, compiled.Root.Name, found);
        return found;
    }

    private static void Visit(TypeDefinition type, string path, List<KsRepeatReport> into)
    {
        foreach (var attribute in type.Seq)
        {
            Report(attribute, path, into);
        }

        foreach (var attribute in type.Instances)
        {
            Report(attribute, path, into);
        }

        foreach (var inner in type.Nested)
        {
            Visit(inner, path + "::" + inner.Name, into);
        }
    }

    private static void Report(Attributes.AttributeDefinition attribute, string path, List<KsRepeatReport> into)
    {
        if (attribute.IsValueInstance)
        {
            return;
        }

        var plan = attribute.GetPlan();
        if (plan.Repeat != Attributes.RepeatKind.None)
        {
            into.Add(new KsRepeatReport(path, attribute.Name, RepeatAnalysis.AccessOf(plan), attribute.GetLookBack().Kind));
        }
    }
}
