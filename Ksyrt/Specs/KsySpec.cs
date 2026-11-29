using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Ksyrt.Imports;

namespace Ksyrt.Specs;

/// <summary>
/// A <c>.ksy</c> spec, loaded from YAML or built in code: its <see cref="Document"/> (every key,
/// with its position), the <see cref="Root"/> type with its nested types, and the
/// <see cref="Diagnostics"/> found on the way. Loading never throws for a malformed spec: each
/// problem is a diagnostic at its line and column, and everything it does not touch still loads.
/// A spec is immutable, so it can be shared between threads and between the objects read with it.
/// </summary>
public sealed class KsySpec
{
    private KsySpec[] directImports = [];
    private KsySpec[]? allImports;

    private KsySpec(SpecMap document, SpecType root, IReadOnlyList<SpecDiagnostic> diagnostics, bool sawEnum)
    {
        this.LanguageSource = root.Meta?.KsVersion is not null ? KsLanguageSource.Declared : sawEnum ? KsLanguageSource.Inferred : KsLanguageSource.Assumed;
        this.Document = document;
        this.Root = root;
        this.Diagnostics = diagnostics;
    }

    /// <summary>
    /// The whole file as a positioned tree, keys in file order and <c>-</c> keys kept. Empty (with
    /// a diagnostic) when the file holds no document or its top level is not a map.
    /// </summary>
    public SpecMap Document { get; }

    /// <summary>The top-level type, named by <c>meta/id</c>, with its nested types under it.</summary>
    public SpecType Root { get; }

    /// <summary>The top-level <c>meta</c>, or null when the spec has none (a diagnostic).</summary>
    public SpecMeta? Meta => this.Root.Meta;

    /// <summary>
    /// Every problem found, in the order found; empty for a clean spec. The problems of imported
    /// specs follow the spec's own, each with the identity of the spec it is in
    /// (<see cref="SpecDiagnostic.Source"/>).
    /// </summary>
    public IReadOnlyList<SpecDiagnostic> Diagnostics { get; private set; }

    /// <summary>
    /// The specs <c>meta/imports</c> brought in, transitively and each once, in order of their
    /// <see cref="KsyImport.Identity"/>; empty for a spec with no imports, or loaded with no resolver.
    /// An imported spec's own <see cref="Imports"/> are its own.
    /// </summary>
    public IReadOnlyList<KsySpec> Imports
    {
        get
        {
            var known = Volatile.Read(ref this.allImports);
            if (known is null)
            {
                known = this.CollectImports();
                Volatile.Write(ref this.allImports, known);
            }

            return known;
        }
    }

    /// <summary>
    /// The language the spec is read as. Always <see cref="KsLanguage.V1"/> for now: a spec in 2.0's
    /// language loads with a <see cref="SpecProblem.UnsupportedLanguage"/> diagnostic and is read as 1.x.
    /// </summary>
    public KsLanguage Language => KsLanguage.V1;

    /// <summary>Where <see cref="Language"/> came from: <c>meta/ks-version</c>, the form of an enum, or the assumption that a spec is 1.x.</summary>
    public KsLanguageSource LanguageSource { get; }

    /// <summary>The identity the resolver gave this spec when it imported it; null for the spec that was loaded.</summary>
    public string? Identity { get; private set; }

    /// <summary>The specs <see cref="SpecOptions.OpaqueTypes"/> supplied, by the name they stand for; null when there were none.</summary>
    internal IReadOnlyDictionary<string, KsySpec>? OpaqueTypes { get; private set; }

    /// <summary>The imports this spec's own <c>meta/imports</c> named, in order.</summary>
    internal IReadOnlyList<KsySpec> DirectImports => this.directImports;

    /// <summary>
    /// Loads a spec from its YAML text. A spec is a few kilobytes read once, and YamlDotNet's
    /// parser reads characters, so text is the natural input; a host holding bytes uses
    /// <see cref="Load(Stream)"/>.
    /// </summary>
    /// <param name="yaml">The <c>.ksy</c> file's text.</param>
    public static KsySpec Load(string yaml) => Load(yaml, null);

    /// <summary>
    /// Loads a spec from its YAML text, finding its imports and opaque types as <paramref name="options"/> says.
    /// An import that cannot be found is a diagnostic at its entry; what was found is loaded, transitively,
    /// each file once, so a circular import loads both specs and stops.
    /// </summary>
    /// <param name="yaml">The <c>.ksy</c> file's text.</param>
    /// <param name="options">Where imports and opaque types come from; null for none.</param>
    public static KsySpec Load(string yaml, SpecOptions? options)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        using var reader = new StringReader(yaml);
        return Load(reader, options);
    }

    /// <summary>
    /// Loads a spec from a stream of its bytes: UTF-8, or UTF-16 or UTF-32 when the stream starts
    /// with a byte-order mark. The stream is read to its end and left open.
    /// </summary>
    /// <param name="ksy">The <c>.ksy</c> file's bytes.</param>
    public static KsySpec Load(Stream ksy) => Load(ksy, null);

    /// <summary>As <see cref="Load(Stream)"/>, finding imports and opaque types as <paramref name="options"/> says.</summary>
    /// <param name="ksy">The <c>.ksy</c> file's bytes.</param>
    /// <param name="options">Where imports and opaque types come from; null for none.</param>
    public static KsySpec Load(Stream ksy, SpecOptions? options)
    {
        ArgumentNullException.ThrowIfNull(ksy);
        using var reader = new StreamReader(ksy, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return Load(reader, options);
    }

    /// <summary>Loads a spec from a reader of its text, read to its end and not disposed.</summary>
    /// <param name="ksy">The <c>.ksy</c> file's text.</param>
    public static KsySpec Load(TextReader ksy) => Load(ksy, null);

    /// <summary>As <see cref="Load(TextReader)"/>, finding imports and opaque types as <paramref name="options"/> says.</summary>
    /// <param name="ksy">The <c>.ksy</c> file's text.</param>
    /// <param name="options">Where imports and opaque types come from; null for none.</param>
    public static KsySpec Load(TextReader ksy, SpecOptions? options)
    {
        ArgumentNullException.ThrowIfNull(ksy);
        var spec = Read(ksy);
        ImportLoader.Attach(spec, options);
        return spec;
    }

    /// <summary>Reads one spec, with no imports followed.</summary>
    internal static KsySpec Read(TextReader ksy)
    {
        var diagnostics = new List<SpecDiagnostic>();
        var document = YamlTreeReader.Read(ksy, diagnostics);
        return Structure(document, diagnostics);
    }

    /// <summary>
    /// Gives a spec its imports and what they said, once, while it is still being loaded and no one else
    /// can see it. Nothing changes it after <see cref="Load(TextReader, SpecOptions?)"/> returns.
    /// </summary>
    internal void Attach(string? identity, IReadOnlyList<KsySpec> direct, IReadOnlyList<SpecDiagnostic> found, IReadOnlyDictionary<string, KsySpec>? opaque)
    {
        this.Identity = identity;
        this.directImports = [.. direct];
        this.OpaqueTypes = opaque;
        if (found.Count > 0)
        {
            this.Diagnostics = [.. this.Diagnostics, .. found];
        }
    }

    /// <summary>Adds the diagnostics of every imported spec, each marked with where it is; called once on the loaded spec.</summary>
    internal void AddImportedDiagnostics()
    {
        var extra = new List<SpecDiagnostic>();
        foreach (var imported in this.Imports)
        {
            foreach (var diagnostic in imported.Diagnostics)
            {
                extra.Add(diagnostic with { Source = imported.Identity });
            }
        }

        if (extra.Count > 0)
        {
            this.Diagnostics = [.. this.Diagnostics, .. extra];
        }
    }

    /// <summary>
    /// Makes a spec from a tree built in code, with the same checks and diagnostics as a loaded
    /// file - and no positions. <see cref="SpecTypeBuilder"/> builds such a tree.
    /// </summary>
    /// <param name="document">The spec's top-level map.</param>
    public static KsySpec FromDocument(SpecMap document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Structure(document, []);
    }

    /// <summary>
    /// The spec as <c>.ksy</c> YAML, which loads back to a spec with the same content
    /// (<see cref="SameContent"/>). Keys keep their order and scalars their style; comments are
    /// not kept.
    /// </summary>
    public string ToYaml()
    {
        using var writer = new StringWriter();
        this.WriteYaml(writer);
        return writer.ToString();
    }

    /// <summary>Writes the spec as <c>.ksy</c> YAML to <paramref name="output"/> (see <see cref="ToYaml"/>).</summary>
    /// <param name="output">Where to write it; not flushed or disposed.</param>
    public void WriteYaml(TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        YamlTreeWriter.Write(this.Document, output);
    }

    /// <summary>
    /// Whether <paramref name="other"/> says the same as this spec: the same keys in the same
    /// order with the same scalars, ignoring positions and quoting that does not change meaning
    /// (<see cref="SpecNode.SameContent"/>).
    /// </summary>
    /// <param name="other">The spec to compare with.</param>
    public bool SameContent(KsySpec? other) => other is not null && this.Document.SameContent(other.Document);

    private KsySpec[] CollectImports()
    {
        var seen = new HashSet<KsySpec>(ReferenceEqualityComparer.Instance) { this };
        var found = new List<KsySpec>();
        var pending = new Stack<KsySpec>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            foreach (var next in pending.Pop().directImports)
            {
                if (seen.Add(next))
                {
                    found.Add(next);
                    pending.Push(next);
                }
            }
        }

        found.Sort(static (left, right) => string.CompareOrdinal(left.Identity, right.Identity));
        return [.. found];
    }

    private static KsySpec Structure(SpecNode? document, List<SpecDiagnostic> diagnostics)
    {
        var cutShort = diagnostics.Exists(static diagnostic => diagnostic.Problem == SpecProblem.YamlSyntax);
        var reader = new SpecStructureReader(diagnostics);
        var root = reader.ReadRoot(document, cutShort);
        return new KsySpec(root.Map, root, [.. diagnostics], reader.SawEnum);
    }
}
