using System;
using System.Collections.Generic;
using Ksyrt.Specs;

namespace Ksyrt.Types;

/// <summary>Asking a spec whether it is right, before any input is opened.</summary>
public static class KsSpecChecks
{
    /// <summary>
    /// Compiles every attribute and instance of every type of <paramref name="spec"/> now, and
    /// returns what is wrong - the errors of types, names and values that loading leaves to the
    /// first read of the attribute, such as a <c>size</c> that is a string, a type that does not
    /// exist, an argument of the wrong type or a case that cannot be compared with what a switch
    /// is on - and what the compiler would only warn about (<see cref="SpecSeverity.Warning"/>).
    /// Each diagnostic is at the key or expression at fault. Reads no input and does not change the
    /// spec; loading stays lazy and cheap, and this is what a host's "validate spec" button, or a
    /// test, calls. Problems found loading are not repeated: they are <see cref="KsySpec.Diagnostics"/>.
    /// The problems of imported specs follow the spec's own, each with the identity of the spec it is in
    /// (<see cref="SpecDiagnostic.Source"/>), as they do there.
    /// </summary>
    /// <param name="spec">The spec to check.</param>
    public static IReadOnlyList<SpecDiagnostic> Check(this KsySpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var found = SpecChecker.Run(CompiledSpec.For(spec));
        foreach (var imported in spec.Imports)
        {
            foreach (var problem in SpecChecker.Run(CompiledSpec.For(imported)))
            {
                found.Add(problem with { Source = imported.Identity });
            }
        }

        return found;
    }
}
