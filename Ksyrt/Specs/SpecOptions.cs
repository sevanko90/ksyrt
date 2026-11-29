using System.Collections.Generic;
using Ksyrt.Imports;

namespace Ksyrt.Specs;

/// <summary>
/// What loading a spec may need from its host: where its imports are, and the specs behind the
/// types it leaves opaque. Immutable, so one instance may be shared by any number of loads.
/// </summary>
public sealed class SpecOptions
{
    /// <summary>
    /// Finds the specs <c>meta/imports</c> names; null for none, in which case every import is a
    /// <see cref="SpecProblem.ImportNotFound"/> diagnostic at its entry.
    /// </summary>
    public IKsyImportResolver? ImportResolver { get; init; }

    /// <summary>
    /// For a spec with <c>ks-opaque-types: true</c>, a type name it defines nowhere and imports
    /// nowhere is opaque: Kaitai leaves it to hand-written code, and Ksyrt takes it from here, the spec
    /// whose top-level type it is (with its parameters), by the name the opaque type is used by. A name with
    /// no entry fails the attribute that uses it. Null for none.
    /// </summary>
    public IReadOnlyDictionary<string, KsySpec>? OpaqueTypes { get; init; }
}
