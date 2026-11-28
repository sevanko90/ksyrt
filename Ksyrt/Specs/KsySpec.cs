using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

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
    private KsySpec(SpecMap document, SpecType root, IReadOnlyList<SpecDiagnostic> diagnostics)
    {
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

    /// <summary>Every problem found, in the order found; empty for a clean spec.</summary>
    public IReadOnlyList<SpecDiagnostic> Diagnostics { get; }

    /// <summary>
    /// Loads a spec from its YAML text. A spec is a few kilobytes read once, and YamlDotNet's
    /// parser reads characters, so text is the natural input; a host holding bytes uses
    /// <see cref="Load(Stream)"/>.
    /// </summary>
    /// <param name="yaml">The <c>.ksy</c> file's text.</param>
    public static KsySpec Load(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        using var reader = new StringReader(yaml);
        return Load(reader);
    }

    /// <summary>
    /// Loads a spec from a stream of its bytes: UTF-8, or UTF-16 or UTF-32 when the stream starts
    /// with a byte-order mark. The stream is read to its end and left open.
    /// </summary>
    /// <param name="ksy">The <c>.ksy</c> file's bytes.</param>
    public static KsySpec Load(Stream ksy)
    {
        ArgumentNullException.ThrowIfNull(ksy);
        using var reader = new StreamReader(ksy, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return Load(reader);
    }

    /// <summary>Loads a spec from a reader of its text, read to its end and not disposed.</summary>
    /// <param name="ksy">The <c>.ksy</c> file's text.</param>
    public static KsySpec Load(TextReader ksy)
    {
        ArgumentNullException.ThrowIfNull(ksy);
        var diagnostics = new List<SpecDiagnostic>();
        var document = YamlTreeReader.Read(ksy, diagnostics);
        return Structure(document, diagnostics);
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

    private static KsySpec Structure(SpecNode? document, List<SpecDiagnostic> diagnostics)
    {
        var cutShort = diagnostics.Exists(static diagnostic => diagnostic.Problem == SpecProblem.YamlSyntax);
        var root = new SpecStructureReader(diagnostics).ReadRoot(document, cutShort);
        return new KsySpec(root.Map, root, [.. diagnostics]);
    }
}
