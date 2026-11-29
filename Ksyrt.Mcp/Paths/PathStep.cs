namespace Ksyrt.Mcp.Paths;

/// <summary>One step of a node path: a member by name, or an element of an array by number.</summary>
/// <param name="Member">The attribute's or instance's name; null for an element.</param>
/// <param name="Element">The element's number; meaningful only when <paramref name="Member"/> is null.</param>
internal readonly record struct PathStep(string? Member, long Element)
{
    /// <summary>Whether this step picks an element of an array.</summary>
    public bool IsElement => this.Member is null;

    /// <summary>A step into the member called <paramref name="name"/>.</summary>
    public static PathStep OfMember(string name) => new(name, 0);

    /// <summary>A step to element <paramref name="number"/>.</summary>
    public static PathStep OfElement(long number) => new(null, number);
}
