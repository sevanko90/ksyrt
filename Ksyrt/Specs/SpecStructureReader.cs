using System;
using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>
/// Sorts a document's nodes into the spec's structure - which map is a type, an attribute, an
/// enum - and checks what the structure owns: key names at each level against Kaitai's JSON
/// schema for <c>.ksy</c> (kaitai-io/ksy_schema), node kinds, names, duplicates, and every
/// <c>meta</c> key's form. Each problem is a diagnostic and only the part it is in is skipped.
/// The values of an attribute's keys are not looked at: their features check them.
/// </summary>
internal sealed class SpecStructureReader(List<SpecDiagnostic> diagnostics)
{
    /// <summary>
    /// The schema's attribute keys, plus <c>parent</c> (the compiler's since 0.11, which the
    /// schema has not caught up with; the suite's <c>nav_parent_*</c> specs use it).
    /// </summary>
    private static readonly HashSet<string> AttributeKeys = new(StringComparer.Ordinal)
    {
        "id", "doc", "doc-ref", "contents", "valid", "type", "repeat", "repeat-expr", "repeat-until",
        "if", "size", "size-eos", "process", "enum", "encoding", "pad-right", "terminator", "consume",
        "include", "eos-error", "pos", "io", "value", "parent",
    };

    private static readonly HashSet<string> ParamKeys = new(StringComparer.Ordinal)
    {
        "id", "type", "doc", "doc-ref", "enum",
    };

    private static readonly HashSet<string> EnumMemberKeys = new(StringComparer.Ordinal)
    {
        "id", "doc", "doc-ref",
    };

    /// <summary>
    /// Reads the top-level type from a document's root node (null for an empty file). After a
    /// syntax error the document is only what was read before it, so what it lacks is not reported
    /// missing: <paramref name="cutShort"/> says so.
    /// </summary>
    public SpecType ReadRoot(SpecNode? document, bool cutShort)
    {
        SpecMap map;
        if (document is null)
        {
            if (cutShort)
            {
                return new SpecType(string.Empty, default, SpecMap.Empty, parent: null);
            }

            this.Report(SpecProblem.MissingKey, new SpecPosition(1, 1), "The file holds no YAML document, so no 'meta' with an 'id'.");
            map = SpecMap.Empty;
        }
        else if (document is SpecMap documentMap)
        {
            map = documentMap;
        }
        else
        {
            this.Report(SpecProblem.WrongNodeKind, document.Position, "The top level of a .ksy file must be a map.");
            map = SpecMap.Empty;
        }

        var root = new SpecType(string.Empty, map.Position, map, parent: null);
        this.ReadType(root);

        if (document is SpecMap && !cutShort)
        {
            // A 'meta' of the wrong kind has its own diagnostic already.
            if (root.Meta is null)
            {
                if (map.Find("meta") is null)
                {
                    this.Report(SpecProblem.MissingKey, map.Position, "The top level has no 'meta', which must give the format's 'id'.");
                }
            }
            else if (root.Meta.Id is null && root.Meta.Map.Find("id") is null)
            {
                this.Report(SpecProblem.MissingKey, root.Meta.Position, "The top-level 'meta' has no 'id'.");
            }
        }

        root.Name = root.Meta?.Id ?? string.Empty;
        return root;
    }

    /// <summary>Whether <paramref name="name"/> is a Kaitai identifier: <c>^[a-z][a-z0-9_]*$</c>.</summary>
    internal static bool IsIdentifier(string name)
    {
        if (name.Length == 0 || name[0] is < 'a' or > 'z')
        {
            return false;
        }

        foreach (var character in name)
        {
            if (character is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private void ReadType(SpecType type)
    {
        foreach (var entry in type.Map.Entries)
        {
            switch (entry.Key.Text)
            {
                case "meta":
                    if (this.Expect<SpecMap>(entry) is { } meta)
                    {
                        type.Meta = this.ReadMeta(meta);
                    }

                    break;
                case "doc":
                    type.Doc = this.ReadText(entry);
                    break;
                case "doc-ref":
                    type.DocRefs = this.ReadTexts(entry);
                    break;
                case "to-string":
                    type.ToStringExpression = this.Expect<SpecScalar>(entry);
                    break;
                case "params":
                    if (this.Expect<SpecList>(entry) is { } paramList)
                    {
                        type.Params = this.ReadParams(paramList);
                    }

                    break;
                case "seq":
                    if (this.Expect<SpecList>(entry) is { } seq)
                    {
                        type.Seq = this.ReadSeq(seq, type);
                    }

                    break;
                case "instances":
                    if (this.Expect<SpecMap>(entry) is { } instances)
                    {
                        type.Instances = this.ReadInstances(instances, type);
                    }

                    break;
                case "types":
                    if (this.Expect<SpecMap>(entry) is { } types)
                    {
                        type.Types = this.ReadNestedTypes(types, type);
                    }

                    break;
                case "enums":
                    if (this.Expect<SpecMap>(entry) is { } enums)
                    {
                        type.Enums = this.ReadEnums(enums);
                    }

                    break;
                default:
                    this.ReportUnknownKey(entry, "a type");
                    break;
            }
        }

        this.CheckFieldNamesAreUnique(type);
    }

    /// <summary>Parameters, <c>seq</c> attributes and instances are all fields of one object, so share one namespace.</summary>
    private void CheckFieldNamesAreUnique(SpecType type)
    {
        if (type.Params.Count + type.Seq.Count + type.Instances.Count < 2)
        {
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var param in type.Params)
        {
            this.CheckUnique(names, param.Id, param.Position);
        }

        foreach (var attribute in type.Seq)
        {
            this.CheckUnique(names, attribute.Id, attribute.Position);
        }

        foreach (var instance in type.Instances)
        {
            this.CheckUnique(names, instance.Id, instance.Position);
        }
    }

    private void CheckUnique(HashSet<string> names, string? name, SpecPosition position)
    {
        if (name is not null && !names.Add(name))
        {
            this.Report(SpecProblem.DuplicateName, position, $"The name '{name}' is already used by another parameter, attribute or instance of this type.");
        }
    }

    private SpecParam[] ReadParams(SpecList list)
    {
        var read = new List<SpecParam>(list.Count);
        foreach (var element in list.Elements)
        {
            if (element is not SpecMap map)
            {
                this.ReportWrongKind(element, "Each of 'params' must be a map.");
                continue;
            }

            var id = this.ReadId(map, required: true, "A parameter");
            var param = new SpecParam(id, read.Count, map.Position, map);
            foreach (var entry in map.Entries)
            {
                switch (entry.Key.Text)
                {
                    case "doc":
                        param.Doc = this.ReadText(entry);
                        break;
                    case "doc-ref":
                        param.DocRefs = this.ReadTexts(entry);
                        break;
                    default:
                        if (!ParamKeys.Contains(entry.Key.Text))
                        {
                            this.ReportUnknownKey(entry, "a parameter");
                        }

                        break;
                }
            }

            read.Add(param);
        }

        return [.. read];
    }

    private SpecAttribute[] ReadSeq(SpecList list, SpecType type)
    {
        var read = new List<SpecAttribute>(list.Count);
        foreach (var element in list.Elements)
        {
            if (element is not SpecMap map)
            {
                this.ReportWrongKind(element, "Each of 'seq' must be a map.");
                continue;
            }

            var id = this.ReadId(map, required: false, "An attribute");
            var attribute = new SpecAttribute(SpecAttributeRole.Seq, id, read.Count, map.Position, map, type);
            this.ReadAttributeKeys(attribute);
            read.Add(attribute);
        }

        return [.. read];
    }

    private SpecAttribute[] ReadInstances(SpecMap instances, SpecType type)
    {
        var read = new List<SpecAttribute>(instances.Count);
        foreach (var entry in instances.Entries)
        {
            if (entry.IsExtension)
            {
                continue;
            }

            this.CheckName(entry.Key, "An instance");
            if (this.Expect<SpecMap>(entry) is not { } map)
            {
                continue;
            }

            var attribute = new SpecAttribute(SpecAttributeRole.Instance, entry.Key.Text, read.Count, entry.Key.Position, map, type);
            this.ReadAttributeKeys(attribute);
            read.Add(attribute);
        }

        return [.. read];
    }

    private void ReadAttributeKeys(SpecAttribute attribute)
    {
        foreach (var entry in attribute.Map.Entries)
        {
            switch (entry.Key.Text)
            {
                case "doc":
                    attribute.Doc = this.ReadText(entry);
                    break;
                case "doc-ref":
                    attribute.DocRefs = this.ReadTexts(entry);
                    break;
                default:
                    if (!AttributeKeys.Contains(entry.Key.Text))
                    {
                        this.ReportUnknownKey(entry, "an attribute");
                    }

                    break;
            }
        }
    }

    private SpecType[] ReadNestedTypes(SpecMap types, SpecType parent)
    {
        var read = new List<SpecType>(types.Count);
        foreach (var entry in types.Entries)
        {
            if (entry.IsExtension)
            {
                continue;
            }

            this.CheckName(entry.Key, "A type");
            if (this.Expect<SpecMap>(entry) is not { } map)
            {
                continue;
            }

            var nested = new SpecType(entry.Key.Text, entry.Key.Position, map, parent);
            this.ReadType(nested);
            read.Add(nested);
        }

        return [.. read];
    }

    /// <summary>Whether the spec has an enum in the form 1.x writes (numbers to names), 2.0's form (<c>type</c> and <c>values</c>), or neither; for where its language shows.</summary>
    public bool SawEnum { get; private set; }

    private bool reportedNewLanguage;

    /// <summary>Says once that the spec is in Kaitai's 2.0 language, which is not read yet.</summary>
    private void ReportNewLanguage(SpecPosition at, string why)
    {
        if (!this.reportedNewLanguage)
        {
            this.reportedNewLanguage = true;
            this.Report(SpecProblem.UnsupportedLanguage, at, $"Kaitai Struct 2.0 specs are not supported yet ({why}).");
        }
    }

    private SpecEnum[] ReadEnums(SpecMap enums)
    {
        var read = new List<SpecEnum>(enums.Count);
        foreach (var entry in enums.Entries)
        {
            if (entry.IsExtension)
            {
                continue;
            }

            this.CheckName(entry.Key, "An enum");
            if (this.Expect<SpecMap>(entry) is not { } map)
            {
                continue;
            }

            this.SawEnum = true;
            if (map.Find("values") is SpecMap && map.Find("type") is not null)
            {
                // 2.0's form: not read, and not mistaken for a 1.x enum whose keys are not numbers.
                this.ReportNewLanguage(entry.Key.Position, $"the enum '{entry.Key.Text}' has 'type' and 'values'");
                continue;
            }

            read.Add(new SpecEnum(entry.Key.Text, entry.Key.Position, map, this.ReadEnumMembers(map)));
        }

        return [.. read];
    }

    private SpecEnumMember[] ReadEnumMembers(SpecMap map)
    {
        var read = new List<SpecEnumMember>(map.Count);
        var numbers = new HashSet<Int128>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in map.Entries)
        {
            if (!entry.Key.TryGetInteger(out var number))
            {
                this.Report(SpecProblem.MalformedValue, entry.Key.Position, $"An enum's keys are integers; '{entry.Key.Text}' is not one.");
                continue;
            }

            SpecEnumMember? member = null;
            switch (entry.Content)
            {
                case SpecScalar { IsNull: false } id:
                    this.CheckName(id, "An enum member");
                    member = new SpecEnumMember(number, id.Text, entry.Key, map: null);
                    break;
                case SpecMap longForm:
                    member = this.ReadLongEnumMember(number, entry.Key, longForm);
                    break;
                case SpecScalar:
                    this.Report(SpecProblem.MissingKey, entry.Key.Position, $"The enum value {entry.Key.Text} has no name.");
                    break;
                default:
                    this.ReportWrongKind(entry.Content, "An enum member is a name, or a map with an 'id'.");
                    break;
            }

            if (member is null)
            {
                continue;
            }

            if (!numbers.Add(number))
            {
                this.Report(SpecProblem.DuplicateName, entry.Key.Position, $"The enum value {entry.Key.Text} repeats an earlier key's number; only the first is kept.");
                continue;
            }

            if (!names.Add(member.Id))
            {
                this.Report(SpecProblem.DuplicateName, entry.Key.Position, $"The enum member name '{member.Id}' is already used by an earlier value of this enum.");
            }

            read.Add(member);
        }

        return [.. read];
    }

    private SpecEnumMember? ReadLongEnumMember(Int128 number, SpecScalar key, SpecMap map)
    {
        var id = this.ReadId(map, required: true, "An enum member");
        if (id is null)
        {
            return null;
        }

        var member = new SpecEnumMember(number, id, key, map);
        foreach (var entry in map.Entries)
        {
            switch (entry.Key.Text)
            {
                case "doc":
                    member.Doc = this.ReadText(entry);
                    break;
                case "doc-ref":
                    member.DocRefs = this.ReadTexts(entry);
                    break;
                default:
                    if (!EnumMemberKeys.Contains(entry.Key.Text))
                    {
                        this.ReportUnknownKey(entry, "an enum member");
                    }

                    break;
            }
        }

        return member;
    }

    private SpecMeta ReadMeta(SpecMap map)
    {
        var meta = new SpecMeta(map);
        foreach (var entry in map.Entries)
        {
            switch (entry.Key.Text)
            {
                case "id":
                    if (this.Expect<SpecScalar>(entry) is { } id)
                    {
                        meta.Id = id.Text;
                        this.CheckName(id, "The format's id");
                    }

                    break;
                case "title":
                    meta.Title = this.ReadText(entry);
                    break;
                case "application":
                    meta.Applications = this.ReadTexts(entry);
                    break;
                case "file-extension":
                    meta.FileExtensions = this.ReadTexts(entry);
                    break;
                case "xref":
                    meta.Xref = this.Expect<SpecMap>(entry);
                    break;
                case "tags":
                    if (this.Expect<SpecList>(entry) is not null)
                    {
                        meta.Tags = this.ReadTexts(entry);
                    }

                    break;
                case "license":
                    meta.License = this.ReadText(entry);
                    break;
                case "ks-version":
                    meta.KsVersion = this.ReadKsVersion(entry);
                    break;
                case "ks-debug":
                    meta.KsDebug = this.ReadFlag(entry);
                    break;
                case "ks-opaque-types":
                    meta.KsOpaqueTypes = this.ReadFlag(entry);
                    break;
                case "imports":
                    meta.Imports = this.ReadScalars(entry);
                    break;
                case "encoding":
                    meta.Encoding = this.ReadText(entry);
                    break;
                case "endian":
                    meta.Endian = this.ReadEndian(entry);
                    break;
                case "bit-endian":
                    if (this.Expect<SpecScalar>(entry) is { } bitOrder)
                    {
                        meta.BitEndian = this.ReadByteOrder(bitOrder);
                    }

                    break;
                default:
                    this.ReportUnknownKey(entry, "'meta'");
                    break;
            }
        }

        return meta;
    }

    private SpecEndian? ReadEndian(SpecMapEntry entry)
    {
        if (entry.Content is SpecScalar scalar)
        {
            return this.ReadByteOrder(scalar) is { } order ? SpecEndian.FixedAt(scalar.Position, order) : null;
        }

        if (entry.Content is not SpecMap map)
        {
            this.ReportWrongKind(entry.Content, "'endian' is 'le', 'be', or a map with 'switch-on' and 'cases'.");
            return null;
        }

        SpecScalar? switchOn = null;
        SpecMap? cases = null;
        foreach (var part in map.Entries)
        {
            switch (part.Key.Text)
            {
                case "switch-on":
                    switchOn = this.Expect<SpecScalar>(part);
                    break;
                case "cases":
                    cases = this.Expect<SpecMap>(part);
                    break;
                default:
                    this.ReportUnknownKey(part, "a switched 'endian'");
                    break;
            }
        }

        if (map.Find("switch-on") is null)
        {
            this.Report(SpecProblem.MissingKey, map.Position, "A switched 'endian' needs 'switch-on'.");
        }

        if (map.Find("cases") is null)
        {
            this.Report(SpecProblem.MissingKey, map.Position, "A switched 'endian' needs 'cases'.");
        }

        if (switchOn is null || cases is null)
        {
            return null;
        }

        var read = new List<SpecEndianCase>(cases.Count);
        foreach (var @case in cases.Entries)
        {
            if (this.Expect<SpecScalar>(@case) is { } orderText && this.ReadByteOrder(orderText) is { } order)
            {
                read.Add(new SpecEndianCase(@case.Key, order));
            }
        }

        return SpecEndian.Switched(map, switchOn, [.. read]);
    }

    private SpecByteOrder? ReadByteOrder(SpecScalar scalar)
    {
        switch (scalar.Text)
        {
            case "le":
                return SpecByteOrder.Little;
            case "be":
                return SpecByteOrder.Big;
            default:
                this.Report(SpecProblem.MalformedValue, scalar.Position, $"A byte order is 'le' or 'be', not '{scalar.Text}'.");
                return null;
        }
    }

    private string? ReadKsVersion(SpecMapEntry entry)
    {
        if (this.Expect<SpecScalar>(entry) is not { } version)
        {
            return null;
        }

        if (!IsVersion(version.Text))
        {
            this.Report(SpecProblem.MalformedValue, version.Position, $"'ks-version' is a version such as 0.11, not '{version.Text}'.");
            return null;
        }

        if (IsBelowMinimum(version))
        {
            this.Report(SpecProblem.MalformedValue, version.Position, $"The oldest 'ks-version' is 0.6; '{version.Text}' is read by YAML as the number {YamlNumber(version.Text)} (write '0.10' in quotes to mean the version 0.10).");
            return null;
        }

        var major = version.Text.Split('.')[0];
        if (int.TryParse(major, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= 2)
        {
            this.ReportNewLanguage(version.Position, $"'ks-version: {version.Text}'");
        }

        return version.Text;
    }

    /// <summary>
    /// Whether the version is older than 0.6, which Kaitai's compiler refuses. An unquoted
    /// <c>0.10</c> is a YAML number, 0.1, and so is older than it looks: the compiler reads it
    /// that way, and so is the only reason to take this key's text as a number.
    /// </summary>
    private static bool IsBelowMinimum(SpecScalar version)
    {
        var parts = version.Text.Split('.');
        var text = version.Style == SpecScalarStyle.Plain && parts.Length == 2 ? YamlNumber(version.Text) : version.Text;
        parts = text.Split('.');
        return int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major)
            && (major == 0 && (parts.Length < 2 || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minor) || minor < 6));
    }

    private static string YamlNumber(string text)
        => double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            : text;

    /// <summary>One to three dot-separated runs of digits.</summary>
    private static bool IsVersion(string text)
    {
        var parts = 0;
        var digits = 0;
        foreach (var character in text)
        {
            if (char.IsAsciiDigit(character))
            {
                digits++;
            }
            else if (character == '.' && digits > 0)
            {
                parts++;
                digits = 0;
            }
            else
            {
                return false;
            }
        }

        return digits > 0 && parts < 3;
    }

    private bool ReadFlag(SpecMapEntry entry)
    {
        if (this.Expect<SpecScalar>(entry) is not { } scalar)
        {
            return false;
        }

        if (!scalar.TryGetBoolean(out var flag))
        {
            this.Report(SpecProblem.MalformedValue, scalar.Position, $"'{entry.Key.Text}' is true or false, not '{scalar.Text}'.");
        }

        return flag;
    }

    /// <summary>A key whose content is an <c>id</c> scalar: checked, and reported when required and missing.</summary>
    private string? ReadId(SpecMap map, bool required, string what)
    {
        var entry = map.FindEntry("id");
        if (entry is null)
        {
            if (required)
            {
                this.Report(SpecProblem.MissingKey, map.Position, $"{what} needs an 'id'.");
            }

            return null;
        }

        if (this.Expect<SpecScalar>(entry) is not { } id)
        {
            return null;
        }

        this.CheckName(id, what);
        return id.Text;
    }

    private void CheckName(SpecScalar name, string what)
    {
        if (!IsIdentifier(name.Text))
        {
            this.Report(SpecProblem.InvalidName, name.Position, $"{what} is named '{name.Text}', which is not lower-case letters, digits and '_' starting with a letter.");
        }
    }

    private string? ReadText(SpecMapEntry entry) => this.Expect<SpecScalar>(entry)?.Text;

    /// <summary>A scalar or a list of scalars, as their texts: <c>doc-ref</c>, <c>application</c>.</summary>
    private string[] ReadTexts(SpecMapEntry entry)
    {
        var scalars = this.ReadScalars(entry);
        var texts = new string[scalars.Length];
        for (var i = 0; i < scalars.Length; i++)
        {
            texts[i] = scalars[i].Text;
        }

        return texts;
    }

    private SpecScalar[] ReadScalars(SpecMapEntry entry)
    {
        switch (entry.Content)
        {
            case SpecScalar scalar:
                return [scalar];
            case SpecList list:
                var scalars = new List<SpecScalar>(list.Count);
                foreach (var element in list.Elements)
                {
                    if (element is SpecScalar each)
                    {
                        scalars.Add(each);
                    }
                    else
                    {
                        this.ReportWrongKind(element, $"Each of '{entry.Key.Text}' must be a scalar.");
                    }
                }

                return [.. scalars];
            default:
                this.ReportWrongKind(entry.Content, $"'{entry.Key.Text}' is a scalar or a list of scalars.");
                return [];
        }
    }

    private T? Expect<T>(SpecMapEntry entry)
        where T : SpecNode
    {
        if (entry.Content is T expected)
        {
            return expected;
        }

        var wanted = typeof(T) == typeof(SpecMap) ? "a map" : typeof(T) == typeof(SpecList) ? "a list" : "a scalar";
        this.ReportWrongKind(entry.Content, $"'{entry.Key.Text}' must be {wanted}.");
        return null;
    }

    private void ReportUnknownKey(SpecMapEntry entry, string where)
    {
        if (!entry.IsExtension)
        {
            this.Report(SpecProblem.UnknownKey, entry.Key.Position, $"'{entry.Key.Text}' is not a key of {where}.");
        }
    }

    private void ReportWrongKind(SpecNode node, string message) => this.Report(SpecProblem.WrongNodeKind, node.Position, message);

    private void Report(SpecProblem problem, SpecPosition position, string message)
        => diagnostics.Add(new SpecDiagnostic(problem, position, message));
}
