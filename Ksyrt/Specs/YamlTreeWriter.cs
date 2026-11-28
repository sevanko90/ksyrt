using System.IO;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Ksyrt.Specs;

/// <summary>
/// Writes <see cref="SpecNode"/>s as YAML through YamlDotNet's emitter, in the layout <c>.ksy</c>
/// files use: two-space indents, sequences indented under their key, no line wrapping, and
/// <c>\n</c> line ends on every platform, so the same spec writes the same bytes everywhere. Keys
/// stay in order and scalars keep their style; where a style cannot hold the text (a plain
/// scalar containing <c>: </c>, built in code), the emitter quotes it, which changes nothing a
/// plain scalar of that text could have meant. Comments are not part of the tree and are not
/// written.
/// </summary>
internal static class YamlTreeWriter
{
    public static void Write(SpecNode root, TextWriter output)
    {
        var settings = EmitterSettings.Default
            .WithBestIndent(2)
            .WithBestWidth(int.MaxValue)
            .WithIndentedSequences()
            .WithNewLine("\n");
        var emitter = new Emitter(output, settings);
        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart());
        Emit(emitter, root);
        emitter.Emit(new DocumentEnd(isImplicit: true));
        emitter.Emit(new StreamEnd());
    }

    private static void Emit(Emitter emitter, SpecNode node)
    {
        switch (node)
        {
            case SpecScalar scalar:
                emitter.Emit(ScalarOf(scalar));
                break;
            case SpecMap map:
                emitter.Emit(new MappingStart(AnchorName.Empty, TagName.Empty, isImplicit: true, map.IsFlow ? MappingStyle.Flow : MappingStyle.Block));
                foreach (var entry in map.Entries)
                {
                    emitter.Emit(ScalarOf(entry.Key));
                    Emit(emitter, entry.Content);
                }

                emitter.Emit(new MappingEnd());
                break;
            case SpecList list:
                emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, isImplicit: true, list.IsFlow ? SequenceStyle.Flow : SequenceStyle.Block));
                foreach (var element in list.Elements)
                {
                    Emit(emitter, element);
                }

                emitter.Emit(new SequenceEnd());
                break;
        }
    }

    private static Scalar ScalarOf(SpecScalar scalar)
    {
        var style = scalar.Style switch
        {
            SpecScalarStyle.SingleQuoted => ScalarStyle.SingleQuoted,
            SpecScalarStyle.DoubleQuoted => ScalarStyle.DoubleQuoted,
            SpecScalarStyle.Literal => ScalarStyle.Literal,
            SpecScalarStyle.Folded => ScalarStyle.Folded,
            _ => ScalarStyle.Plain,
        };

        // A plain scalar YAML would not read back as a string (a number, true) is always one
        // plain can hold; one that is text anyway may be quoted by the emitter if plain cannot
        // hold it. The exception is an empty null (a key with nothing after it), which the
        // emitter would quote into an empty string, so it is written as ~.
        var text = scalar.IsNull && scalar.Text.Length == 0 ? "~" : scalar.Text;
        return new Scalar(AnchorName.Empty, TagName.Empty, text, style, isPlainImplicit: true, isQuotedImplicit: true);
    }
}
