using Ksyrt.Input;

namespace Ksyrt.Tests.Support;

/// <summary>
/// The settled inputs a byte-reading test runs over, by name, so one theory proves a read gives
/// the same answer whether its bytes are contiguous or split.
/// </summary>
public static class TestInputs
{
    /// <summary>The kinds, as theory data: one buffer, and a boundary after every byte.</summary>
    public static TheoryData<string> Kinds => new() { "memory", "split" };

    /// <summary>An input of <paramref name="kind"/> over <paramref name="bytes"/>.</summary>
    public static IBinaryInput Create(string kind, byte[] bytes) => kind switch
    {
        "memory" => new MemoryInput(bytes),
        "split" => SplitInput.Every(1, bytes),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
