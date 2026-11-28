using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Ksyrt.Specs;

/// <summary>
/// Reads YAML text into <see cref="SpecNode"/>s from YamlDotNet's parsing events - the
/// event-level API rather than its object model or its deserializer. The deserializer works by
/// reflection, which trimming and AOT cannot see; the object model (<c>YamlStream</c>) keeps keys
/// in a dictionary, so a duplicate key throws instead of being reported, and builds a tree of its
/// own that would only be copied into this one. The events give positions, styles and file order
/// directly, and a syntax error part-way keeps everything read before it.
/// </summary>
internal static class YamlTreeReader
{
    /// <summary>
    /// Reads the first YAML document of <paramref name="text"/>. Returns its root node, or null
    /// for a stream with no document (an empty file, or a syntax error before the first node).
    /// Problems go to <paramref name="diagnostics"/>; nothing is thrown for malformed YAML.
    /// </summary>
    public static SpecNode? Read(TextReader text, List<SpecDiagnostic> diagnostics)
    {
        var reading = new Reading(diagnostics);
        var parser = new Parser(text);
        try
        {
            while (parser.MoveNext())
            {
                if (!reading.Accept(parser.Current!))
                {
                    break;
                }
            }
        }
        catch (YamlException error)
        {
            diagnostics.Add(new SpecDiagnostic(
                SpecProblem.YamlSyntax, PositionOf(error.Start), MessageOf(error)));
            reading.CloseEverythingOpen();
        }

        return reading.Root;
    }

    private static SpecPosition PositionOf(Mark mark) => new((int)mark.Line, (int)mark.Column);

    /// <summary>YamlDotNet prefixes its message with both marks, which the diagnostic carries already.</summary>
    private static string MessageOf(YamlException error)
    {
        var message = error.Message;
        var afterMarks = message.IndexOf("): ", StringComparison.Ordinal);
        return afterMarks >= 0 && message.StartsWith("(Line", StringComparison.Ordinal)
            ? message[(afterMarks + 3)..]
            : message;
    }

    private static SpecScalarStyle StyleOf(ScalarStyle style) => style switch
    {
        ScalarStyle.SingleQuoted => SpecScalarStyle.SingleQuoted,
        ScalarStyle.DoubleQuoted => SpecScalarStyle.DoubleQuoted,
        ScalarStyle.Literal => SpecScalarStyle.Literal,
        ScalarStyle.Folded => SpecScalarStyle.Folded,
        _ => SpecScalarStyle.Plain,
    };

    /// <summary>The state of one read: the containers still open, innermost last.</summary>
    private sealed class Reading(List<SpecDiagnostic> diagnostics)
    {
        private readonly List<OpenContainer> open = [];
        private Dictionary<string, SpecNode>? anchored;
        private int documents;
        private bool closingAfterError;

        public SpecNode? Root { get; private set; }

        /// <summary>Takes one event; false when reading should stop.</summary>
        public bool Accept(ParsingEvent parsed)
        {
            switch (parsed)
            {
                case DocumentStart:
                    if (++this.documents > 1)
                    {
                        diagnostics.Add(new SpecDiagnostic(
                            SpecProblem.UnsupportedYaml,
                            PositionOf(parsed.Start),
                            "A .ksy file holds one YAML document; this one and any after it are ignored."));
                        return false;
                    }

                    break;
                case Scalar scalar:
                    var node = new SpecScalar(scalar.Value, StyleOf(scalar.Style), PositionOf(scalar.Start));
                    this.Remember(scalar.Anchor, node);
                    this.Deliver(node);
                    break;
                case MappingStart mapping:
                    this.open.Add(new OpenContainer(
                        PositionOf(mapping.Start), mapping.Style == MappingStyle.Flow, mapping.Anchor, isMap: true));
                    break;
                case SequenceStart sequence:
                    this.open.Add(new OpenContainer(
                        PositionOf(sequence.Start), sequence.Style == SequenceStyle.Flow, sequence.Anchor, isMap: false));
                    break;
                case MappingEnd or SequenceEnd:
                    this.CloseInnermost();
                    break;
                case AnchorAlias alias:
                    if (this.anchored is not null && this.anchored.TryGetValue(alias.Value.Value, out var target))
                    {
                        this.Deliver(target);
                    }
                    else
                    {
                        diagnostics.Add(new SpecDiagnostic(
                            SpecProblem.UnsupportedYaml,
                            PositionOf(alias.Start),
                            $"The alias '*{alias.Value.Value}' names no anchor defined before it."));
                        this.Deliver(new SpecScalar(string.Empty, SpecScalarStyle.Plain, PositionOf(alias.Start)));
                    }

                    break;
            }

            return true;
        }

        /// <summary>After a syntax error: keeps what each open container holds so far.</summary>
        public void CloseEverythingOpen()
        {
            this.closingAfterError = true;
            while (this.open.Count > 0)
            {
                this.CloseInnermost();
            }
        }

        private void CloseInnermost()
        {
            var container = this.open[^1];
            this.open.RemoveAt(this.open.Count - 1);
            SpecNode node = container.IsMap
                ? SpecMap.FromUniqueEntries([.. container.Entries], container.Position, container.IsFlow)
                : new SpecList(container.Elements, container.Position, container.IsFlow);
            this.Remember(container.Anchor, node);
            this.Deliver(node);
        }

        private void Remember(AnchorName anchor, SpecNode node)
        {
            if (!anchor.IsEmpty)
            {
                this.anchored ??= new Dictionary<string, SpecNode>(StringComparer.Ordinal);
                this.anchored[anchor.Value] = node;
            }
        }

        private void Deliver(SpecNode node)
        {
            if (this.open.Count == 0)
            {
                this.Root ??= node;
                return;
            }

            var container = this.open[^1];
            if (!container.IsMap)
            {
                container.Elements.Add(node);
                return;
            }

            if (container.PendingKey is not null)
            {
                container.Entries.Add(new SpecMapEntry(container.PendingKey, node));
                container.PendingKey = null;
                return;
            }

            if (container.DroppingNext)
            {
                container.DroppingNext = false;
                return;
            }

            if (this.closingAfterError)
            {
                // A container cut short by the error, in a key's place: it has no value to pair with.
                return;
            }

            if (node is not SpecScalar key)
            {
                diagnostics.Add(new SpecDiagnostic(
                    SpecProblem.UnsupportedYaml,
                    node.Position,
                    "A key must be a scalar; this entry is ignored."));
                container.DroppingNext = true;
                return;
            }

            if (!container.AddKey(key.Text))
            {
                diagnostics.Add(new SpecDiagnostic(
                    SpecProblem.DuplicateKey,
                    key.Position,
                    $"The key '{key.Text}' appears more than once in this map; only the first is kept."));
                container.DroppingNext = true;
                return;
            }

            container.PendingKey = key;
        }
    }

    /// <summary>A map or list whose end has not been read yet.</summary>
    private sealed class OpenContainer(SpecPosition position, bool isFlow, AnchorName anchor, bool isMap)
    {
        private const int ScanLimit = 8;

        private HashSet<string>? keys;

        public SpecPosition Position { get; } = position;

        public bool IsFlow { get; } = isFlow;

        public AnchorName Anchor { get; } = anchor;

        public bool IsMap { get; } = isMap;

        public List<SpecMapEntry> Entries { get; } = [];

        public List<SpecNode> Elements { get; } = [];

        /// <summary>A map's key, read and waiting for its node.</summary>
        public SpecScalar? PendingKey { get; set; }

        /// <summary>The next node is the value of a key that was rejected, and is dropped with it.</summary>
        public bool DroppingNext { get; set; }

        /// <summary>Whether <paramref name="key"/> is new to this map; linear while small, hashed after.</summary>
        public bool AddKey(string key)
        {
            if (this.keys is not null)
            {
                return this.keys.Add(key);
            }

            foreach (var entry in this.Entries)
            {
                if (string.Equals(entry.Key.Text, key, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (this.Entries.Count >= ScanLimit)
            {
                this.keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in this.Entries)
                {
                    this.keys.Add(entry.Key.Text);
                }

                this.keys.Add(key);
            }

            return true;
        }
    }
}
