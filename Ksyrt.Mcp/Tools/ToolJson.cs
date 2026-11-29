using System.Text.Json.Serialization;

namespace Ksyrt.Mcp.Tools;

/// <summary>
/// The types the tools' arguments and results are written as, for the source generator: with it the
/// trimmer sees every type that crosses the wire, and nothing is found by reflection at run time.
/// </summary>
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
internal sealed partial class ToolJson : JsonSerializerContext;
