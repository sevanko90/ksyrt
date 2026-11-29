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

Its first consumer is [Argonaut](https://github.com/sevanko90/Argonaut), a viewer and editor for
multi-GB files, where it is being built into the hex view to show a file's structure.

Status: first release, 0.1. It reads the language as Kaitai Struct has it up to 0.11 (2.0 is planned),
with what is left out listed under "What is not supported" below. The plan is [docs/plan.md](docs/plan.md).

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
- **Nothing stalls a frame.** Work past the budget comes back `Pending`, not done and not
  failed; see "Budgets and threads" below. A node whose bytes have not arrived yet is
  `Incomplete`, which is not an error either.
- **Large arrays**: draw only the visible rows, with `node[i]` and `node.ElementsFound`. To make
  scrolling far into an array of variable-size elements cheap, run
  `tree.Walk.Advance(byteBudget, stopping)` in the background; it records where elements start as
  it goes. `node.RepeatAccess` says whether an array can be jumped into by arithmetic or must be
  walked.
- **From the caret to a node**: `tree.Locate(offset, budget).Deepest` is the innermost node
  holding that byte.

The rest is in the API's documentation comments.

## Budgets and threads

**What is a budget?** A `KsBudget` is a meter of work: how many bytes of the input the queries
through it may read, and how many attributes or array elements they may place. It counts work,
not time, so the same query under the same budget always stops at the same point.

**Do I need one?** Not to pull values out of a file: a node with no budget runs to completion,
which is right for small formats, scripts and background threads. You need one on a UI thread
over a big file. Finding element 9,000,000 of an array whose elements vary in size means placing
the elements before it, and an unbudgeted query would do all of that before returning.

**What does it apply to?** Everything asked through a budgeted node, the discovery path and the
specific read alike. That covers finding a child or an element (`["files"][500]` places what it
has to on the way), `Status`, `Range`, `ReadValue` and the `As...` reads, `TryGetCount`,
enumerating `Children`, and `Locate`. Reading a value charges the bytes it reads: decoding a
string charges its length, and `AsBytes()` charges nothing, because it is a range and not a copy.
A budget belongs to the node, not the call, so budget the root and navigate from it:

```csharp
var root = tree.Root.Budgeted(budget);
var row = root["files"][500];                 // metered
var oops = tree.Root["files"][500];           // not metered: the work is done before you can add a budget
```

All nodes reached from one `Budgeted` call share that budget. Once it runs out, anything through
it that still needs work comes back pending at once (what is already worked out is still
answered), so one expensive row cannot use up the rest of a frame.

**What do I do when something comes back pending?** Show a placeholder, and either:

- **refill and ask again**: `budget.Refill()` once per frame, then ask the same node again. The
  work done before the stop was kept, so each frame carries on where the last one stopped. The
  node values you hold stay valid across a refill, because they carry the budget object and not
  a copy of it. Or
- **settle it in the background**: `tree.Settle(node, stopping)` does the node's pending work with
  no budget, checking `stopping` as it goes, and returns `Done`, `Incomplete` (the input has not
  arrived yet) or `Stopped`. Redraw when it is done:

```csharp
if (row.Status == KsNodeStatus.Pending)
{
    ShowPlaceholder(row);
    _ = Task.Run(() =>
    {
        if (tree.Settle(row, stopping) == SettleStatus.Done)
        {
            RequestRedraw();                  // the next frame finds the work done
        }
    });
}
```

Some work only `Settle` can finish. A `zlib` or custom-processor decode never starts under a
budget, and a budget too small to place even one element makes no progress however often it is
refilled.

A pending result is never stored as an answer. Whatever mix of budgets, refills and settles gets
there, the value you end up with is the one an unbudgeted read gives.

**Threads.** A tree is safe to use from several threads at once, and the pattern above, with the
UI thread reading under a budget while a background thread settles, is what it is built for. Every
result is published once and never changed, so the read path takes no locks. Two threads working
out the same thing can only duplicate the work, never disagree, and what the background finishes
is there for the UI's next frame. Three rules:

- **A `KsBudget` belongs to one thread.** It is a plain counter, so give each thread its own (or
  none, as `Settle` uses).
- **Your `IBinaryInput` must allow concurrent reads.** `MemoryInput` and `MappedInputSource` do.
- **Use one tree per document**, shared by the UI and the background. Trees over the same document
  are independent and safe, but each does its own work. To carry the walks of large arrays over
  to a new tree, pass `tree.DetachIndex()` to it as `ReadOptions.KeptIndex`.

Ksyrt never starts a thread of its own. When heavy work runs, and on which thread, is the host's
decision.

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

## Checking a spec, and dumping a tree

`spec.Check()` compiles every attribute of a spec at once and returns what is wrong, each at the
line and column of the key or expression at fault. Loading a spec stays lazy and cheap, and finds
only what is wrong with its structure (`spec.Diagnostics`); `Check` finds the errors of types,
names and values that are otherwise found one attribute at a time when it is first read: a `size`
that is a string, a type that does not exist, an argument of the wrong type, a case that cannot be
compared with what the switch is on. It also warns about what Kaitai's compiler does (an encoding
name that is not written the canonical way). It is what a "validate spec" button calls.

```csharp
foreach (var problem in spec.Check())
{
    Console.WriteLine($"{problem.Position}: {problem.Severity}: {problem.Message}");
}
```

`KsDump.Write` writes a node and everything under it as JSON, in the shape of `ksdump --format json`,
Kaitai's own dumper, streamed as it walks: an object's members (its `seq` attributes, instances and
parameters) in alphabetical order, a node with no value left out, an enum as `<enum>_<member>`, strings as
strings, and bytes as one string of upper-case hex pairs (`"4D 5A"`). A node with a budget dumps under it, and
what the budget stopped, what has not arrived and what failed are written as markers (`KsDumpOptions`).

```csharp
using var json = new Utf8JsonWriter(Console.OpenStandardOutput(), new JsonWriterOptions { Indented = true });
KsDump.Write(tree.Root, json);
```

A dump looks at everything, so the objects it reaches are kept as for any other read, and dumping a
multi-gigabyte input is a decision for the host. Bytes become a string three characters a byte, so a
multi-megabyte blob is a multi-megabyte string. `Ksyrt.Tests/Gallery` holds the formats and samples
the dump is compared with ksdump's over.

## Use it from an AI

`ksyrt-mcp` is a [Model Context Protocol](https://modelcontextprotocol.io) server built on Ksyrt: an AI
opens a file with a `.ksy` spec and asks about its structure in compact text. It keeps the file open between
questions, so a deep structure is worked out once, and every question has a budget, so a huge file answers
rather than hangs. It is a single self-contained file, with no .NET to install.

Download `ksyrt-mcp-<version>-<rid>` from the [releases](https://github.com/sevanko90/ksyrt/releases) (`win-x64`,
`linux-x64`, `osx-arm64`, `linux-arm64`, `win-arm64`; the last two are built but not tested in CI), make it
executable, and add it to your client. On macOS an unsigned download needs
`xattr -d com.apple.quarantine ksyrt-mcp-0.1.0-osx-arm64` first. Give it a `--root`, so the model can read only
what is under it (without one, any file the process can read is allowed, and it says so on stderr):

```sh
claude mcp add ksyrt -- /path/to/ksyrt-mcp --root ~/data
```

```json
{ "mcpServers": { "ksyrt": { "command": "/path/to/ksyrt-mcp", "args": ["--root", "/home/me/data"] } } }
```

| Tool | What it does |
|---|---|
| `open(file, spec_file?, spec_text?, import_dirs?)` | Opens the file with a spec given as a path or as text, and returns a handle (`t1`, ...), the spec's problems and the root. A spec with errors still opens, so a model can write a spec for an unknown format, open it, read what fails, and fix it. |
| `list(handle, path?, depth?, skip?, take?)` | A node and what is under it; an array's elements are windowed. |
| `get(handle, path, max_bytes?)` | One node in full: its `doc`, its whole value, its error and cause. |
| `locate(handle, offset)` | The nodes holding a byte, outermost first. |
| `hex(handle, offset, length?)` | Raw bytes, for what the spec does not cover. |
| `close(handle)` | Releases the handle; at most 16 stay open, the least recently used closed first. |

A node is a line: name, type, `@offset+length`, then `= value`; a node with no value says `absent`, `pending`
(the call's budget ran out: ask for that node itself), `incomplete`, or `! Code: message`. Paths are written
`header.entries[3].name` or `/header/entries/3/name`.

```
png  @0
  magic  bytes  @0+8  = 89 50 4E 47 0D 0A 1A 0A
  ihdr  ihdr_chunk  @16+13
    color_type  enum color_type  @25+1  = 2 (truecolor)
  chunks  chunk[]  @33  count 3  [0..2]
    [0]  chunk  @33+34
  body  body_t  @64+1000  ! ValidationNotEqualError: ...
```

For an agent with a shell and no MCP client, the same answers come from the command line:
`ksyrt-mcp list <file> <spec> [path] [--depth n] [--skip n] [--take n]`, `get <file> <spec> <path>`,
`locate <file> <spec> <offset>`, `hex <file> <offset> [length]` and `check <spec>`, each with
`--import-dir <dir>` where the spec imports others.

## What is not supported

Where something is not done, the node or the diagnostic says so, and nothing else is affected.

- **Opaque types read by host code.** With `ks-opaque-types: true` an undefined type name is taken
  from `SpecOptions.OpaqueTypes`, as another spec; one written as .NET code is not supported.
- **An element that reads the array it is in, as the parser has filled it so far.** In a compiled
  parser `_parent.items.size`, read from inside an element of `items`, is how many elements came
  before; in Ksyrt, where an element is read when asked for and in any order, it is the array's whole
  count. This is the one case of the suite's 320 that does not pass (`debug_array_user_current_excluded`,
  which needs `ks-debug` to ask).
- **Kaitai Struct 2.0's language**: a spec in it loads with one diagnostic and is not read.
- **`process:` on a `contents` attribute**: `contents` is compared with the bytes as they lie in the
  input, before any processing. This has not been checked against the compiled runtimes.

## Where Ksyrt differs from the compiled runtimes

- **It never throws out of the tree.** An error is on its node, with Kaitai's name for it
  (`KsError.Code`), and every other node stays readable. Where a compiled parser stops at its first
  exception, Ksyrt reads on, so a dump of a damaged file shows what the parser could not.
- **It reads lazily.** A `seq` attribute is read when asked for, so an error past the first one does
  not hide what comes before it, and an attribute nobody asks about is never read.
- **`_io.pos` in an instance is defined by the spec**, not by read order: it is where the first `seq`
  attribute that needs the instance starts, or the end of the `seq`. An instance with no `pos` is read
  there, which is where a compiled parser finds the stream when it reads it.
- **Decoding is capped.** A `process:` that decodes to more than `ReadOptions.DecodedMemoryCap`
  (or more than the ratio guard allows of a small input) fails its node, which a compiled parser
  would let fill memory.
- **`Check` is stricter and looser than the compiler in a few places**, listed in
  `Ksyrt.Tests/Conformance/README.md`; none of them changes how a spec is read.

## Licence

MIT. See [LICENSE](LICENSE).
