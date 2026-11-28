using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>
/// A <c>meta/endian</c>: either fixed (<c>endian: le</c>) or chosen at read time by an
/// expression (<c>switch-on</c> with <c>cases</c> mapping a value to <c>le</c> or <c>be</c>). The
/// switch's expressions are kept as positioned scalars for the expressions step to parse.
/// </summary>
public sealed class SpecEndian
{
    private SpecEndian(SpecPosition position, SpecByteOrder? order, SpecMap? map, SpecScalar? switchOn, IReadOnlyList<SpecEndianCase> cases)
    {
        this.Position = position;
        this.Fixed = order;
        this.Map = map;
        this.SwitchOn = switchOn;
        this.Cases = cases;
    }

    /// <summary>Where the <c>endian</c> value is written.</summary>
    public SpecPosition Position { get; }

    /// <summary>The byte order, when it is fixed; null for the switch form.</summary>
    public SpecByteOrder? Fixed { get; }

    /// <summary>Whether this is the switch form.</summary>
    public bool IsSwitch => this.SwitchOn is not null;

    /// <summary>The switch form's map, with any <c>-</c> keys; null when fixed.</summary>
    public SpecMap? Map { get; }

    /// <summary>The switch form's <c>switch-on</c> expression, unparsed; null when fixed.</summary>
    public SpecScalar? SwitchOn { get; }

    /// <summary>The switch form's <c>cases</c>, in file order (<c>_</c> is the default); empty when fixed.</summary>
    public IReadOnlyList<SpecEndianCase> Cases { get; }

    internal static SpecEndian FixedAt(SpecPosition position, SpecByteOrder order)
        => new(position, order, null, null, []);

    internal static SpecEndian Switched(SpecMap map, SpecScalar switchOn, IReadOnlyList<SpecEndianCase> cases)
        => new(map.Position, null, map, switchOn, cases);
}

/// <summary>One case of a switched <c>endian</c>: a value of the <c>switch-on</c> expression and the byte order it selects.</summary>
/// <param name="Match">The case's key, an expression (<c>'[0x49, 0x49]'</c>, <c>1</c>, or <c>_</c> for any other value).</param>
/// <param name="Order">The byte order the case selects.</param>
public sealed record SpecEndianCase(SpecScalar Match, SpecByteOrder Order);

/// <summary>A byte order, or a bit order for <c>bit-endian</c>.</summary>
public enum SpecByteOrder
{
    /// <summary><c>le</c>: least significant first.</summary>
    Little,

    /// <summary><c>be</c>: most significant first.</summary>
    Big,
}
