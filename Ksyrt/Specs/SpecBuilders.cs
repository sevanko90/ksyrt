using System;
using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>
/// Builds a spec in code - what a host does to describe a format it already knows the layout
/// of, such as a C struct - producing the same tree a <c>.ksy</c> file loads to, minus positions.
/// The built spec goes through the same checks as a loaded one (<see cref="KsySpec.FromDocument"/>),
/// can be written out as YAML, and is read by every feature exactly as a file would be.
/// </summary>
/// <example>
/// <code>
/// var spec = new SpecTypeBuilder()
///     .Id("point")
///     .Endian(SpecByteOrder.Little)
///     .Seq("x", "s4")
///     .Seq("y", "s4")
///     .Seq("label", "str", label => label.Add("size", 8).Add("encoding", "ASCII"))
///     .Instance("is_origin", origin => origin.Add("value", "x == 0 and y == 0"))
///     .Build();
/// </code>
/// </example>
public sealed class SpecTypeBuilder
{
    private readonly SpecMapBuilder meta = new();
    private readonly List<SpecNode> imports = [];
    private readonly List<string> docRefs = [];
    private readonly List<SpecNode> paramMaps = [];
    private readonly List<SpecNode> seqMaps = [];
    private readonly SpecMapBuilder instances = new();
    private readonly SpecMapBuilder types = new();
    private readonly SpecMapBuilder enums = new();
    private readonly SpecMapBuilder others = new();
    private string? doc;

    /// <summary>Adds <c>meta/id</c>: the format's identifier, which names a top-level type.</summary>
    /// <param name="id">A Kaitai identifier, such as <c>point</c>.</param>
    public SpecTypeBuilder Id(string id) => this.Meta(keys => keys.Add("id", id));

    /// <summary>Adds <c>meta/title</c>.</summary>
    /// <param name="title">The format's name for people.</param>
    public SpecTypeBuilder Title(string title) => this.Meta(keys => keys.Add("title", SpecScalar.ForText(title)));

    /// <summary>Adds a fixed <c>meta/endian</c>.</summary>
    /// <param name="order">The default byte order of the type's integers.</param>
    public SpecTypeBuilder Endian(SpecByteOrder order) => this.Meta(keys => keys.Add("endian", OrderText(order)));

    /// <summary>Adds <c>meta/bit-endian</c>.</summary>
    /// <param name="order">The default bit order of the type's bit fields.</param>
    public SpecTypeBuilder BitEndian(SpecByteOrder order) => this.Meta(keys => keys.Add("bit-endian", OrderText(order)));

    /// <summary>Adds <c>meta/encoding</c>.</summary>
    /// <param name="encoding">The default encoding of the type's strings, as Kaitai names it.</param>
    public SpecTypeBuilder Encoding(string encoding) => this.Meta(keys => keys.Add("encoding", SpecScalar.ForText(encoding)));

    /// <summary>Adds a path to <c>meta/imports</c>; called again, adds another.</summary>
    /// <param name="path">The imported spec's path, without <c>.ksy</c>.</param>
    public SpecTypeBuilder Import(string path)
    {
        this.imports.Add(SpecScalar.ForText(path));
        return this;
    }

    /// <summary>Adds any keys to <c>meta</c>, in order, after the ones added so far.</summary>
    /// <param name="keys">Adds the keys.</param>
    public SpecTypeBuilder Meta(Action<SpecMapBuilder> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        keys(this.meta);
        return this;
    }

    /// <summary>Sets the type's <c>doc</c>.</summary>
    /// <param name="text">The documentation; several lines are written as a literal block.</param>
    public SpecTypeBuilder Doc(string text)
    {
        this.doc = text;
        return this;
    }

    /// <summary>Adds a <c>doc-ref</c>; called again, adds another.</summary>
    /// <param name="reference">A URL, a title, or a URL and a title.</param>
    public SpecTypeBuilder DocRef(string reference)
    {
        this.docRefs.Add(reference);
        return this;
    }

    /// <summary>Adds a parameter, after those added so far.</summary>
    /// <param name="id">The parameter's name.</param>
    /// <param name="type">Its type, such as <c>u4</c>; null to leave <c>type</c> out.</param>
    /// <param name="keys">Adds its other keys (<c>enum</c>, <c>doc</c>); may be null.</param>
    public SpecTypeBuilder Param(string id, string? type, Action<SpecMapBuilder>? keys = null)
    {
        this.paramMaps.Add(Field(id, type, keys));
        return this;
    }

    /// <summary>Adds a <c>seq</c> attribute, after those added so far.</summary>
    /// <param name="id">The attribute's name; null for an unnamed one.</param>
    /// <param name="type">Its type, such as <c>u4</c> or a user type's name; null to leave <c>type</c> out (raw bytes).</param>
    /// <param name="keys">Adds its other keys (<c>size</c>, <c>repeat</c>, <c>if</c>...); may be null.</param>
    public SpecTypeBuilder Seq(string? id, string? type = null, Action<SpecMapBuilder>? keys = null)
    {
        this.seqMaps.Add(Field(id, type, keys));
        return this;
    }

    /// <summary>Adds an instance, after those added so far.</summary>
    /// <param name="name">The instance's name.</param>
    /// <param name="keys">Adds its keys (<c>value</c>, or <c>pos</c> with <c>type</c>...).</param>
    public SpecTypeBuilder Instance(string name, Action<SpecMapBuilder> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var instance = new SpecMapBuilder();
        keys(instance);
        this.instances.Add(name, instance.Build());
        return this;
    }

    /// <summary>Adds an enum, after those added so far.</summary>
    /// <param name="name">The enum's name.</param>
    /// <param name="members">Adds its members.</param>
    public SpecTypeBuilder Enum(string name, Action<SpecEnumBuilder> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var builder = new SpecEnumBuilder();
        members(builder);
        this.enums.Add(name, builder.Build());
        return this;
    }

    /// <summary>Adds a nested type, after those added so far.</summary>
    /// <param name="name">The nested type's name.</param>
    /// <param name="type">Builds the nested type.</param>
    public SpecTypeBuilder Type(string name, Action<SpecTypeBuilder> type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var builder = new SpecTypeBuilder();
        type(builder);
        this.types.Add(name, builder.BuildMap());
        return this;
    }

    /// <summary>
    /// Adds any other key to the type's map - <c>to-string</c>, or a <c>-</c> key of the host's
    /// own - written after the language's keys.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="content">What it maps to.</param>
    public SpecTypeBuilder Add(string key, SpecNode content)
    {
        this.others.Add(key, content);
        return this;
    }

    /// <summary>
    /// The type's map, keys in Kaitai's usual order: <c>meta</c>, <c>doc</c>, <c>doc-ref</c>,
    /// <c>params</c>, <c>seq</c>, <c>instances</c>, <c>types</c>, <c>enums</c>, then the rest.
    /// Keys a part was never given are left out.
    /// </summary>
    /// <exception cref="ArgumentException">The same key, type, instance or enum name was added twice.</exception>
    public SpecMap BuildMap()
    {
        var map = new SpecMapBuilder();
        var metaMap = this.meta.Build();
        if (this.imports.Count > 0)
        {
            metaMap = new SpecMap([.. metaMap.Entries, new SpecMapEntry("imports", new SpecList(this.imports))]);
        }

        if (metaMap.Count > 0)
        {
            map.Add("meta", metaMap);
        }

        if (this.doc is not null)
        {
            map.Add("doc", SpecScalar.ForText(this.doc));
        }

        if (this.docRefs.Count == 1)
        {
            map.Add("doc-ref", SpecScalar.ForText(this.docRefs[0]));
        }
        else if (this.docRefs.Count > 1)
        {
            var references = new SpecNode[this.docRefs.Count];
            for (var i = 0; i < references.Length; i++)
            {
                references[i] = SpecScalar.ForText(this.docRefs[i]);
            }

            map.Add("doc-ref", new SpecList(references));
        }

        AddIfAny(map, "params", this.paramMaps);
        AddIfAny(map, "seq", this.seqMaps);
        AddIfAny(map, "instances", this.instances);
        AddIfAny(map, "types", this.types);
        AddIfAny(map, "enums", this.enums);
        foreach (var other in this.others.Build().Entries)
        {
            map.Add(other.Key.Text, other.Content);
        }

        return map.Build();
    }

    /// <summary>The spec this builder describes, checked as a loaded one would be.</summary>
    /// <exception cref="ArgumentException">The same key, type, instance or enum name was added twice.</exception>
    public KsySpec Build() => KsySpec.FromDocument(this.BuildMap());

    private static string OrderText(SpecByteOrder order) => order == SpecByteOrder.Little ? "le" : "be";

    private static SpecMap Field(string? id, string? type, Action<SpecMapBuilder>? keys)
    {
        var field = new SpecMapBuilder();
        if (id is not null)
        {
            field.Add("id", id);
        }

        if (type is not null)
        {
            field.Add("type", type);
        }

        keys?.Invoke(field);
        return field.Build();
    }

    private static void AddIfAny(SpecMapBuilder map, string key, List<SpecNode> elements)
    {
        if (elements.Count > 0)
        {
            map.Add(key, new SpecList(elements));
        }
    }

    private static void AddIfAny(SpecMapBuilder map, string key, SpecMapBuilder entries)
    {
        if (entries.Count > 0)
        {
            map.Add(key, entries.Build());
        }
    }
}

/// <summary>
/// Builds a map's keys in order, for an attribute, an instance, a parameter, <c>meta</c>, or any
/// map a key holds. A plain string is written plain, so <c>Add("size", "len * 2")</c> is the
/// expression it reads as; <see cref="AddQuoted"/> makes a scalar that is always a string.
/// </summary>
public sealed class SpecMapBuilder
{
    private readonly List<SpecMapEntry> entries = [];

    /// <summary>How many keys have been added.</summary>
    public int Count => this.entries.Count;

    /// <summary>Adds <paramref name="key"/> mapping to <paramref name="content"/>.</summary>
    /// <param name="key">The key; adding one twice makes <see cref="Build"/> throw.</param>
    /// <param name="content">What it maps to.</param>
    public SpecMapBuilder Add(string key, SpecNode content)
    {
        this.entries.Add(new SpecMapEntry(key, content));
        return this;
    }

    /// <summary>Adds <paramref name="key"/> mapping to a plain scalar: a name, a type, an expression.</summary>
    /// <param name="key">The key.</param>
    /// <param name="plain">The text, which YAML resolves as it would written unquoted.</param>
    public SpecMapBuilder Add(string key, string plain) => this.Add(key, SpecScalar.Plain(plain));

    /// <summary>Adds <paramref name="key"/> mapping to an integer.</summary>
    /// <param name="key">The key.</param>
    /// <param name="number">The integer, written in decimal.</param>
    public SpecMapBuilder Add(string key, long number) => this.Add(key, SpecScalar.Integer(number));

    /// <summary>Adds <paramref name="key"/> mapping to <c>true</c> or <c>false</c>.</summary>
    /// <param name="key">The key.</param>
    /// <param name="flag">The boolean.</param>
    public SpecMapBuilder Add(string key, bool flag) => this.Add(key, SpecScalar.Boolean(flag));

    /// <summary>Adds <paramref name="key"/> mapping to a double-quoted string, such as <c>contents: "MZ"</c>.</summary>
    /// <param name="key">The key.</param>
    /// <param name="text">The string.</param>
    public SpecMapBuilder AddQuoted(string key, string text) => this.Add(key, SpecScalar.Quoted(text));

    /// <summary>Adds <paramref name="key"/> mapping to a map built by <paramref name="keys"/>, such as a <c>type</c> switch.</summary>
    /// <param name="key">The key.</param>
    /// <param name="keys">Adds the nested map's keys.</param>
    public SpecMapBuilder AddMap(string key, Action<SpecMapBuilder> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var nested = new SpecMapBuilder();
        keys(nested);
        return this.Add(key, nested.Build());
    }

    /// <summary>Adds <paramref name="key"/> mapping to a list of <paramref name="elements"/>, such as <c>contents: [0x50, 0x4b]</c>.</summary>
    /// <param name="key">The key.</param>
    /// <param name="elements">The list's elements, in order.</param>
    public SpecMapBuilder AddList(string key, params SpecNode[] elements) => this.Add(key, new SpecList(elements, isFlow: true));

    /// <summary>The map, keys in the order added.</summary>
    /// <exception cref="ArgumentException">A key was added twice.</exception>
    public SpecMap Build() => new(this.entries);
}

/// <summary>Builds an enum's members in order.</summary>
public sealed class SpecEnumBuilder
{
    private readonly List<SpecMapEntry> members = [];

    /// <summary>Adds a member in the short form, <c>number: id</c>.</summary>
    /// <param name="number">The member's integer.</param>
    /// <param name="id">The member's name.</param>
    public SpecEnumBuilder Member(Int128 number, string id)
    {
        this.members.Add(new SpecMapEntry(SpecScalar.Integer(number), SpecScalar.Plain(id)));
        return this;
    }

    /// <summary>Adds a member in the long form, a map with its <c>id</c> and the keys <paramref name="keys"/> adds (<c>doc</c>, <c>-orig-id</c>).</summary>
    /// <param name="number">The member's integer.</param>
    /// <param name="id">The member's name.</param>
    /// <param name="keys">Adds the member's other keys.</param>
    public SpecEnumBuilder Member(Int128 number, string id, Action<SpecMapBuilder> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var member = new SpecMapBuilder().Add("id", id);
        keys(member);
        this.members.Add(new SpecMapEntry(SpecScalar.Integer(number), member.Build()));
        return this;
    }

    /// <summary>The enum's map, members in the order added.</summary>
    /// <exception cref="ArgumentException">A number was added twice.</exception>
    public SpecMap Build() => new(this.members);
}
