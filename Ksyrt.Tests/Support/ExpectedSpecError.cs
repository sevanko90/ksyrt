using System.Text.RegularExpressions;
using Ksyrt.Specs;

namespace Ksyrt.Tests.Support;

/// <summary>
/// The error a spec of the suite's <c>formats_err/</c> is meant to give, read from the comment each
/// file opens with: where (a path through the spec's keys, or a line and column for broken YAML),
/// whether it is an error or a warning, and the compiler's sentence. Ksyrt's own sentences differ, so
/// a case is matched by <see cref="Problems"/> - what the sentence means - and by the line.
/// </summary>
/// <param name="Path">The path through the spec's keys, <c>/seq/0/size</c>; null for an error at a line and column.</param>
/// <param name="Line">The line the error is on in the file when the comment gives one (broken YAML); 0 otherwise.</param>
/// <param name="IsWarning">Whether the compiler only warns.</param>
/// <param name="Message">The compiler's sentence.</param>
/// <param name="SpecName">The name of the spec the error is in, as the comment gives it (the file's name, or an import's).</param>
public sealed record ExpectedSpecError(string SpecName, string? Path, int Line, bool IsWarning, string Message)
{
    /// <summary>What each of the compiler's sentences means, first match winning: the sentence's pattern, and the problems Ksyrt may call it.</summary>
    private static readonly (Regex Pattern, SpecProblem[] Problems)[] Meanings =
    [
        (new("mapping values are not allowed|did not find expected", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.YamlSyntax]),
        (new("found duplicate key", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.DuplicateKey]),
        (new("unable to find '.*' in import search paths|No such file or directory|expected array, got Some", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.ImportNotFound]),
        (new("requires compiler version", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnsupportedLanguage]),
        (new("to_s: argument", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnknownEncoding]),
        (new("expected string, got \\[", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnsupportedYaml]),
        (new("unrecognized encoding", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnknownEncoding]),
        (new("use canonical encoding", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.NonCanonicalEncoding]),
        (new("use `(len|num)_", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.StyleName]),
        (new("invalid .*ID|invalid ID", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.InvalidName]),
        (new("duplicate (attribute|enum member) ID", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.DuplicateName]),
        (new("expected an integer from 0 to 255", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.OutOfRange]),
        (new("parsing expression", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.ExpressionSyntax]),
        (new("invalid type: expected|can't compare|can't use comparison|can't pass argument|unable to apply unary|tried to resolve non-integer", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.TypeMismatch]),
        (new("unable to find type", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnknownType]),
        (new("unable to find enum", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnknownEnum]),
        (new("unable to access|don't know how to call method", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnknownName]),
        (new("wrong arguments to method call|parameter count mismatch", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.WrongArguments]),
        (new("dynamic sized type", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.NoStaticSize]),
        (new("unknown key found|invalid key found", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.UnknownKey]),
        (new("string type, but no encoding|requires a|missing mandatory|unable to use type|no `meta/id`|requires the `enum` key|expected string or map, got null", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.MissingKey]),
        (new("expected eos / expr / until|only `true`|minimum allowed version|unable to parse|expected be / le|invalid compiler version|expected `le` or `be`", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.MalformedValue]),
        (new("expected map, got null", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.WrongNodeKind, SpecProblem.MissingKey]),
        (new("expected (map|array|string)|found List", RegexOptions.None, TimeSpan.FromSeconds(1)), [SpecProblem.WrongNodeKind]),
    ];

    private static readonly Regex Header = new(@"^# (?<name>[^\s:]+):(?<where>[^\n]*)\n#\s+(?<kind>error|warning): (?<message>[^\n]*)", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>
    /// The expected error of the specs whose comment is only <c>?</c>, which the suite does not state: the one the spec is a twin of
    /// (<c>expr_sizeof_value_dynamic3</c> is <c>dynamic2</c> with a repeated attribute).
    /// </summary>
    private static readonly Dictionary<string, string> Unstated = new(StringComparer.Ordinal)
    {
        ["expr_sizeof_value_dynamic3"] = "# expr_sizeof_value_dynamic3.ksy: /instances/body_sizeof/value:\n# \terror: unable to derive sizeof of `Name(identifier(body))`: dynamic sized type\n",
    };

    /// <summary>The expected error a spec's text opens with, or null when its comment gives none.</summary>
    /// <param name="name">The spec's file name.</param>
    /// <param name="text">The text of a <c>formats_err</c> spec.</param>
    public static ExpectedSpecError? Read(string name, string text)
    {
        if (Unstated.TryGetValue(System.IO.Path.GetFileNameWithoutExtension(name), out var stated))
        {
            text = stated;
        }

        var match = Header.Match(text.ReplaceLineEndings("\n"));
        if (!match.Success)
        {
            return null;
        }

        var where = match.Groups["where"].Value.Trim().TrimEnd(':');
        var isWarning = match.Groups["kind"].Value == "warning";
        var message = match.Groups["message"].Value;
        if (where.Length > 0 && char.IsAsciiDigit(where[0]))
        {
            return new ExpectedSpecError(Name(match), null, int.Parse(where.Split(':')[0], System.Globalization.CultureInfo.InvariantCulture), isWarning, message);
        }

        return new ExpectedSpecError(Name(match), where.Length == 0 ? "/" : where, 0, isWarning, message);
    }

    private static string Name(Match match) => System.IO.Path.GetFileNameWithoutExtension(match.Groups["name"].Value);

    /// <summary>The problems Ksyrt may give for this error: those the sentence means.</summary>
    public IReadOnlyList<SpecProblem> Problems
    {
        get
        {
            foreach (var (pattern, problems) in Meanings)
            {
                if (pattern.IsMatch(this.Message))
                {
                    return problems;
                }
            }

            throw new InvalidOperationException($"No meaning is given for the compiler's sentence: {this.Message}");
        }
    }

    /// <summary>
    /// The lines of the spec's text the error may be on: from the line of the key or list entry the comment's path ends at to
    /// where its content starts (a map's first key, a block scalar's text), or the line the comment gives; empty when the
    /// path leads nowhere, and the whole file for the path <c>/</c>.
    /// </summary>
    /// <param name="document">The spec's whole document.</param>
    public (int First, int Last) LinesIn(SpecMap document)
    {
        if (this.Path is null)
        {
            return (this.Line, this.Line);
        }

        if (this.Path == "/")
        {
            return (1, int.MaxValue);
        }

        SpecNode current = document;
        var line = document.Position.Line;
        foreach (var part in this.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (current)
            {
                case SpecMap map when Find(map, part) is { } entry:
                    line = entry.Key.Position.Line;
                    current = entry.Content;
                    break;
                case SpecList list when int.TryParse(part, out var index) && index >= 0 && index < list.Elements.Count:
                    current = list.Elements[index];
                    line = current.Position.Line;
                    break;
                default:
                    return (0, 0);
            }
        }

        var last = current switch
        {
            SpecScalar { Style: SpecScalarStyle.Literal or SpecScalarStyle.Folded } block => block.Position.Line + 1 + block.Text.Count(character => character == '\n'),
            _ => current.Position.Line,
        };
        return (line, Math.Max(line, last));
    }

    private static SpecMapEntry? Find(SpecMap map, string part)
    {
        var plain = map.FindEntry(part);
        if (plain is not null)
        {
            return plain;
        }

        // The compiler prints a case key as the expression it parsed to: Str(foo), IntNum(42), Name(identifier(qux)).
        var inner = part;
        for (var open = inner.IndexOf('('); open >= 0 && inner.EndsWith(')'); open = inner.IndexOf('('))
        {
            inner = inner[(open + 1)..^1];
        }

        foreach (var entry in map.Entries)
        {
            if (entry.Key.Text.Trim('"', '\'') == inner)
            {
                return entry;
            }
        }

        return null;
    }
}
