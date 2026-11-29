# Ksyrt

A [Kaitai Struct](https://kaitai.io) runtime for .NET. It reads a binary format described by a
`.ksy` file by interpreting the file at run time - where Kaitai's compiler generates source code
for each format, Ksyrt loads the format and reads with it. "rt" is that distinction.

Built for inputs of many gigabytes:

- **Lazy.** Nothing is read until it is asked for. Skipping a 2 GB blob reads its length field;
  element 9,000,000 of a fixed-size array is arithmetic.
- **Low allocation.** Values are read from spans; byte arrays and strings are decoded only when
  shown.
- **Budgeted.** A query does no more work than its caller allows and comes back pending instead,
  so a UI can draw without stalling and finish the work in the background.
- **Bring your own bytes.** It reads through `IBinaryInput` - a memory-mapped file, an array, a
  download still arriving.

Status: in development. See [docs/plan.md](docs/plan.md).

## Quick start: reading values

Pull values out of a file by name, as you would with a JSON parser.


A format: a one-byte version, a 24-bit length, then that many bytes of data.

```yaml
meta:
  id: sized_blob
  endian: be
seq:
  - id: version
    type: u1
  - id: data_size
    type: b24
  - id: data
    size: data_size
```

```csharp
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Tree;

var spec = KsySpec.Load(File.ReadAllText("sized_blob.ksy"));   // once, for any number of inputs
using var file = new MappedInputSource("big.bin");
using var tree = spec.Open(file);                              // reads nothing yet

long version = tree.Root["version"].AsInteger();
ByteRange data = tree.Root["data"].AsBytes();                  // where the bytes are - nothing copied

var node = tree.Root["data"];
if (node.Status == KsNodeStatus.Failed)
{
    Console.WriteLine(node.Error);                             // a short file fails this node, not the read
}
```

- **Nothing is read until asked for**, and opening reads nothing. `spec.Open(file, at: offset)`
  reads a format embedded part-way into a larger input, reading nothing before it.
- **Any bytes will do.** Ksyrt reads through `IBinaryInput`: `MappedInputSource` for a file,
  `MemoryInput` for an array, or your own (a piece table, a download still arriving).
- **You dispose what you open**: the tree, then the input.
- **Nothing throws out of the tree.** A value that cannot be read is an error on its node, and the
  rest of the tree stays readable.

### Nested and repeated structures

An archive: a magic number, a count, then that many entries, each a name and a body.

```yaml
meta:
  id: archive
  endian: le
  encoding: UTF-8
seq:
  - id: magic
    contents: ARC1
  - id: num_files
    type: u2
  - id: files
    type: file_entry
    repeat: expr
    repeat-expr: num_files
types:
  file_entry:
    seq:
      - id: name_len
        type: u1
      - id: name
        type: str
        size: name_len
      - id: body_size
        type: u4
      - id: body
        size: body_size
```

```csharp
var spec = KsySpec.Load(File.ReadAllText("archive.ksy"));
using var file = new MappedInputSource("files.arc");
using var tree = spec.Open(file);

foreach (var entry in tree.Root["files"].Children)
{
    Console.WriteLine($"{entry["name"].AsString()}: {entry["body_size"].AsInteger()} bytes");
}

// Or go straight to one. Finding entry 500 reads the lengths of the entries before it, never their bodies.
string? name = tree.Root["files"][500]["name"].AsString();
```

## Browsing a file in a UI

The other use is asking what a file *is*: showing every node, where it lies in the file, and what
it holds, while the user scrolls. Every node can describe itself, so a viewer needs no knowledge
of the format.

```csharp
var budget = new KsBudget(bytesRead: 1 << 20, steps: 50_000);   // what one frame may spend
var root = tree.Root.Budgeted(budget);                          // every node reached from it is metered

void Draw(KsNode node, int depth)
{
    KsRange range = node.Range;                                 // offset and length in the input, to highlight
    string shown = node.Status switch
    {
        KsNodeStatus.Ready when node.Kind is KsNodeKind.Object or KsNodeKind.Array => "",
        KsNodeStatus.Ready => node.EnumName ?? node.ReadValue().Result.ToString(),
        KsNodeStatus.Failed => $"error: {node.Error!.Message}",
        var other => other.ToString(),                          // Pending, Incomplete or Absent
    };
    Console.WriteLine($"{new string(' ', depth * 2)}{node.Name} : {node.TypeText} @{range.Offset} {shown}");

    foreach (var child in node.Children)
    {
        Draw(child, depth + 1);
    }
}

budget.Refill();                                                // once per frame
Draw(root, 0);
```

- **A node describes itself**: `Name`, `Kind` (scalar, string, bytes, object, array),
  `TypeText`, `Range` (with bit offsets for bit fields), `Doc`, `EnumName`, and `Path`
  (`/files/3/name`), which stays the same for the life of the tree and works as a row key.
- **Nothing stalls a frame.** Work past the budget comes back `Pending`, and what was done is
  kept. Finish it off the UI thread and redraw when it is done:
  `Task.Run(() => tree.Settle(node, stopping))`. A node whose bytes have not arrived yet is
  `Incomplete`, which is not an error. Budget the root and navigate from it
  (`tree.Root.Budgeted(budget)["files"][500]`): a node found without a budget has already done its
  work, unmetered.
- **Large arrays**: draw only the visible rows, with `node[i]` and `node.ElementsFound`. To make
  scrolling far into an array of variable-size elements cheap, run
  `tree.Walk.Advance(byteBudget, stopping)` in the background; it records where elements start as
  it goes. `node.RepeatAccess` says whether an array can be jumped into by arithmetic or must be
  walked.
- **From the caret to a node**: `tree.Locate(offset, budget).Deepest` is the innermost node
  holding that byte.

The rest is in the API's documentation comments.

## Custom processors

`process: zlib`, `xor(...)`, `rol(...)` and `ror(...)` are built in. Any other name in
`process:` is a **custom processor**, which is compiled .NET code that you write and register
under the name the spec uses. This is Kaitai's own model, where a custom processor is a
hand-written class in the target language. Ksyrt has no scripting language.

```yaml
- id: body
  size: body_size
  process: my_cipher(key)
```

```csharp
using Ksyrt.Processing;

var processors = new KsProcessorRegistry()
    .AddTransform("my_cipher", arguments => new MyCipher((byte)arguments[0].AsInt128()));

using var tree = spec.Open(file, new ReadOptions { Processors = processors });

sealed class MyCipher(byte key) : IKsByteTransform
{
    public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded)
    {
        for (var i = 0; i < encoded.Length; i++)
        {
            decoded[i] = (byte)(encoded[i] ^ key ^ (byte)(index + i));
        }
    }
}
```

- **Two kinds**:
  - `AddTransform` takes an `IKsByteTransform`, for a processor where each output byte depends
    only on the matching input byte and its position.
  - `AddDecoder` takes an `IKsDecoder`, for anything else, such as decompression. It reads a
    `Stream` of the raw bytes and writes to a sink, stopping when a write returns false.
- **The factory runs for every attribute it decodes**, with the spec's arguments evaluated for that
  attribute (so `my_cipher(_index)` gives each element its own key).
- **Decoded bytes are buffered**, up to `ReadOptions.DecodedMemoryCap` (64 MB by default). Past
  the cap they go to `ReadOptions.SpillStore` if you pass one (`TempFileSpillStore` writes to the
  temp folder); otherwise the node fails. Under a budget, decoding waits for `Settle`.
- **If your code throws, its node fails** with the exception's message. Nothing else is affected.
- **A name nobody registered fails that node**, with "the custom processor 'my_cipher' is not
  registered", and the rest of the tree still reads. A host that opens specs its users bring
  decides which processors to offer, or loads them as plugins.

## Other things the host supplies

- **Imports** (`meta/imports`) are resolved through `SpecOptions.ImportResolver`, so Ksyrt
  never touches the file system on its own. `DirectoryImportResolver` follows Kaitai's rules
  over folders on disk.
- **Opaque types** (`ks-opaque-types: true`) are other specs, passed by name in
  `SpecOptions.OpaqueTypes`.

Ksyrt is not part of the Kaitai Struct project. It follows the language as Kaitai's runtimes
implement it, and is tested against Kaitai's own test suite.

## Licence

MIT. See [LICENSE](LICENSE).
