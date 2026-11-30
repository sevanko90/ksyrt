# Ksyrt plan

Goal: a Kaitai Struct runtime for .NET that reads any format a `.ksy` file describes - ZIP, ISO,
MKV, a game's save files - by interpreting it, lazily, over inputs of many gigabytes, with no
dependency on any host. Complete and tested on its own terms: conformance with Kaitai's own test
suite, and agreement with the reference compiler's output over the format gallery.

Its first host is Argonaut's hex view; that integration is planned in Argonaut
(`docs/kaitai-interpreter-plan.md` there).

Status: steps 1 to 7 and 9 done - the input contract and `Streams` (the stream value type, every
primitive, byte ranges, encodings), tested against the C# runtime as an oracle; `Specs` (a `.ksy`
loaded into positioned keys and its structure, diagnostics, specs built in code, the YAML
writer), with Kaitai's test-suite specs vendored and every one loading clean; and `Expressions`
(the parser, the type checker against a scope interface, the evaluator over `KsValue` against a
runtime interface), with every expression of the vendored specs parsing and the suite's
self-contained expected values ported; and the lazy core (the object graph with write-once memos,
`seq` placed from sizes alone, sub-streams, `if`, `switch-on`, enums, `contents` and `valid`,
parameters, value and positioned instances, the three repeats by arithmetic or a forward walk,
the checker over resolved names, and the public tree: `spec.Open`, `KsNode` structs), with the
conformance runner passing 278 of the suite's 320 cases - the rest wait on `process:` (23),
imports (16), opaque types (2), and one debug-mode case; and the large-file guarantees (a walk
allocating about 8 bytes an element, checkpoints with recent blocks, each repeat's class from the
spec, budgets whose pending results are never memoised, `Settle`, a resumable `StructureWalk`,
`Locate`, index snapshots, and constant look-back carried by the checkpoints); and processing,
imports and opaque types (`process:` through decoding views and buffered decodes with a cap, a
ratio guard and spills, custom processors, imports through a host resolver, opaque types as specs
supplied by name, `Ksyrt.Storage`), with 319 of the 320 cases passing - the one left is a
`ks-debug` case; and complete (`KsySpec.Check()` reporting all 154 of the suite's broken specs'
errors, the `ksdump`-shaped writer, thirteen gallery formats agreeing with the reference compiler
but for three listed bugs of the reference, robustness against truncated, corrupted, random and
arriving inputs, and a release job for `0.1.0`). And step 9, the MCP server
(`ksyrt-mcp`, a trimmed single-file host for AIs). Next: step 10, bounded caching, released as
0.2.0 before Argonaut builds its panel; then step 8, Kaitai Struct 2.0, once 2.0 reaches beta.

## Why interpret Kaitai

- **The language is specified and documented by someone else**, with a gallery of ready-made
  formats and a web IDE people already write them in. Ksyrt documents only where it differs.
- **It is declarative and has no side effects.** No variables, no loops but `repeat`, nothing
  whose result depends on the order things are read in. So reading a field when it is asked for
  gives exactly what reading everything up front would - laziness is safe, not an
  approximation. The imperative template languages (010 Editor, ImHex) cannot promise that,
  which is why both are eager, or lazy only where a size is declared.
- **The reference implementation is a compiler**, generating parsers whose constructors read
  every `seq` field up front. That is a choice of the generated code, not of the language. A
  runtime is free to read a field only when it is asked for, and is the only way for an app to
  load a format a user picks without compiling code.
- **The compiler is GPLv3** and is never shipped: it runs only in the test tooling, to produce
  the outputs Ksyrt is compared against. The per-language runtimes are MIT, and Ksyrt follows
  their semantics. Gallery formats carry their own licences.

## Decided

- **Its own repository and NuGet package, `Ksyrt`.** It references no host; hosts reference it.
- **The principles are Argonaut's** (CLAUDE.md): memory and allocations first, multi-GB inputs,
  names that say what they mean, folders by feature rather than by technical layer.
- **It reads through `IBinaryInput`**, whose members are exactly the reading members of
  Argonaut's `IByteSource`, with the same contracts. `IByteSource` extends it, so Argonaut needs
  no adapter and Ksyrt does not depend on Argonaut's idea of a document. Ksyrt owns the minimal
  reading contract; a host owns where the bytes came from and when they are released.
- **File handling is optional, and lives in `Ksyrt.Storage`.** The core reads only through
  `IBinaryInput` and spills only through `ISpillStore`; `Ksyrt.Storage` ships ready-made
  implementations of both over the file system (`MappedInputSource`, `TempFileSpillStore`) so a
  consumer does not have to write them. Nothing else in Ksyrt references it, and nothing touches
  the disk unless the caller asks: the default store is `NoSpillStore` (see "Storage helpers").
- **Laziness is designed in from the first commit**, not added later.
- **It never blocks and never throws out of the tree API.** A value needing more work than the
  caller allowed comes back pending; one that cannot be read comes back as an error on its node,
  and the rest stays readable - the way the Kaitai web IDE shows a partial parse.
- **It targets the current Kaitai language (0.11)** and lists what it does not support. Kaitai
  2.0 (alpha since 2026-11-26) is a second language a spec can be read as, chosen when the spec
  is loaded - see "Language versions".

## The input

```csharp
public interface IBinaryInput
{
    long AvailableLength { get; }
    bool LengthSettled => true;
    ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength);
    int CopyTo(long offset, Span<byte> destination);
}
```

A span is **up to** what was asked for, short at an internal boundary, empty at the end;
`CopyTo` crosses boundaries. What Ksyrt does with the two growth members:

- **It never waits.** A read past `AvailableLength` on an unsettled input is **incomplete** (a
  state of its own, "not yet arrived"); on a settled input it is the end-of-stream error Kaitai
  defines. The host reads again when its input grows.
- **It reads `LengthSettled` before `AvailableLength`**, every time it needs both.
- **Reads take spans and copy only when they must**: an integer is read from
  `GetContiguousSpan` and, when that comes back short, from a `stackalloc` buffer through
  `CopyTo`.

## Why not read through the C# runtime's `KaitaiStream`

Kaitai's stream API is the contract every runtime follows, and the C# runtime implements it
(`KaitaiStream`, MIT, in `kaitai_struct_csharp_runtime`). Its **semantics** are adopted exactly;
its **class** is not the reading layer, because it is built for a compiled parser reading once,
in order, from a `System.IO.Stream`:

- **One mutable cursor.** It is a `BinaryReader`: a position on the base stream plus bit-reading
  state. A lazy graph is read out of order, from a UI thread and a background `Settle` at once,
  so every read would be a seek on shared state. Ksyrt's stream is a value type carrying its own
  position, so nothing is shared.
- **It allocates on every read of bytes.** `ReadBytes` returns a new `byte[]`, terminated reads
  gather into a `List<byte>`, and generated parsers open a sized sub-stream by reading its bytes
  into an array and wrapping that. A 2 GB blob is a 2 GB copy, and over 2 GB it cannot be an
  array at all. Ksyrt's sub-stream is a window on the input.
- **It reads a `Stream`, not an input that may still be growing.** `IsEof` compares against
  `BaseStream.Length`, so a download still arriving would look ended.

What is taken from it, credited in `THIRD-PARTY-NOTICES.txt`:

- **The reading rules, ported to spans**: big- and little-endian bit reads, byte reads aligning
  to the next byte and dropping partial bits, end-of-stream counting pending bits as data, the
  terminator flags (include, consume, error at end of stream), `process_xor`,
  `process_rotate_left`, `process_zlib`, and the integer helpers (`Mod`, byte-array comparison).
- **A test oracle**: the runtime's NuGet package (`KaitaiStruct.Runtime.CSharp` 0.11.0),
  referenced by `Ksyrt.Tests` only, reads the same random bytes as Ksyrt's stream, for every
  primitive, bit width and terminator combination, and the two must agree. That release does
  not yet align to a byte inside its byte-oriented reads (the runtime's main branch does, and
  0.11's generated code calls `AlignToByte` before each), so the oracle aligns explicitly before
  them; Ksyrt follows the main branch.

## Layout

Folders by the language's features, each owning its keys, their checking and their reading
(CLAUDE.md). The shared base, which every feature builds on:

| Folder | Holds |
|---|---|
| `Input` | `IBinaryInput`, `MemoryInput`, and the test inputs' production counterparts if any |
| `Streams` | the stream window value type; primitives, bit reads, terminated bytes, encodings |
| `Specs` | a `.ksy` loaded: the YAML read into keys with their lines and columns, `meta`, diagnostics, specs built in code, the `-` keys kept |
| `Expressions` | the expression language: parsing, types, evaluation, `KsValue` |

The features:

| Folder | Holds |
|---|---|
| `Types` | user types resolved, parameters, and the static size analysis |
| `Attributes` | a `seq` attribute: `type`, `size`/`size-eos`, `if`, `contents`, `valid`, `switch-on`, enums |
| `Repeats` | `repeat: expr / until / eos`, how each repeat's elements are found, element lookup, the checkpoint table and its look-back state |
| `Instances` | value instances and positioned instances |
| `Processing` | `process:`, the built-in processors, custom processors, the decoded-size cap |
| `Imports` | `meta/imports` and `IKsyImportResolver` |
| `OpaqueTypes` | types read by host code, registered by name |
| `Budgets` | the budget, query results (ready, failed, incomplete, pending), `KsError`, `Settle`, `StructureWalk`, `Locate` and index snapshots |
| `Tree` | the public tree a host walks, and node identity |
| `Dump` | the JSON writer in `ksdump`'s shape |

Out of the way of both, consumed by hosts rather than by the features:

| Folder | Holds |
|---|---|
| `Storage` | ready-made file-system implementations of the host-side contracts: `MappedInputSource`, `TempFileSpillStore` |

## Design

### Streams and objects

A **stream** (`KsStream`) is a value type: the input, a window `[start, end)`, and a byte
position with the bit-reading state. It is a mutable struct: reads advance the copy they are
called on, as Kaitai's sequential reads expect, and copying it forks an independent cursor, so
nothing is shared between readers. `size:` on an attribute opens a sub-stream over its bytes
(`ReadWindow`), which bounds everything under it - a child can never read past it, and a type it
does not understand is skipped cleanly. Sub-streams cost nothing but the struct; opening one
checks that its bytes have arrived (an O(1) length check), never reads them.

Every read returns a `ReadStatus` - `Done`, `EndOfStream` (final: past the window or a settled
input, or a terminator missing with `eos-error`) or `Incomplete` (past what has arrived of an
unsettled input) - and a read that is not `Done` leaves the stream unchanged, so it can be tried
again once the input grows. `bytes` and `str` reads return a `ByteRange` (absolute offset and
length), never an array; `KsEncoding.Decode` makes the string when the value is asked for. A
`strz` in UTF-16 or UTF-32 ends at a whole aligned unit of 2 or 4 zero bytes, as in Kaitai 0.11.
`size` with `terminator` is a terminator scan inside the sized window.

An **object** is an instance of a user type at a place in a stream, with its parameters and
parent. It holds, per attribute, a memo of what has been worked out: where the attribute starts,
how long it is, its value. All of it is filled in on demand:

- **An attribute's start** is the previous attribute's end - the one place a `seq` forces order,
  and it needs the previous attribute's **size**, not its contents.
- **An attribute's size** comes, cheapest first, from the static size analysis, from evaluating
  its `size:` expression, or - only when it has neither - from parsing it to see where it stops.
  Skipping a 2 GB `size: len` blob reads the eight bytes of `len`.
- **An `if`, a `size`, a `switch-on` or a `repeat-expr`** that names an earlier field reads that
  field, usually a small integer, and nothing else.
- **A value instance** is evaluated when asked for; a **positioned instance** (`pos:`) reads at
  its place when asked for - lazy by the language's own definition, and what ZIP's central
  directory and ISO's sector pointers are made of.

Memos are written once with an immutable result, and every result is a pure function of the
bytes and the spec, so two threads can only duplicate work, never disagree. No locks on the read
path.

### Expressions

Kaitai's expressions are statically typed, so each is parsed and checked once and evaluated any
number of times (`KsExpression.Compile`, then `Evaluate`). Evaluating re-parses nothing, looks
nothing up by name, and allocates nothing for an integer or boolean result - a `repeat-until`
condition run a million times is a million walks of a small tree.

- **Parsing** (`ExpressionParser`) gives a syntax tree whose every node records its offset and
  length in the text; `ExpressionDiagnostic.PositionIn` maps an offset to the `.ksy` line and
  column through the `SpecScalar` it came from (exactly for plain and single-quoted scalars on
  one line and for double-quoted ones without escapes; to the line for block scalars). A parse
  error is a diagnostic, never an exception. Precedence is Kaitai's grammar, which follows
  Python's: loosest first, `? :`, `or`, `and`, `not`, one non-chaining comparison, `|`, `^`,
  `&`, shifts, `+ -`, `* / %`, unary `-` and `~`, then postfix - so `a & 1 == 1` is
  `(a & 1) == 1`, unlike C. Literals: integers in four radixes with `_`, floats, raw `'...'` and
  escaped `"..."` strings, f-strings, byte-array and array literals (a literal of integer
  literals 0..255 is a byte array), enum literals with type paths. Upper-case names are invalid
  at parse time, as the compiler's ID check makes them. `ParseReference` parses a `type:` or
  `process:` reference with its argument expressions.
- **Types** (`KsType`): integers keep the width and signedness they were read as (`u1`..`u8`,
  `s1`..`s8`, `b2`..`b64`; `b1` is a boolean), and literals and arithmetic are plain `integer`;
  floats, booleans, strings, byte arrays, named enums, user types, arrays of any of these, the
  stream, and `any` (a `_parent` of several types, a ternary between user types), to which only
  `.as<T>` applies. The checker resolves names through `IExpressionScope` - what a bare name, an
  enum path or a type path means where the expression is, implemented by step 4 over the
  resolved spec - and user-type members through `IExpressionUserType`, each to a type and a
  slot; it resolves every operator and method against its operands' types and reports type
  errors at the offending node. `ResultType` is what step 4 checks an `if`, a `size` or a
  `repeat-expr` against.
- **Values** (`KsValue`, a 32-byte struct): an integer of -2^63..2^64-1 (a 64-bit pattern and an
  unsigned flag set only at 2^63 and above, so `s8` and `u8` both fit with one representation
  each), a double, a bool, or a reference - a string, a byte array (an array, or a `ByteRange`
  of an input read in place), an array (`IExpressionArray`), an enum value, a user-type object
  (`IExpressionObject`) or a stream (`IExpressionStream`; `KsStreamValue` is one over a
  `KsStream`). Evaluation reads bound names through `IExpressionRuntime` by slot. Failures -
  division by zero, an index out of range, `to_i` of a non-number, a failed cast - are
  `KsEvaluation` results with the failing node's offset; a runtime's incomplete or pending answer
  passes through. `and`, `or` and `? :` evaluate only what decides them.
- **Semantics where they differ from C#'s**: integer `/` rounds down (`-9837 / 13` is `-757`,
  `expr_int_div`); `%` is the C# runtime's `Mod`, never negative, and a divisor of zero or below
  fails (`-9837 % 13` is `4`, `expr_mod`); integers are exact over the whole range and wrap to
  the low 64 bits read as signed outside it; signed and unsigned compare by value; bitwise
  operators act as on infinite two's complement; `>>` is arithmetic and `<<` of 64 or more is 0;
  strings count, index, reverse and order by code point; byte arrays order as unsigned bytes then
  by length; `+` joins strings, byte arrays and arrays; integer `.as<uN>` truncates to the width.
  The methods are the guide's: `to_s` (integer), `to_i` (float, boolean, enum, string with an
  optional radix), `length`, `reverse`, `substring` (string), `length`/`size`, `first`, `last`,
  `min`, `max`, `to_s(encoding)` (byte array, the encoding a literal resolved at check time),
  `size`, `first`, `last`, `min`, `max` (array), `pos`, `size`, `eof` (stream); plus
  `sizeof<T>`, `bitsizeof<T>` and `x._sizeof`.

### Repeats

Arrays are the large-file case - a million ZIP entries, every cluster of a film. The spec says,
before anything is read, how each repeat's elements are found, and Ksyrt works that out once per
repeat when a spec is opened. Cheapest first:

- **Arithmetic**: elements of a fixed size. Element `i` is at `start + i × size`; constant time,
  nothing stored.
- **A table**: the format records where elements are (ZIP's central directory, ISO's sectors,
  MP4's sample tables), and the spec reaches them through `pos:` instances. Constant time, no walk.
- **A size-only walk**: variable-size elements whose size is known without parsing them (a
  length field, `size:`). Found by walking from the start reading only those sizes - close to the
  input's read speed.
- **A full-parse walk**: elements whose end is found only by parsing them (a terminator, a type
  with no size). The walk parses every element; CPU-bound, but still one forward pass. A host can
  say so up front ("this format is read from the start").

A walk records a **checkpoint** every 1,024 elements (element number → offset, in a growable
`long[]`), so reaching element `i` later costs a seek to the nearest checkpoint and at most 1,023
steps. Ten million elements cost about ten thousand longs.

**Look-back state.** An element whose value depends on earlier elements' values (delta encoding:
`value: _parent.samples[_index - 1].value + delta`) cannot be decoded from its offset alone. The
type checker finds these references statically:

- **A constant look-back** (`_index - k`): each checkpoint also stores the `k` values the
  dependency reads, so a jump restarts from the nearest checkpoint with its state.
- **An arbitrary look-back** (`items[some_expression]`): unbounded, so that array is only read
  forwards from the nearest checkpoint, and opening an element can cost more.

**Elements kept.** A walk keeps checkpoints, never elements. An element a query asks for is kept by
its array, one slot per element number, up to `ReadOptions.ElementsKeptPerArray` (256 by
default); one let go is read again from its block when asked, and gives the same answer. Designed
in "Step 10 in detail".

Counts:

- **`repeat-expr`**: the count is the expression's value, known up front, even when the elements
  are not.
- **`repeat-until` and `repeat: eos`**: the count is unknown until the walk reaches the end. The
  array reports "at least `n` so far" and whether its walk is complete.

Formats are defined forwards and bytes almost never say where the thing they belong to started,
so nothing is ever found by walking **backwards**. A later extension, only if a format needs it,
is **resync**: scan forward from a byte offset for a valid element start (a magic number and
`valid` checks, as MP3 frame sync does), marked as a heuristic with a Ksyrt `-` key.

### Budgets

Some answers are free (a fixed-size field's value) and some are a scan (the count of a
`repeat-until` over a 4 GB file). The caller decides how much it will pay:

- Every query takes a **budget** - bytes read and steps taken - and returns a result that is
  ready, failed, incomplete or **pending**.
- **`Settle(node, stopping)`** does the pending work with no budget, synchronously, honouring the
  `CancellationToken`. It is for a background thread, and publishes through the memos, so a
  later budgeted query finds it done.

### Walks and indexes: Ksyrt produces them, the host runs them

A walk's checkpoints are an index of the input, and an index has two halves that belong to
different owners:

- **What is recorded** - where element `n` starts, and its look-back state - needs the spec
  evaluated, so only Ksyrt can produce it. The checkpoints live in Ksyrt's graph, because that is
  what an element lookup reads.
- **Running the scan** - a background thread, cancellation, joining before the input is released,
  waiting for a growing input, progress, keeping the result across reopenings - is the host's.
  Ksyrt has no threads, and a host such as Argonaut already has all of it.

So Ksyrt offers a walk that can be resumed, with no thread of its own:

```csharp
public sealed class StructureWalk          // tree.Walk: every walked repeat, in input order
{
    /// One bounded slice, on whatever thread calls it. Progressed: call again. Complete: every
    /// repeat is walked. Incomplete: the input has not arrived that far yet - the host waits
    /// for it to grow (that is its decision, and it may block) and calls again.
    WalkStatus Advance(long byteBudget, CancellationToken stopping);

    long ReachedOffset { get; }            // how far the checkpoints cover, for progress
}
```

A host drives it in a loop on a background thread. Argonaut wraps it in one of its own background
indexes; a host with no such machinery runs the same loop in a `Task`. A host that never drives it
still works: an element past the walk comes back pending, and budgeted queries make slow progress
on their own. Checkpoints are published as the walk goes, without locks, so a long walk becomes
usable a part at a time.

**Which node holds a byte.** A viewer asks "the caret is at byte `X`: what is there?".
`tree.Locate(offset, budget)` answers top-down - the root attribute containing `X` (a few header
reads), then the element of a repeat containing it (arithmetic, a table, or the checkpoints),
then down into that element - and returns the path from the root, or pending when `X` is past
where the walk has reached.

**Keeping an index.** `tree.DetachIndex()` returns the finished checkpoints as an immutable
snapshot, and `spec.Open(input, options, kept)` accepts one back, so a host that reopens the same
spec over the same bytes does not walk again. Ksyrt checks that the snapshot was made by the same
spec; whether the bytes are the same is the host's to know (Argonaut keys it by origin and checks
the origin's version). A snapshot is plain data: nothing to dispose.

### Processed data and hooks

`process:` says a sized attribute's bytes are encoded - `zlib`, `xor(key)`, `rol(n)`/`ror(n)`,
or a custom processor - and its type is parsed from the *decoded* bytes, which exist nowhere in
the input. Everywhere else Ksyrt reads through windows on the input and copies nothing; decoded
bytes have to live somewhere. Real cases: a game save that is a small header and one zlib blob
holding everything else, a zlib stream inside a container (SWF, PNG's `IDAT`), a save XOR'd with a
key. Nodes under a processed attribute carry a stream identity of their own, which a host maps
back to the raw attribute's range.

**Transforms of one byte at a time need no buffer.** `xor` and `rol`/`ror` decode byte *i* from
input byte *i* and its position alone, so they are a **decoding view**: an `IBinaryInput` over
the raw attribute's window that transforms bytes as they are read. A span has to point at decoded
bytes, so the view decodes a block at a time into a few recent blocks, each a fresh immutable
array; memory is bounded per view, any size of attribute is readable, and it is as lazy as
everything else.

**zlib and custom processors are decoded into a buffer**, because a deflate stream cannot be
entered in the middle:

- **Decoding runs in `Settle`**, never on a budgeted query: the node is pending until its bytes
  are decoded and sealed. Readers never see a half-decoded buffer, which is what makes moving it
  from memory to a store (below) safe. Reading while decoding is still running is a later
  refinement; the growth contract already allows it, but the move would need care.
- **In memory up to a cap**, in chunks rather than one array, so it can pass 2 GB without
  needing one. The decoded size is not known until decoding ends, so the choice between memory
  and a store is made on the way, not up front.
- **Past the cap, into the host's store**, when one was passed: Ksyrt opens a spill buffer,
  copies the chunks in, returns them to the pool and carries on appending there. The default is
  `NoSpillStore.Instance`, which declines: the node fails with a message (`decoded size exceeds
  64 MB`) and the rest of the tree stays readable. Ksyrt cannot know whether a caller may write
  to disk, or where, so it never does unless asked; a host that wants spills passes a
  `TempFileSpillStore` (or its own store).
- **A guard against decompression bombs**: decoding also stops, failing the node, once the decoded
  size passes a multiple of the encoded size.
- **Decoded buffers are memos, kept with their attribute**: in its object, or with its element
  for a repeat. An array lets elements go past a bound (step 10), and a decoded element goes with
  its element and is decoded again if asked for; node equality is by path, so a host's row key
  still finds it. A spilled decode is kept by the tree and never let go, so it is never spilled
  twice. A tree-wide memory bound would make whether a node fails depend on what was decoded
  before it, which breaks "order never changes an answer". So the cap is per attribute and
  deterministic, and memory grows with the processed nodes kept - each at most the cap, the rest
  spilled or failed. Once sealed, a buffer's chunks never return to the pool: a byte value may
  still be reading them.
- **Later, only if a format needs it:** a seekable index over a deflate stream (zlib's `zran`
  technique - the decompressor's 32 KB window saved every few MB), which would let a host jump
  into the middle of a multi-GB compressed stream without storing what it decodes to.

The store is the host's; each buffer in it is Ksyrt's (see "Ownership" below):

```csharp
/// Where decoded bytes go once they outgrow memory. Supplied by the host and borrowed by
/// Ksyrt, never closed by it - the host owns its lifetime.
public interface ISpillStore
{
    /// A new buffer for one decoded attribute. The caller owns what this returns.
    ISpillBuffer Open(long sizeHint);
}

/// Written once, in order, by the decoder; read afterwards like any input. Before Seal it is an
/// input still arriving - LengthSettled is false - so Ksyrt's growth rules apply unchanged.
public interface ISpillBuffer : IBinaryInput, IDisposable
{
    void Append(ReadOnlySpan<byte> bytes);   // the decoding thread only
    void Seal();                             // LengthSettled is true from here on
}
```

Append-only because decoding produces bytes once, in order; a buffer is then a temp file written
sequentially and mapped on `Seal` - exactly what `TempFileSpillStore` does (below). Argonaut may
pass its own store instead, to put spills beside its spill-to-temp-file origins.

**The options belong to reading an input, not to the spec.** A loaded `.ksy` is reused across
inputs; the cap and the store are about one read of one input, so they are passed where the two
meet:

```csharp
using var tree = spec.Open(input, new ReadOptions
{
    DecodedMemoryCap = 64 << 20,     // default 64 MB
    MaxDecodedRatio = 1000,          // default: decoded may be at most 1000x the encoded size
    SpillStore = store,              // default NoSpillStore.Instance: over the cap, the node fails
    ElementsKeptPerArray = 256,      // default 256: elements each array keeps (step 10)
    DecodedElementsKeptPerArray = 4, // default 4: of those, how many keep their decoded bytes
});
```

### Storage helpers

`Ksyrt.Storage` holds ready-made implementations of the two contracts a host otherwise has to
write, so the common case - a file on disk, spills to the temp folder - is a line each, not a
class each. It is
a namespace of its own so that nothing in the core leans on it; hosts with their own byte
sources and stores (Argonaut) never touch it.

- **`MappedInputSource`** - an `IBinaryInput` over a file path, memory-mapped whole: one
  contiguous read-only view, so every span is served whole and nothing is copied. Its length is
  `new FileInfo(path).Length`, never the view's capacity (the OS rounds a view up to its page
  size, and the padding would read as data). Settled from birth. `IDisposable`; whoever
  constructs it disposes it, after every tree over it.
- **`TempFileSpillStore`** - an `ISpillStore` whose `Open` creates a new temporary file (in
  `Path.GetTempPath()` unless given a folder), opened with `FileOptions.DeleteOnClose` so a crash
  leaves nothing behind on Windows and the file is unlinked on close elsewhere. Each buffer
  appends sequentially through its `FileStream`; until `Seal` its `AvailableLength` is 0 and
  `LengthSettled` false, so reads are incomplete under the ordinary growth rules; `Seal` flushes
  and maps the file read-only, and reads are then served from the mapping. Disposing a buffer
  unmaps and closes (so deletes) its file. The store is `IDisposable` as a class - not through
  `ISpillStore` - and disposing it disposes any buffer still open, as a safety net.

**The default is no store at all.** `NoSpillStore.Instance` - an `ISpillStore` that declines -
is what `ReadOptions.SpillStore` holds unless set. It does no I/O, so it lives in the core
(`Processing`, beside `ISpillStore`), not in `Ksyrt.Storage`, and the core never references
`Ksyrt.Storage`. That keeps unit tests and every caller who has not opted in off the disk; a
caller who wants spills creates a `TempFileSpillStore`, passes it, and disposes it after the
trees that used it, like any store of its own. No temp file is created until a node first
outgrows the memory cap.

```csharp
using var spills = new TempFileSpillStore();
using var tree = spec.Open(input, new ReadOptions { SpillStore = spills });
```

**Custom processors** (`process: my_cipher(key)`) and **opaque types** are registered by name:
the escape hatch for whatever the language cannot describe. A custom processor says whether it is
a one-byte-at-a-time transform (a decoding view) or needs a buffer.

**Imports** resolve through an `IKsyImportResolver` the host supplies, so Ksyrt never touches the
file system.

### Ownership

Whoever opens something disposes it, one level at a time, and nobody releases what was handed to
them:

| Object | Opened by | Disposed by |
|---|---|---|
| the input (`IBinaryInput`) | host | host - Ksyrt never releases it, which is why it is not `IDisposable` |
| `ISpillStore`, passed in `ReadOptions` | host | host - it is not `IDisposable` through Ksyrt's API; Ksyrt only borrows it |
| a `TempFileSpillStore` | host | host - it is a store passed in, so the row above applies; dispose it after the trees that used it |
| a `MappedInputSource` | host | host - it is the input, so the first row applies |
| the tree, from `spec.Open(input, options)` | host | host - the tree is `IDisposable` |
| each `ISpillBuffer` | Ksyrt, through `store.Open` | Ksyrt - when the tree is disposed, or when decoding into it fails or is stopped; never when its element is let go, since the tree keeps a spilled decode for its life |
| a decoded buffer's chunks | Ksyrt, rented from the array pool | nobody, once sealed - they never return to the pool, since a byte value may still read them; the GC frees them once no element, node or value refers to them |
| an element an array keeps (its object, its decoded bytes) | Ksyrt, when a query asks for it | nobody - the array lets it go past `ElementsKeptPerArray` and the GC frees it once no node or value refers to it; nothing is disposed when it is let go, so nothing a node holds is freed under it |
| `tree.Walk` (`StructureWalk`) | Ksyrt, with the tree | nobody - it holds nothing of its own; the host stops driving it before disposing the tree |
| an index snapshot | Ksyrt, from `tree.DetachIndex()` | nobody - immutable data the host keeps as long as it likes |

The host must keep the input and any store it passed alive until it has disposed the tree.

### The public tree

What a host walks, deliberately UI-free:

- A **node** has a name, a kind (scalar, string, byte array, object, array), its type as text, its
  range (offset, size if known, and a bit offset and width for bit fields), its stream, its value
  (typed, decoded on demand), the enum name for an enum value, its `doc`, and its `-` keys.
- An object's **children** are its `seq` attributes in order, then its instances, each resolved
  only when asked for. An array's children are indexable as well as enumerable.
- Nodes are cheap structs referring into the memoised graph, so a host can drop them freely. A
  node inside an array's element holds that element's object, so it stays valid - with what was
  worked out through it - after the array lets the element go (step 10).
- Each node has an **identity** that stays the same for the life of the graph - the path of
  attribute and element numbers from the root - and two nodes are equal exactly when their paths
  are, whichever objects they were found through, so a host can use one as a row key.

### Specs

`KsySpec.Load` takes the file's text (a `string`, a `TextReader`, or a `Stream` of UTF-8 or
BOM-marked UTF-16/32): a spec is a few kilobytes read once, and YamlDotNet's parser reads
characters, so a UTF-8 span API would only decode first.

- **The YAML is read from YamlDotNet's parsing events** (MIT), not its deserializer (reflection,
  which trimming and AOT cannot see) and not its representation model (`YamlStream` keeps keys in
  a dictionary, so a duplicate key throws rather than being reported, and its tree would only be
  copied). The events give positions, styles and order directly, and a syntax error part-way
  keeps everything read before it.
- **A positioned tree**: `SpecMap` (keys in file order, unique, a lookup scanning a small map and
  hashing a large one), `SpecList` and `SpecScalar`, each with its 1-based line and column. A
  scalar keeps its text and its style; `Resolution` says what YAML's core schema makes of it
  (only a plain scalar is an integer, a boolean or null, so `0x10` and `"0x10"` differ), with
  Kaitai's integer forms (`0x`, `0o`, `0b`, `_`) and `Int128` so `s8` and `u8` enum values both
  fit. Keys starting with `-` are ordinary entries, listed by `ExtensionEntries`, never rejected.
  Aliases resolve to their anchor's node.
- **The structure, not the meaning**: `SpecType` (the top level, named by `meta/id`, and nested
  `types` with their parent), its `meta`, `doc`, `doc-ref`, `to-string`, `params`, `seq` in order,
  `instances` and `enums` in file order. Each attribute, instance and parameter is its positioned
  map: the features read their own keys from it, and the structure checks only key *names*
  against Kaitai's JSON schema for `.ksy` (plus `parent`, which the compiler has and the schema
  lacks), node kinds, identifiers, and that fields and enum numbers are unique. `meta` is read in
  full (`SpecMeta`): `endian` fixed or switched, the switch's `switch-on` and `cases` kept as
  positioned scalars for the expressions step; `encoding` is kept as text for the strings feature
  to check.
- **Diagnostics** (`SpecDiagnostic`: a `SpecProblem`, a position, a message) are collected, never
  thrown, and a bad part skips only itself.
- **Built in code**: `SpecTypeBuilder` (with `SpecMapBuilder` for any map's keys and
  `SpecEnumBuilder`) produces the same tree a file loads to, minus positions, and goes through the
  same checks (`KsySpec.FromDocument`), so every feature reads a built spec exactly as a file.
  Argonaut uses it to translate C and C# structs.
- **Written back out** (`ToYaml`) through YamlDotNet's emitter in Kaitai's layout, keeping order
  and styles, `\n` line ends everywhere; comments are not kept. A written spec loads back to the
  same content (`SameContent`: positions and meaning-neutral quoting ignored).

### Language versions

Kaitai Struct 2.0.0-alpha.1 (2026-11-26) breaks the language in a few places; everything else it
changes also goes into the next 1.x release. So there are two languages, and 0.x and 1.x are one
of them:

```csharp
public enum KsLanguage { V1, V2 }    // V1: 0.x and 1.x, which agree
```

**What 2.0 changes, for an interpreter** (from the announcement and the compiler's release notes;
re-check against the final release):

- **Enums** declare their underlying integer type in `type` and list their entries under
  `values`; the 0.x form (a bare map of numbers to names) is rejected. An enum's values must fit
  its type, and a field may use an enum only if its integer type fits the enum's. Enums gain
  `doc` and `doc-ref`.
- **Integer typing in expressions.** A literal takes the smallest type that fits (0..127 `s1`,
  128..255 `u1`, then the first of `s4`, `u4`, `s8`, `u8`); operands narrower than 32 bits are
  promoted to `s4` (except in `?:`); mixing a signed operand with `u4` or `u8` is an error, except
  `s8` with `u4`; negating an unsigned value, a literal outside 64 bits, and a constant shift past
  the promoted width are errors. Only a plain literal takes its type from its value (`~1` is
  `s4`).
- **Bit fields** (`bX`) are stored in the smallest unsigned type that fits (`b12` is `u2`), not
  `u8`. This changes results, not only what compiles: a 0.11 spec doing 64-bit arithmetic on a
  `b12` can compile under 2.0 and mean something else.
- **Not a change for an interpreter**: byte-aligned reads after bit reads now align in the
  runtimes rather than in generated code. The semantics are the same, and Ksyrt already does what
  the generated code did.
- **Imports**: the compiler no longer bundles the format library, so an absolute import
  (`/common/vlq_base128_le`) resolves only through the host's import resolver.

**The language belongs to the spec, not to an input.** It changes how a spec compiles - the enum
reader, the checker's integer rules, a bit field's type - and a spec is loaded once and opened
over many inputs. So it is decided at `KsySpec.Load`, never at `Open`:

```csharp
var spec = KsySpec.Load(text, new SpecOptions { AssumedLanguage = KsLanguage.V1 });
spec.Language          // what the spec is read as
spec.LanguageSource    // Declared, Inferred or Assumed: where that came from, for a host to show
```

**Which language a spec is read as**, first answer wins:

1. **`meta/ks-version`, when present.** In 0.x it is the minimum compiler version the spec
   needs, so below 2 is V1 and 2 or above is V2. (To confirm against 2.0's documentation or
   compiler source: neither the announcement nor the release notes say what `ks-version` means in
   2.0, whether it becomes required, or what its absence means.)
2. **The spec's own syntax.** An enum with `type` and `values` can only be V2; an enum that is a
   bare map of numbers can only be V1. Most specs have enums, so most are settled here. A spec
   with both forms is a diagnostic, not a guess.
3. **`SpecOptions.AssumedLanguage`**, V1 by default, because the format gallery and every spec
   written so far is 0.x. Integer typing cannot be detected - the same expression is valid in
   both and means different things - and that is the case the option is for.

**One engine, switched where the languages differ**: the enum reader in `Specs`, a typing-rules
object the checker and evaluator take in `Expressions`, and a bit field's storage type. Never a
forked copy of a feature. Kaitai's test suite for 2.0 is vendored beside the 0.11 one with a pass
list of its own, and every 0.11 conformance case keeps passing as V1.

## Testing

Almost none of the expected values are written by hand:

- **Unit tests per feature**: reading primitives in both byte and bit endiannesses, every
  encoding, spec loading and its diagnostics, the expression language with Kaitai's
  negative-number division and modulo.
- **The C# runtime as an oracle for `Streams`**: random bytes through both readers, for every
  primitive, bit width and terminator combination.
- **Conformance with `kaitai_struct_tests`.** A `.ksy` per language feature, binary inputs, and
  language-neutral expectations (`.kst`), each a pair of expressions - actual and expected - which
  Ksyrt evaluates with its own expression language. Vendored in `Ksyrt.Tests/Conformance`
  (licence checked), run by one parameterised test, with a committed list of which cases pass. A
  newly passing case fails the build until it is listed, and a regression fails it outright, so
  the count only grows.
- **Agreement with the reference compiler over the gallery.** A script, run by hand in a
  container holding the GPL compiler and `ksdump`, writes the reference JSON for each gallery
  format and its sample files. The JSON is committed; the tests compare Ksyrt's dump with it.
- **Laziness is tested, not trusted.** A counting input records every range read: the root of a
  synthetic 4 GB input (generated on the fly, never on disk) reads a few bytes; element 9,000,000
  of a fixed-size array reads only its own; skipping a sized blob reads only its length field.
- **Lazy equals eager.** For every conformance and gallery case, opening nodes in a random order
  gives the same dump as opening them in order.
- **Growth**: a growing test input, settling at chosen moments, for every feature that finalises
  something at the end of the data.
- **Robustness**: random and truncated inputs against the gallery formats never throw out of the
  tree API and never run past their budget.
- **Benchmarks** (BenchmarkDotNet) for primitive reads, expression evaluation, and a repeat walk
  per megabyte.

## Steps

Each step ends with its tests passing and the package usable for what it covers.

1. **Skeleton and reading** (done). `IBinaryInput` and `MemoryInput`; the stream value type,
   every primitive (`u1`-`u8`, `s1`-`s8`, `f4`, `f8`, `b1`-`b64` in both bit endiannesses),
   `bytes` with `size`/`size-eos`/`terminator`, `str`/`strz` with encodings (legacy code pages
   through `CodePagesEncodingProvider`), and the `KaitaiStream` oracle tests. The integer helpers
   (`Mod`, byte-array comparison) and `pad-right` moved to the steps that use them: expressions
   (3) and attributes (4).
2. **Specs** (done). YAML to keys with positions, the type tree and `meta`, diagnostics, specs
   built in code, the YAML writer. Kaitai's test-suite specs vendored in
   `Ksyrt.Tests/Conformance` (MIT; `formats/` and `formats_err/`): all 339 of `formats/` load
   with no diagnostic and round-trip through the writer; of the 156 deliberately broken specs,
   the 32 whose error is structural (names, unknown keys, `meta`, YAML) give their listed
   diagnostic, and the other 124 - errors of types, expressions and values - load clean and wait
   for the steps that own those checks.
3. **Expressions** (done). Parser, type checker, evaluator, with the expression-only
   conformance cases: the self-contained asserts of the suite's `.kst` files ported as unit tests
   (`Expressions/KstExpressionTests`, the actual side compiled from the vendored spec's own value
   instances); all 1,063 expressions and 1,198 `type`/`process` references of `formats/` parse;
   of `formats_err/`, the 13 whose error is a parse error give it at the compiler's offset, and
   the rest parse clean and wait for the checker over resolved names in step 4. BenchmarkDotNet
   runs from the test project; arithmetic, comparison and byte-range comparison allocate nothing.
4. **The lazy core** (done). `CompiledSpec` compiles a loaded spec lazily, an attribute on first
   use (`AttributePlan`); `KsObject` holds write-once memos and places a `seq` from the previous
   attribute's end, asking only that the bytes are there; `KsArray` finds elements by arithmetic
   when their size is fixed, otherwise by a forward walk keeping each element's start (eight
   bytes an element, no objects); `KsTree`/`KsNode` are the public tree (`Open` is an extension in
   `Ksyrt.Tree`). A node never throws: `process:`, imports, opaque types and a parse instance with
   no `pos` fail their node naming the feature, and siblings still place. `_io.pos` in an instance
   is where the first `seq` attribute that needs it starts, else the end of the `seq`, so no
   answer depends on read order (`LazyEqualsEagerTests`). Reads nest at most 96 deep. The
   conformance runner and `Conformance/passing.txt` are in, with the suite's inputs and `.kst`
   expectations vendored. Left for step 5: a walk allocates about 1 KB an element (a `Placement`
   and an object per element), and `TryGetCount` on an `until`/`eos` array walks unbudgeted.
5. **Large-file guarantees.** Static size analysis, each repeat's classification, arithmetic
   arrays, checkpoints with look-back state, budgets, `Settle` with cancellation, `StructureWalk`,
   `Locate`, index snapshots, and the counting, synthetic and growing input tests. Designed in
   "Step 5 in detail" below. **Done**, with what it found:
   - **Look-back reaches other instances, not the one being defined.** The checker rejects a
     value instance that reads itself (`value: _parent.samples[_index - 1].value + delta`) as a
     type-inference cycle, so the delta example cannot be written; an element reading a different
     instance of the elements before it (`pair = scaled + samples[_index - 1].scaled`) is carried
     by the checkpoints. Look-back the checkpoints cannot carry (a switch element, a terminator,
     `repeat-until`, `size-eos`, a reach over 8, a subscript other than `_index - k`) is
     `Arbitrary`: read forwards from the array's start, pending under a budget.
   - **A budget too small to finish one element, or one block of look-back steps, never makes
     progress**: such a node needs `Settle`, which the README says (step 7).
   - **Navigation under a budget** reaches pending nodes (`Budgeted(b)["a"][3]["c"]` while `a`
     is still pending) that resolve once their parents do, equal and hashing equal to the node
     they become - a host keys rows by them.
   - **Speed.** Allocation fell about 100x (a 100,000-record walk: 97 MB to 0.8 MB), at a cost
     of about 24% in walk time and 130 ns on a small read, from the struct `Placement` and the
     scratch objects. Kept: the read cost is invisible per row, and recovering the walk cost
     needed more branching on the kept-object path. The lever that matters is elsewhere: an
     element of a small user type costs about 170 ns, ten times a primitive element, which is
     seconds on a multi-GB file of small records. Profiling that is in step 6.
6. **Processing, hooks and imports.** First, a profile of the per-element cost of a user-type
   element in a walk (about 170 ns against about 18 ns for a primitive one), against a real
   format (a ZIP central directory, a container's chunk list), taking only changes that leave the
   code as clean or cleaner. Decoding views for `xor` and `rol`/`ror`; zlib into pooled
   chunks with the memory cap, the ratio guard, `ISpillStore` and eviction; `ReadOptions`;
   custom processors, opaque types, the import resolver. `NoSpillStore` as the default.
   `Ksyrt.Storage`: `TempFileSpillStore` and `MappedInputSource` (wanted earlier by tests and the
   README example, so it may land with step 4); tests that a store's files are gone once its
   buffers and the store are disposed, and that a store which never receives a spill creates none.
   **Ready for 2.0**, small and cheap: `meta/ks-version` read, `spec.Language` and
   `LanguageSource` (always V1 until step 8), and a spec in 2.0's enum syntax (or declaring
   `ks-version: 2` or above) loads with one clear diagnostic - "Kaitai Struct 2.0 specs are not
   supported yet" - rather than unknown-key errors. Designed in "Step 6 in detail" below.
   **Done**, with what it found:
   - **The walk profile**: about 680 ns a ZIP-directory-shaped entry of 20 attributes, about 34 ns
     an attribute in placing (copies of the 40-byte `Placement`, which holds a reference and so
     pays a write barrier, the budget's thread-static, a try/finally) and a quarter of the time in
     `size: name_length`-style expressions reading a primitive through the general path. Three
     clean savings were taken (about 5%); a fast path for a bare-name `size` and a restructured
     `Placement` were not, as neither leaves the code cleaner.
   - **Only Ksyrt's own transforms are views.** A host's code may throw, and an input has no way
     to say so - a view failing part-way served bytes before the failure and none after, and a
     byte value over it threw out of the tree API. So a host `IKsByteTransform` is decoded into a
     buffer like a decoder (pending under a budget, capped, its exceptions an error on its node);
     what it buys a host is the simpler interface. A view charges no bytes for the block it
     decodes: a 64 KB block is bounded work, and the reads through it are charged as any read.
   - `rol`/`ror` amounts are taken modulo 8 (the C# runtime refuses above 7). `process:` arguments
     see `_io.pos` just past the raw bytes, as the `dynarg` cases require. `KsErrorKind.Decoding`
     covers corrupt, capped, bombed and host-thrown decodes. `ISpillStore.Open` returns null to
     decline. A processed attribute's own `Status` reads its value, so a zlib node is pending
     under a budget: a host drawing rows budgets its status queries.
   - `KsNode.DecodedFrom` is the node itself for any processed attribute - its own `Range` is its
     raw bytes, its contents count in the decoded bytes - and otherwise the processed attribute
     whose decoded stream the node's stream is, which also covers `io: _parent.x._io` instances.
   - **Imports**: without a resolver a spec with imports is one `ImportNotFound` per import, so the
     corpus tests load through one. An import whose text is the spec being loaded is that spec,
     which is how a circular import back to the root keeps one type identity. `_parent` and
     `_root` follow Kaitai's generated code across specs: an object of another spec's type has no
     `_parent`, and its `_root` is itself if it is that spec's top-level type, otherwise null. A
     missing `_parent` is now null, not a failure. `spec.Imports` is the transitive closure in
     identity order, searched after local names. `meta_high_ks_version` is now a structural
     `UnsupportedLanguage` error, and the three `formats_err` import-parameter cases wait for
     argument-type checks against imported parameters.
   - The vendored `vlq_base128_le.ksy` is reproduced, not copied, and credited so.
   - A tree keeps its spill buffers in an immutable list closed by `Dispose`, so a `Settle` that
     publishes after disposal disposes its own, and a tree that never spills allocates nothing
     for it (a queue cost about 1 KB an open).
7. **Complete.** The `ksdump`-shaped JSON writer, the gallery agreement tests, robustness tests,
   benchmarks, the README's list of what is unsupported and where Ksyrt differs, the README's
   usage example (below), a first package release. The README's quick start (reading values,
   with a nested and repeated example), browsing a file in a UI, and custom processors are in already, run by `Tree/ReadmeTests`; the README stays that short, and
   everything else is the API's documentation comments. Left of the example below: the read 1 GB
   into a sparse file through a counting input. Designed in "Step 7 in detail" below.
   **Done**, with what it found:
   - **`ksdump`'s real shape** is not what memory suggested: members sorted by name (`seq`,
     instances and parameters together, `_`-names left out), an absent member omitted (`null` only
     as an array element), bytes as one string of upper-case hex pairs, an enum as
     `<enum>_<member>`. `KsDump` writes exactly that and nothing else; sorting buffers each
     object's members, and a blob becomes a string three characters a byte, which the doc comment
     says. References are made by compiler 0.11 and visualizer 0.11 in a container pinned by image
     digest; `ksdump` takes one `-I`, so absolute imports resolve under the formats root.
   - **Agreement**: nine of the thirteen formats agree outright (`wav` was dropped after review: its
     licence, BSD-3-Clause-Attribution, was the only one not CC0 or MIT, and `avi` covers the same
     RIFF structures); ELF and Mach-O agree once an
     instance with no `pos` is read where `_io.pos` is in an instance (now supported: it is where a
     compiled parser finds the stream, and a function of the spec); png's three differences and
     sqlite3's crash are bugs of the reference (Ruby's `to_s` relabelling a byte string in place, and
     the format's `as_str` reading a nil size), listed in `Gallery/differences.txt`.
   - **Bugs found**: a type holding itself with `parent: _parent` (ELF's `verdaux_entry`) made its
     own parent type unknown; a dump of a repeat failing part-way wrote its error twice; random test
     orders were seeded from `string.GetHashCode`, randomised per process, so a failure could not be
     reproduced. A 126,000-dump robustness hunt found nothing more.
   - **`formats_err`**: all 154 error specs give their error at the compiler's line, through
     `SpecProblem`s added for names, types, arguments, ranges and encodings; where `Check` is looser
     or stricter than the compiler is listed in `Conformance/README.md`.
   - Samples are made by one standard-library Python script with fixed inputs, so they rebuild
     byte for byte without the container. The format library has no `tar`.
   - The one conformance case left, `debug_array_user_current_excluded`, is a difference of
     meaning, not of debug data: an element reading its own array's `size` sees the whole count in
     Ksyrt and the elements read so far in a compiled parser. The README lists it.
   - An allocation test measured inside tiered compilation's warm-up and flaked under load; it
     now measures the steady state.
8. **Kaitai Struct 2.0**, once 2.0 reaches beta (its integer rules are still work in progress in
   the alpha, so building against them earlier would be built twice). `KsLanguage.V2` end to end
   as "Language versions" describes: the enum syntax, the integer typing rules in the checker and
   the evaluator, bit fields' storage types, `SpecOptions.AssumedLanguage`, and the 2.0 test suite
   vendored with its own pass list. The YAML writer writes a spec in the language it was read as.

9. **The MCP server.** `ksyrt-mcp`, a host of Ksyrt that an AI drives over the Model Context
   Protocol: open a file with a spec (a path, or text the model wrote), list nodes in a compact
   line format, get a value in full, locate an offset, read raw hex. A self-contained, single-file,
   trimmed executable per platform, with a command-line mode for agents without an MCP client.
   Independent of step 8, so it does not wait for it. Designed in "Step 9 in detail" below.
   **Done**, with what it found:
   - **Trimming needs nothing from the core.** The YAML loader (`Parser`, no deserializer),
     imports, `Check`, code-page strings and the SDK's JSON all work in the trimmed binary with no
     annotation: the `Published` tests run every subcommand, `check` of all 20 gallery specs, a
     legacy-encoding `str` and one stdio MCP session against it. 13.7 MB on osx-arm64.
   - **Settling an object is the wrong default.** Settling the root on `open` spent the full 10
     seconds walking a 2 GB file's repeat that the listing did not need; objects are now listed
     under the budget and only values and arrays asked for are settled.
   - **The public tree gives no end for an object or the root** (`KsRange.Length` is -1), so
     their lines show `@offset` alone, and a `str` node's length is known only by decoding it, so
     a listing's 64-character cut does not bound the work: a huge string is bounded by the call's
     budget. Both are candidates for the core's API.
   - The SDK's package brings only the hosting abstractions, so `Microsoft.Extensions.Hosting` is
     added (`Host.CreateEmptyApplicationBuilder`, no configuration sources). The SDK is
     Apache-2.0 with MIT parts; its licence and notices are vendored in `Ksyrt.Mcp/Licenses` and
     ship with each release.
   - The subcommands take `--import-dir`, since an absolute import has no other way to resolve.
10. **Bounded caching.** An array keeps the elements queries ask for up to a bound the host sets
   when it opens a tree (`ReadOptions.ElementsKeptPerArray`), and lets the rest go; one let go is
   read again from its block when asked. Decoded elements go with their element, at most
   `ReadOptions.DecodedElementsKeptPerArray` (4) an array; spilled ones stay with the tree. Node equality becomes structural, as its hash already
   is, so a node found again equals the one a host kept. Released as 0.2.0, before step 8 and
   before Argonaut builds its panel over node identities (its 2.2), which pins 0.1.0 until then.
   Designed in "Step 10 in detail" below.

"Complete" means: every conformance case is either passing or on a written list with a reason,
the gallery formats agree with the reference compiler, and the laziness tests hold.

### Step 5 in detail: large-file guarantees

Step 4 left a correct graph that does too much work, and keeps too much, on a big input: a walk
keeps every element's start, allocates about 1 KB an element, and runs to wherever it is asked
with no limit. Step 5 makes the cost of every query bounded and visible. In order of dependency:

**1. A walk allocates nothing per element.** The walk's cost is what a host pays for every
megabyte, so this comes first, with a test that holds it.

- `Placement` becomes a `readonly struct`. A memo still publishes by compare-and-swap, so
  `MemberMemo` boxes a placement once, when it is kept - one per attribute per kept object, not
  one per element walked.
- A walk reuses one transient element object per nesting level instead of making one per
  element: `KsObject` gains a reset to a new start (clearing its memos) that only a walk may
  call, on an object that `TransientChildren` made and so nothing outside the walk can hold.
  Child objects created inside it are transient the same way, and are dropped with the reset.
- The `EvaluationContext` of a walk is already reused; nothing else on the loop may allocate.
- **Test**: walking 1,000,000 elements of a size-only format (a length-prefixed record) allocates
  under 64 bytes an element, measured with `GC.GetAllocatedBytesForCurrentThread` around the
  walk, and the same for a fixed-size user type through `Locate`. `ReadBenchmarks` gains a walk
  per megabyte for each repeat class.

**2. Each repeat's class, from the spec.** Worked out once per attribute when it is compiled, and
public, because a host says "this format is read from the start" from it before anything is read
(Argonaut's 2.3):

```csharp
public enum RepeatAccess { Arithmetic, SizeOnlyWalk, FullParseWalk }
```

- **Arithmetic**: `repeat: expr` with a fixed element size (`ElementPlan.FixedBits`, which step 4
  has). Static size analysis is extended where it is cheap: a `switch-on` whose cases (and
  default) all have one fixed size is fixed; an `if` is not, ever.
- **SizeOnlyWalk**: the element's end comes from sizes alone - a sized element (`size:`), or a
  user type whose `seq` is placed by `size:`, fixed sizes and the small integers they name - with
  no terminator, no `repeat: until` condition reading element values, and no nested walk.
- **FullParseWalk**: anything else (a terminator, `size-eos` inside an unsized element, a nested
  unsized repeat, a `repeat-until` testing a value).
- Exposed as `KsNode.RepeatAccess` (null for a node that is not an array) and, without opening an
  input, by `spec.AnalyseRepeats()` in `Ksyrt.Tree`: every repeated attribute by type path and
  name, with its class and look-back kind (below). Tables (`pos:` instances) are not repeats and
  need no class: they are constant time already.

**3. Checkpoints instead of every start.** A walk keeps a **checkpoint every 1,024 elements**
(element `k × 1024` → its start bit, in a growable `long[]`), so ten million elements cost about
ten thousand longs.

- Element `i` is found from checkpoint `i / 1024` and at most 1,023 placements forward.
- Drawing rows asks for consecutive elements, which would cost up to 1,023 steps each. So an array
  also keeps a **few recent blocks**: the starts of whole 1,024-element blocks it stepped through
  (8 KB each), at most four, in an immutable array replaced by compare-and-swap, the oldest
  dropped. Memory stays bounded per array; scrolling costs one block walk per 1,024 rows.
- The snapshot rules of step 4 stay: published immutable, only ever replaced by one that reached
  further, slots past the published count harmless because every walk writes the same values.
- An `until`/`eos` array reports "at least `n`" (`ElementsFound`) and whether it is complete, as
  now.

**4. Look-back state.** The checker finds, per repeated attribute, the references its element's
expressions make to the same array:

- **None**: the element is placed and read from its start alone.
- **Constant** (`_parent.items[_index - k].member`, `k` constant, `member` a `seq` scalar or a
  value instance of the element type, one level deep): each checkpoint stores the `k` values the
  references read (`KsValue`, a struct, so `k × members` values a checkpoint). Restarting at a
  checkpoint seeds the elements before it as stubs whose memo for that member is already
  published. Stepping forward from a checkpoint is iterative and keeps a sliding window of the
  last `k` element objects, so `items[_index - 1]` finds the previous element there and never
  recurses - which is what makes a delta-encoded array of a million elements readable at all
  (today it recurses to element 0 and hits the nesting limit).
- **Arbitrary** (any other reference to the array from its elements): forward only. Reading
  element `i` steps from the array's start with a window over everything; under a budget it comes
  back pending rather than running long. `AnalyseRepeats` reports it, so a host can say so.

**5. Budgets.** A budget is a meter of work, carried by the node a host asks through:

```csharp
public sealed class KsBudget
{
    public KsBudget(long bytesRead, long steps);   // what the queries through it may spend, together
    public static KsBudget Unlimited { get; }      // what an unbudgeted node uses
    public bool IsSpent { get; }
    public void Refill();                          // back to what it was made with: one per frame
}

KsNode Budgeted(KsBudget budget);                  // this node, and every node reached from it, metered
```

- A node made by `Budgeted` carries the budget, and so does every child, element and `Locate`
  path reached from it; a node without one is unlimited, which is right for small formats and for
  a background thread, and wrong for drawing - the README says so. Node equality ignores the
  budget.
- Every public member that can do work (`ReadValue`, `Status`, `Range`, the indexers,
  `TryGetCount`, `ElementsFound`, the enumerator) installs the node's meter for the call, in a
  thread-static scope, and the internals charge it where work happens: bytes read through
  `KsStream` (not `CanRead`, which reads nothing), and one step per element placed or attribute
  placed. Past the budget, the work stops and comes back **pending** - `KsEvaluation.Pending`,
  `KsNodeStatus.Pending` - with the progress made so far published, so asking again (with a
  refilled budget, or after a settle) carries on rather than starting over.
- **Pending is never memoised**, exactly like `Incomplete` and the nesting limit
  (`KsObject.IsTransient`): every place step 4 refuses to publish `Incomplete` refuses `Pending`
  too, and an expression that meets a pending operand is pending, not failed. This is the step's
  main correctness risk; the tests below check it at each memo.
- The runtime still never blocks and has no threads. A budget is not thread-safe and belongs to
  one thread's queries at a time.

**6. `Settle`.** `tree.Settle(node, CancellationToken stopping)` does a node's pending work with
no budget, on the calling thread, checking `stopping` at every step: its value for a scalar, its
end for an object, its count and end for an array - not its descendants. It returns `Done`,
`Incomplete` (the input has not arrived; the host waits and calls again) or `Stopped`. Stopping is
transient like pending: nothing half-done is kept, but everything finished before it is.

**7. `StructureWalk`.** `tree.Walk` walks, in input order, every repeat on the **kept spine**: the
root, and the objects of its `seq` attributes that are not repeated, recursively. Arrays inside an
element are not walked: elements are transient, and `Locate` walks inside the one element it needs.

```csharp
public sealed class StructureWalk
{
    WalkStatus Advance(long byteBudget, CancellationToken stopping); // Progressed, Complete, Incomplete
    long ReachedOffset { get; }                                      // absolute byte the checkpoints cover
}
```

- `byteBudget` is **distance covered in the input**, not bytes read: a size-only walk covers a
  4 MB slice reading a few kilobytes, and progress is reported in the input's terms.
- It drives the same `Advance` the arrays use, so its checkpoints are the ones lookups read.
- `Incomplete` when the walk reached what has arrived of an unsettled input; the host waits
  (`WaitForLength`) and calls again. It holds nothing of its own (the Ownership table).

**8. `Locate`.** `tree.Locate(long offset, KsBudget budget)` returns the path from the root to the
deepest node whose range holds byte `offset`, or pending:

- An object: its `seq` attributes are placed in order until one holds the offset (instances are
  not searched - a positioned instance is somewhere else by definition).
- An array: arithmetic, or a binary search over the checkpoints and recent blocks, then steps
  within the block; past the walk's reach it walks under the budget and comes back pending if the
  budget runs out first.
- Descends into a user-type element or a sized sub-stream; stops at a scalar, a string or bytes.
- `KsLocation`: a status (`Found`, `Pending`, `Incomplete`, `Outside` - before the root or past
  its end) and the nodes root first, each carrying the budget.

**9. Index snapshots.** `tree.DetachIndex()` returns a `KsIndexSnapshot`: plain immutable data -
the spec's fingerprint (a SHA-256 of its YAML as `ToYaml` writes it, computed once per
`CompiledSpec`), the tree's start, and for each walked array on the kept spine its path, its
checkpoints, its look-back values and how its walk ended (complete, failed, or open at a count).
`spec.Open(input, at, kept)` adopts a snapshot whose fingerprint and start match, and ignores one
that does not (`KsTree.AdoptedIndex` says which). Whether the bytes are the same is the host's to
know. Recent blocks are not kept: they are a cache.

**Tests**, beside each piece's own:

- **Counting input**: element 9,000,000 of a size-only walk after `StructureWalk` reads only the
  checkpoint's block; `Locate` of a byte 3 GB into a synthetic input reads the headers on its path
  and the steps of one block; a snapshot adopted into a new tree answers the same with no walk.
- **Budgets**: a query with a small budget comes back pending and its progress persists; the next
  query with a refilled budget carries on; a pending result never ends up in a memo (read pending,
  refill, read again: the value is right, at every memo kind - placement, value instance, array
  count, element object).
- **Growing input**: `StructureWalk` stops `Incomplete` at what has arrived and resumes as the
  input grows; an `eos` array's count is not final until the input settles; `Settle` waits for
  nothing and returns `Incomplete`.
- **Look-back**: a delta-encoded array of 1,000,000 elements reads element 999,999 correctly,
  bounded by the checkpoint, with no nesting-limit error; an arbitrary look-back is reported and
  comes back pending under a small budget.
- **Lazy equals eager** and the conformance pass list still hold; random budgets in the lazy
  equals eager test (refilling until done) give the same answers.

### Step 6 in detail: processing, hooks and imports

Step 5 left every query bounded and every repeat classified; what is left of the language is
what the input does not hold directly - bytes that must be decoded, types defined in other files
or by the host - and the files a host would otherwise write itself. 42 conformance cases wait on
it: 23 on `process:`, 16 on imports, 2 on opaque types (step 4's count). In order:

**0. A walk profile first.** An element of a small user type costs about 170 ns in a walk, ten
times a primitive one; on a 4 GB file of 40-byte records that is seventeen seconds. Before any
feature work: a BenchmarkDotNet walk over a ZIP-central-directory-shaped spec (a user type of
`u2`/`u4` fields and a name sized by one of them, in the test project, no gallery file needed)
and a chunk list (`u4` type, `u4` length, `size: length` body), profiled for where the time goes.
A change is taken only if the code ends as clean or cleaner - no extra branches, flags or
duplication to win nanoseconds - and each one taken is reported with its numbers. A finding with
no clean fix is written down, not forced.

**1. `ReadOptions`.** What belongs to one read of one input, passed at `Open`:

```csharp
public sealed class ReadOptions
{
    public long DecodedMemoryCap { get; init; } = 64 << 20;     // per processed attribute
    public int MaxDecodedRatio { get; init; } = 1000;           // decoded / encoded, at most
    public ISpillStore SpillStore { get; init; } = NoSpillStore.Instance;
    public KsProcessorRegistry? Processors { get; init; }       // custom processors by name
    public KsIndexSnapshot? KeptIndex { get; init; }            // was Open's `kept` argument
}

spec.Open(input)  spec.Open(input, at)  spec.Open(input, options)  spec.Open(input, at, options)
```

The `kept` overload goes; its argument is `ReadOptions.KeptIndex`. `ReadOptions` is immutable and
may be shared by any number of opens.

**2. What `process:` means here.** Kaitai's order, checked against `process_bytes_pad_term`: the
raw bytes are read (`size`, `size-eos` or `terminator`), trimmed by `pad-right` and the
terminator, and only then decoded; the value or the type is read from the decoded bytes.

- **Placing never decodes.** A processed attribute is placed from its raw size alone, so
  everything after it places as before. Decoding happens when its value or its object is asked
  for. A walk over processed elements decodes nothing unless something it must evaluate reads
  inside one.
- The compiled plan gains a `ProcessPlan`: the processor (`Xor`, `RotateLeft`, `RotateRight`,
  `Zlib`, or `Custom` by its dotted name as written) and its argument expressions, checked like
  any other. The `Unsupported` for `process:` goes.
- **Arguments are evaluated per attribute and per element** in the attribute's context, so
  `xor(_index)` and `my_custom_fx(_io.pos + 13 * _index, ...)` work (the `dynarg` cases).
- The decoded bytes are an `IBinaryInput` of their own, the **processed stream**. A bytes value
  is a range of it; a typed attribute's object reads a `KsStream` over the whole of it, so `_io`
  inside is the decoded stream (`_io.size` its decoded length) and `io: _parent.blocks[0]._io`
  reaches it.
- **The processed stream is memoised where the attribute's object would be**: the member memo
  for a single attribute, the array's sparse element memo for an element, both written once by
  compare-and-swap. A transient element (a walk's) keeps it only as long as itself. A bytes value
  read twice does not decode twice.
- **Nodes under a processed attribute** report ranges in the decoded stream.
  `KsNode.DecodedFrom` is the processed attribute whose decoded bytes the node's `Range` counts
  in - the nearest one above it, or itself for a processed bytes node - and an invalid node
  (`IsValid` false) when the range is of the tree's input. The host maps a decoded range back to
  `DecodedFrom.Range`, the raw bytes.
- **`Locate` and `StructureWalk` stop at a processed attribute**: an offset of the input cannot
  name a byte of decoded data, and decoding is `Settle`'s to schedule. `Locate` returns the
  processed node as the deepest; the walk does not enter it, and index snapshots record nothing
  under it.

**3. Decoding views: `xor`, `rol`, `ror`, and custom byte transforms.** Byte *i* of the output
depends on byte *i* of the raw bytes and *i* alone, so the stream is a view over the raw range,
the same for any size of attribute:

- `DecodingView : IBinaryInput` over (raw input, raw range, an `IKsByteTransform`). A span must
  point at decoded bytes, so the view decodes a **block of 64 KB** (or the whole range, if
  shorter) into a fresh array when a read first needs it, and keeps at most four recent blocks,
  as an immutable array replaced by compare-and-swap, the oldest dropped. A span handed out stays
  valid after its block is dropped - it holds the array - and no block is ever written after it
  is published, so nothing is pooled. `CopyTo` decodes straight into the destination and
  allocates nothing.
- Its length and settledness are the raw range's: settled when the raw bytes are all there, and
  an incomplete read under it is incomplete, as anywhere else.
- `xor` takes an integer (one byte) or a byte array (cycled), `rol(n)`/`ror(n)` a bit count
  taken modulo 8 - ported from the C# runtime's `ProcessXor` and `ProcessRotateLeft`. A byte
  array key of length zero fails the node.
- Budget: decoding a block charges the bytes it reads, like any read.

**4. Buffered decoding: `zlib` and custom decoders.** A deflate stream cannot be entered in the
middle, so these decode once, start to end, into a `DecodedBuffer`:

- **Under a budget the node is pending until decoded**: a budgeted query never starts a decode.
  `Settle` on the node (or any node that needs it) decodes it, checking `stopping` between
  writes; an unbudgeted query (`KsBudget.Unlimited`) decodes inline, which is what small formats
  and the conformance runner use. A stopped decode keeps nothing - the buffer, and any spill
  buffer it opened, is disposed - and is not memoised, like `Pending` and `Incomplete`.
- **Readers never see a half-decoded buffer.** The processed stream is published only once
  sealed.
- **In memory up to `DecodedMemoryCap`**, in 1 MB chunks rented from `ArrayPool` while decoding;
  once sealed, a buffer's chunks are its own for life and never go back to the pool, because a
  byte value may still be reading them. A span is served a chunk at a time - short at a chunk's
  end, as the input contract allows.
- **Past the cap**, the decoder opens `SpillStore.Open(sizeHint)`, copies the chunks in, returns
  them to the pool and appends from there on; `Seal` publishes it. `NoSpillStore.Instance`
  declines (`Open` returns null), and the node fails: `decoded size exceeds 64 MB` (the cap as
  set). The cap is per attribute, so whether a node fails never depends on what else was
  decoded.
- **Ratio guard**: past `MaxDecodedRatio` times the raw length (and at least 1 MB, so a tiny
  stream is not refused for decoding to a page), decoding stops and the node fails.
- **Spill buffers belong to the tree** (the Ownership table): a tree keeps every one it opened,
  thread-safely, and disposes them in its `Dispose`. A failed or stopped decode disposes its own.
- **`zlib`** is `System.IO.Compression.ZLibStream` over a read-only `Stream` on the raw range
  (an internal `InputRangeStream`, reading through `CopyTo`); a corrupt stream fails the node
  with the decompressor's message. Checked against `zlib_with_header_78` and `zlib_surrounded`.

**5. Custom processors**, registered by the dotted name a spec writes:

```csharp
public sealed class KsProcessorRegistry          // built once by the host, then read-only
{
    public KsProcessorRegistry AddTransform(string name, Func<IReadOnlyList<KsValue>, IKsByteTransform> make);
    public KsProcessorRegistry AddDecoder(string name, Func<IReadOnlyList<KsValue>, IKsDecoder> make);
}

public interface IKsByteTransform                 // byte i from byte i and i alone: a view
{
    void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded);   // index: of encoded[0] in the attribute
}

public interface IKsDecoder                       // anything else: buffered, in Settle
{
    void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping);
}

public interface IKsDecodedSink
{
    bool Write(ReadOnlySpan<byte> bytes);         // false: stop - the cap, the ratio, or stopping; later writes are ignored
}
```

- The built-in processors are implementations of the same two interfaces, so the view and the
  buffer have one path each.
- A name not registered fails the node: `the custom processor 'my_cipher' is not registered`.
- **Host code may throw; Ksyrt does not.** An exception from `make`, `Decode` or a transform is
  caught and fails the node with its message - the one place the runtime catches what it did not
  throw, because the tree API never throws.
- The suite's two processors are written in `Ksyrt.Tests/Support`, from what the expected values
  show: `my_custom_fx(key, flag, bytes)` adds `flag ? key : -key` to every byte (a transform),
  and `nested.deeply.custom_fx(key)` wraps the bytes in `_` (a decoder, since it changes the
  length).

**6. Imports.** Resolved at `Load`, through a resolver the host supplies, so Ksyrt never touches
the file system:

```csharp
public sealed class SpecOptions
{
    public IKsyImportResolver? ImportResolver { get; init; }
    public IReadOnlyDictionary<string, KsySpec>? OpaqueTypes { get; init; }   // item 7
}

public interface IKsyImportResolver
{
    /// The spec `path` names, as written in `meta/imports`, imported by the spec `importer`
    /// identifies (null: the spec being loaded). Null when there is none.
    KsyImport? Resolve(string path, string? importer);
}

public sealed record KsyImport(string Identity, string Text);   // Identity: the same file, the same text, every time

KsySpec.Load(text, options)    // and the Stream and TextReader overloads
spec.Imports                   // the specs loaded, transitively, each once
```

- Loading follows imports transitively, each `Identity` once, so a circular import
  (`imports_circular_a`/`_b`) loads both and stops. An import not found is a diagnostic at its
  entry, `SpecProblem.ImportNotFound`; an imported spec's own diagnostics are reported too, each
  naming the identity it came from (`SpecDiagnostic.Source`, null for the spec loaded).
- **Name resolution as Kaitai's compiler does it**: an imported spec's top-level type is visible
  by its `meta/id`, its nested types and enums through `::`
  (`imported::nested`, `imported::some_enum`); a local name wins over an imported one
  (`name_clash_import_vs_inst`). Each type keeps its own file's `meta` - endianness, encoding,
  bit endianness - wherever it is used.
- `CompiledSpec` compiles across specs; an imported type used by two specs loaded separately is
  compiled once per loaded spec, which is simple and correct.
- **The spec's fingerprint covers its imports**: SHA-256 of the spec's YAML, then each import's
  identity and YAML in identity order, so a snapshot made before an import changed is not
  adopted.
- **`Ksyrt.Storage.DirectoryImportResolver`**: a relative path from the importer's folder, an
  absolute one (`/common/vlq_base128_le`) from each search folder in turn, `.ksy` appended,
  identity the full path. The conformance runner uses it over `formats/` with `formats/ks_path`
  and a vendored `vlq_base128_le.ksy` from the format gallery (CC0, credited) as search folders.
- Without a resolver, a spec with imports is one diagnostic per import, and the "imports are not
  supported yet" wording elsewhere goes.

**7. Opaque types.** With `ks-opaque-types: true`, a type name defined nowhere - not locally, not
imported - is an opaque type. Kaitai leaves it to hand-written code; Ksyrt takes it from
`SpecOptions.OpaqueTypes`, a spec per name whose top-level type is used, with its parameters
(`opaque_with_param`) - which is how the suite's own cases are built, the opaque type being
another `.ksy` compiled separately.

- An opaque name with no entry fails the attribute: `the opaque type 'hello_world' is not
  supplied`.
- An opaque type read by host code rather than by a spec is **not supported** and listed so: it
  would have to produce nodes of its own, and nothing yet asks for it.

**8. `Ksyrt.Storage`.** The two ready-made implementations "Storage helpers" describes:
`MappedInputSource` (length from `FileInfo`, never the view's capacity; settled from birth;
`IDisposable`) and `TempFileSpillStore` (`DeleteOnClose`, sequential appends, mapped on `Seal`,
`AvailableLength` 0 and unsettled before it; disposing the store disposes any buffer still
open), plus `DirectoryImportResolver`. `NoSpillStore` is in the core, in `Processing`.
`LayoutTests` checks that nothing outside `Ksyrt.Storage` references it.

**9. Ready for 2.0.** `KsLanguage { V1, V2 }`, `spec.Language` (always `V1` until step 8) and
`spec.LanguageSource` (`Declared` from `meta/ks-version`, `Inferred` from an enum's form,
`Assumed` otherwise). A spec that declares `ks-version` 2 or above, or has an enum in 2.0's form
(a map with `type` and `values`), loads with one diagnostic, `SpecProblem.UnsupportedLanguage`
"Kaitai Struct 2.0 specs are not supported yet", in place of the unknown-key errors it would
otherwise give.

**Tests**, beside each piece's own:

- **Conformance**: the `process_*`, `zlib_*`, import and opaque cases pass and are listed, with
  the runner passing `ReadOptions` holding the suite's processors and `SpecOptions` holding the
  resolver and the opaque specs (`hello_world`, `params_def`, `opaque_external_type_02_child`,
  `term_strz`). Lazy equals eager holds over them, with random budgets settled to the end.
- **Placing never decodes**: a counting input with a 1 GB xor'd attribute followed by a `u4`:
  reading the `u4` reads four bytes; reading byte 500,000,000 of the attribute reads one block.
  A zlib attribute followed by a `u4`: reading the `u4` decodes nothing.
- **Budgets**: a zlib node under a budget is pending, never memoised; `Settle` decodes it; a
  stopped `Settle` leaves it pending and opens no spill buffer that outlives it.
- **Caps**: a stream decoding past the cap with `NoSpillStore` fails with the message and its
  siblings read; with a recording store it spills, reads the same bytes as the in-memory decode,
  and the buffer is disposed with the tree; a bomb (1 KB to 100 MB) fails on the ratio.
- **Growth**: a processed attribute over bytes still arriving is incomplete, then right once
  they arrive.
- **Host code throwing**: a transform and a decoder that throw fail their node and nothing else.
- **Storage**: a `TempFileSpillStore`'s files are gone once its buffers and the store are
  disposed; a store that never receives a spill creates no file; a `MappedInputSource` over a
  file of 4,097 bytes reports 4,097.
- **Imports**: circular, relative, absolute, missing (the diagnostic and its position), a type
  keeping its own file's endianness, and the fingerprint changing when an import's text does.
- **2.0**: a 2.0-form enum and `ks-version: 2.0` each give the one diagnostic and nothing else.
- **Benchmarks**: reading through a xor view per megabyte, and a zlib decode per megabyte; the
  view allocates one block per 64 KB and nothing per read.

### Step 7 in detail: complete

Steps 1 to 6 built the language. Step 7 holds Ksyrt to the reference compiler on real formats,
closes the lists, and ships a first release. In order:

**1. The `formats_err` checks.** Of the suite's 156 broken specs, 45 give their diagnostic now
(32 structural from step 2, 13 parse errors from step 3). The rest are errors of types,
expressions and values: a comparison of a string with an integer, an unknown member, a bad
argument count, a value instance cycle, an enum value out of range. The checker over resolved
names (step 4) sees all of them, but they are reported only when the attribute is compiled,
which is lazy.

- **`KsySpec.Check()`** (in `Types`, as an extension like `AnalyseRepeats`) compiles every
  attribute and instance of every type eagerly and returns the diagnostics. Loading stays lazy
  and cheap. Check is what a host's "validate spec" button, or a test, calls. Each diagnostic
  carries the position of the key at fault, as structural ones already do.
- **A pass list, as for conformance**: `Conformance/formats_err_passing.txt` lists the specs
  whose expected error (the comment at the top of each file) Ksyrt reports, matched by the
  error's meaning, not its wording. The compiler's messages are its own, so each case maps to a
  `SpecProblem`, and the test checks the problem and the line. A case that starts passing must be
  listed, and one that stops passing fails, as with `passing.txt`.
- The aim is every case. Any left over go on a written list with a reason (below), e.g. a
  check that only Scala's type system makes.
- The three import-parameter cases step 6 found (argument types against imported parameters)
  are part of this.

**2. The `ksdump`-shaped JSON writer** (`Dump`):

```csharp
public static class KsDump
{
    public static void Write(KsNode node, Utf8JsonWriter writer, KsDumpOptions? options = null);
}
```

- **The shape is `ksdump`'s** (Kaitai's visualizer, run as `ksdump --format json`), worked out
  from the references in item 3, not guessed. That covers objects as members in `seq` order then
  instances, arrays, integers, floats, strings, bytes, enums, and what happens with an absent `if`.
  The visualizer is GPLv3: its output is data and may be committed, but its source is not
  ported.
- **It streams.** It writes as it walks, with no tree built in memory and no LINQ. It reads
  through the node it is given, so a budgeted node dumps under that budget. In the dump, a pending
  or incomplete node is a marker (`KsDumpOptions` names it) and a failed node is its error.
  `ksdump` stops at the first exception, which Ksyrt never throws, so a reference that ends in an
  error is compared up to that point.
- Memory: a dump looks at everything, so the objects it reaches are kept as for any read.
  Dumping a multi-GB file is the host's choice, and the doc comment says what it costs.

**3. The gallery and its references.**

- **Formats**: a chosen set from `kaitai_struct_formats`, vendored into
  `Ksyrt.Tests/Gallery/formats` with each file's licence recorded in `Gallery/README.md`. Only
  permissively licensed ones (CC0, MIT, BSD, Apache, Unlicense) are taken. The set covers the
  language's breadth rather than counting files: `zip`, `gzip`, `png`, `gif`, `bmp`, `ico`,
  `wav`, `elf`, `microsoft_pe`, `mach_o`, `sqlite3`, `quicktime_mov`, `avi`, `ogg`, `tar` if
  present, and the `common/` types they import. Swap any that are not permissive for one that is.
- **Samples**: small files (a few KB each) made by ordinary tools in the container: `zip`,
  `gzip`, ImageMagick, `sox`, `gcc` for ELF, a Python script for SQLite. Each is made by a
  committed script with fixed inputs, so they can be rebuilt. They are committed as data.
- **References**: `tools/gallery-reference/` holds a `Dockerfile` (the compiler's release
  `.deb`, Ruby, the `kaitai-struct-visualizer` gem) and a script that, for each format and sample,
  writes `Gallery/reference/<format>/<sample>.json` with `ksdump --format json`. It is run by
  hand, never in the build, and never in CI. The GPL tools stay in the container. The JSON, the
  samples, and the compiler and visualizer versions used are committed.
- **The agreement test** dumps each sample with Ksyrt and compares it with the reference,
  structurally: member order, values, and floats bit for bit. A difference fails, unless it is
  listed in `Gallery/differences.txt` with a reason. The list is expected to stay short, and
  every entry is a place where Ksyrt differs on purpose, or a bug in the reference.
- **Lazy equals eager** gains the gallery cases, with random budgets settled to the end as for
  conformance.

**4. Robustness.** For every gallery format and sample:

- **Truncated**: the sample cut at 64 points, the ends and random ones from a fixed seed.
- **Corrupted**: the sample with bytes flipped at random (fixed seed, 64 variants).
- **Random**: 64 random inputs of the sample's length.
- Each is dumped twice:
  - **unbudgeted**: it must finish, and nothing may throw;
  - **under a small budget, refilled until done**: it must make progress, settling a node a
    budget cannot finish, and give the same dump as the unbudgeted one.
- Plus a growing input that reveals the sample in random steps: every intermediate dump is a
  prefix-consistent mix of done, incomplete and pending, and the final one equals the settled
  dump.
- A case that hangs is a bug. Repeats are bounded by the input, but a `repeat: expr` with a huge
  count over a short input must end at the input's end, as an error, not by looping. Each case
  runs under a test timeout.

**5. Benchmarks.** Added to the existing ones:

- a full dump of each gallery sample;
- `Locate` into the middle of a 1 GB synthetic `zip`-like input;
- opening a gallery spec (load and first read), which a host pays per file type.

Each step 5 benchmark (`ReadBenchmarks`) is run before and after the step on the same job, and
any change outside noise is explained.

**6. The README, finished.**

- **What is not supported**: an opaque type read by host code, a `process:` on a `contents`
  attribute if it remains so, the `ks-debug` conformance case, and every `formats_err` case and
  gallery difference left on a list, each with a line saying why.
- **Where Ksyrt differs from the compiled runtimes**: it never throws (an error is on its
  node); it reads lazily (a `seq` attribute is read when asked, so an error past the first one
  does not hide what comes before it); `_io.pos` in an instance is defined by the spec, not by
  read order; and decoding is capped.
- **The usage example's last piece**, from "The README's usage example" below: the read 1 GB into
  a sparse file through a counting input, as a test. On Windows the file is explicitly marked
  sparse.

**7. A first release.** `0.1.0`:

- The CI workflow gains a job on a `v*` tag that packs without a version suffix and publishes to
  GitHub Packages.
- `CHANGELOG.md` gets its first entry.
- The package's README, licence and notices are checked in the `.nupkg`.
- Pushing the tag is the user's decision, not the implementer's.

"Complete" means what the Steps list says. Every conformance and `formats_err` case is passing or
on a written list with a reason, the gallery agrees with the reference or each difference is
listed, and the laziness, lazy-equals-eager and robustness tests hold.

### The README's usage example

The README gets a short "Usage" section, written once the tree API exists (step 4 builds it;
step 7 writes the section against what was built, so the names below are provisional). One small
format, read two ways: from the start of a file, and from **1 GB in** - a format embedded deep in
a big file, the way Argonaut applies a spec at the caret. The second read is the point of the
example: it costs the same handful of bytes as the first, and nothing before it is read.

The format: a one-byte version, a three-byte data size, then that many bytes of data.

```yaml
meta:
  id: sized_blob
  endian: be
seq:
  - id: version
    type: u1
  - id: data_size
    type: b24        # 24 bits - Kaitai has no u3; big-endian, matching meta/endian
  - id: data
    size: data_size
```

```csharp
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Tree;

var spec = KsySpec.Load(File.ReadAllText("sized_blob.ksy"));
using var file = new MappedInputSource("big.bin");   // the file, memory-mapped whole

// From the start of the file.
using (var tree = spec.Open(file))
{
    long version = tree.Root["version"].AsInteger();
    long size = tree.Root["data_size"].AsInteger();
    ByteRange data = tree.Root["data"].AsBytes();     // where the data is - nothing copied
    Console.WriteLine($"v{version}: {size} bytes at {data.Offset}");
}

// The same format, 1 GB in. Reads four bytes there, and nothing before them.
using (var tree = spec.Open(file, at: 1L << 30))
{
    long version = tree.Root["version"].AsInteger();
    long size = tree.Root["data_size"].AsInteger();
    ByteRange data = tree.Root["data"].AsBytes();     // Offset is from the start of the file
    Console.WriteLine($"v{version}: {size} bytes at {data.Offset}");
}
```

The example reads through `Ksyrt.Storage.MappedInputSource`, the default file input (see
"Storage helpers"). The core has no file handling of its own - it reads only through
`IBinaryInput` - so the README says in a line that any random-access bytes will do, and that
`MappedInputSource` is about twenty lines a host could write itself.

What the example must show, and the README says in a line each:

- **The spec is loaded once and opened against any number of inputs and starts.**
- **Nothing is read until asked for**: opening reads nothing; reading `version` and `data_size`
  1 GB in touches the four bytes there; `data` is a range, not a copy.
- **Ksyrt reads through `IBinaryInput` and nothing else.** The host supplies it - a mapped file
  (`MappedInputSource`, as here), an array (`MemoryInput`, for bytes already in memory), a
  piece table, a download still arriving. The host opened it, so the host disposes it, after the trees
  over it (the Ownership table's first row).
- **Problems come back on the node** (a file too short for its `data_size` gives an error on
  `data`, not an exception), with one line showing how to check.

**The example is compiled and run by a test**, so the README cannot drift from the API. The test
builds a file holding the format at offset 0 and again at 1 GB, as a **sparse file** - extended without writing the gap, and on Windows explicitly marked sparse, since
NTFS otherwise zero-fills the whole gigabyte when the second copy is written. It reads both
through a counting input wrapped around the mapping and asserts that the read 1 GB in touched only
the bytes of the format, never the gap.

### Step 9 in detail: the MCP server

A host of Ksyrt that an AI drives: `ksyrt-mcp`, a Model Context Protocol server over stdio that
opens a file with a spec and answers questions about its structure in compact text. Shipped as a
self-contained, single-file, trimmed executable per platform, because its users mostly have no
.NET installed. It is a host like Argonaut: nothing in `Ksyrt` references it, and it reaches the
runtime only through the public API.

**Projects.** `Ksyrt.Mcp/` (an exe, `AssemblyName` `ksyrt-mcp`, namespace `Ksyrt.Mcp`) and
`Ksyrt.Mcp.Tests/`, both in `Ksyrt.slnx`. The server references the `Ksyrt` project (the package
when built outside the repository is a later concern) and the official C# SDK,
`ModelContextProtocol`. Folders by concern, as in the core:

| Folder | Holds |
|---|---|
| `Sessions` | the table of open trees by handle, each tree's input and spec, eviction, closing |
| `Paths` | parsing a node path, and finding the node it names |
| `Listing` | the text format: a node's line, a listing to a depth with windows, a value rendered in full |
| `Tools` | the MCP tools, thin: argument checks, then `Sessions`, `Paths` and `Listing` |
| `Commands` | the command line: no arguments runs the server, a subcommand runs one query and exits |
| `Files` | where a file may be opened from: the `--root` folders |

**Why a resident server, not one process a query.** A process a query would load the spec and
place everything again each time and lose every memo and checkpoint, so a deep `repeat` would be
walked on every call. The server opens a tree once and answers any number of queries over it,
which is what the lazy core is built for.

**The tools.** Arguments are JSON from the client; every result is one text block.

- `open(file, spec_file?, spec_text?, import_dirs?)` - maps `file` (`MappedInputSource`), loads
  the spec from a path or from text (exactly one), resolves imports through
  `DirectoryImportResolver` over the spec file's folder and then `import_dirs`, opens the tree,
  and returns a handle (`t1`, `t2`, ...) followed by the root listed to depth 1. The spec's
  diagnostics come first, one line each with line and column, and `KsySpec.Check()` runs so a
  spec the model wrote is told everything wrong with it at once. A spec with errors still opens
  when it loads: its broken attributes fail on their nodes, which is useful to see. `spec_text`
  is what lets a model write a spec for an unknown format, open it, read what fails, and fix it.
- `list(handle, path?, depth=1, skip=0, take=50)` - the node at `path` (the root by default) and
  its children to `depth`, an array's elements windowed by `skip`/`take` (the window applies to
  the array at `path`; arrays deeper down show their first `take` and say how many more there
  are).
- `get(handle, path, max_bytes=4096)` - one node in full: its line, then its `doc`, its value
  unshortened up to `max_bytes` (bytes as hex pairs, 32 a row with the offset; a string whole),
  its error with its cause chain, and for a processed attribute the raw range it decodes from.
- `locate(handle, offset)` - the path of nodes at a byte offset, outermost first, one line each
  (`KsTree.Locate`).
- `hex(handle, offset, length=256)` - raw bytes of the input, at most 4096, 16 a row with the
  offset, for what the spec does not cover.
- `close(handle)`.

Offsets in arguments are decimal or `0x` hexadecimal. A bad handle, path or argument is a tool
error (`McpException`) saying what was wrong and what is accepted; nothing about the file or the
spec is ever a tool error - it is in the listing, on its node, as everywhere in Ksyrt.

**Paths.** `header.entries[3].name`, the form models already know, and also the node's own
`Path` form, `/header/entries/3/name`, so a path a listing printed can be passed straight back.
The empty path and `/` are the root. A name that is not a member is a tool error listing the
members it could have been.

**The text format: one line a node, not JSON.** JSON repeats every key on every node; a line
says the same in a third of the tokens. Indented two spaces a level:

```
png  @0+2048
  magic  bytes  @0+8  = 89 50 4E 47 0D 0A 1A 0A
  ihdr_len  u4  @8+4  = 13
  ihdr  ihdr_chunk  @16+13
  chunks  chunk[]  @33  count 7  [0..6]
    [0]  chunk  @33+25
    ...
  version  u1  @4+1  = 3 (v3)
  name  str  @40+12  = "hello wor..." (+40 chars)
  flags  b3  @12.5+3b  = 5
  extra  extra_t  absent
  body  body_t  @64+1000  ! ValidationNotEqualError: not equal, expected [1 0], but got [0 0]
  tail  u4  incomplete
  big  item[]  @2048  count ≥ 1000, pending
```

- **Name, type, range, value.** Two spaces between fields. The range is `@offset+length` in
  decimal, `@offset` alone when the end is not known, `@byte.bit+bits b` for a bit field. The
  value follows `=`: an integer in decimal, an enum's integer and its member's name, a float, a
  boolean, a string quoted (JSON escapes) and cut at 64 characters, bytes as hex pairs cut at 16
  bytes; what was cut says how much more there is. `get` shows a value whole.
- **No value**: `absent` (a false `if`, no matching case), `pending` (the call's budget ran out:
  ask for that node), `incomplete` (bytes past the end), or `! <code>: <message>` for an error.
- **Arrays** say `count n` when known, `count ≥ n` with `pending` when the walk stopped, and the
  window shown, `[skip..last]`, then `... n more` after the window.
- **Objects** show their `seq` attributes, then instances, as `KsNode.Children` gives them.
  Instances are evaluated only when listed, which is the point of listing them, and each runs
  under the call's budget like everything else.
- **A response is capped** at 16,000 characters. A listing that would pass it stops at a whole
  line and ends with `... truncated: list <path> with a smaller depth or take`.

**Budgets and settling.** Each call makes its own `KsBudget` (256 MB read, 1,000,000 steps),
installed by reading through `node.Budgeted(budget)`. Before rendering, the call settles the one
node it was asked about - `KsTree.Settle(node, stopping)` with a `CancellationTokenSource` of 10
seconds - so the node asked for is finished whenever it can be, and only the nodes around it can
come back pending. An object asked for is not settled: its end can mean walking every repeat in
it, which for the root is the whole file on every `open`, and listing its children needs none of
that. `locate` settles the root, since finding an offset needs the structure placed up to it. A pending node in a listing is the model's cue to ask for that node. Nothing
runs between calls: the server is a host with no screen to keep drawing, and the tree's memos keep
what each call worked out.

**Sessions.** A handle table in a `ConcurrentDictionary`; at most 16 trees open, the least
recently used closed when a 17th opens (its handle then answers "closed, open it again"). The
client may send calls concurrently, and closing a tree while another call reads it is the one race
the server owns, so each session has a `SemaphoreSlim(1)`: calls on one tree run one at a time,
and calls on different trees run in parallel. That lock is the server's, a host's choice; the core
stays lock-free. A session opened the input and the tree, so it disposes both, tree first
(Ownership table). On shutdown every session is closed.

**Where files may come from.** `--root <dir>` (repeatable) restricts `file`, `spec_file` and
`import_dirs` to paths under those folders, after resolving `..` and symbolic links. With no
`--root` any path the process can read is allowed, and the server says so on stderr at start. The
README's setup recommends a root.

**The command line.** With no subcommand, `ksyrt-mcp [--root <dir>]...` runs the stdio server.
Subcommands run one query and exit, for agents with a shell and no MCP client, and for the smoke
tests: `ksyrt-mcp list <file> <spec> [path] [--depth n] [--skip n] [--take n]`, `get <file>
<spec> <path> [--max-bytes n]`, `locate <file> <spec> <offset>`, `hex <file> <offset> [length]`,
`check <spec>` (diagnostics only). Same rendering, same budgets, same caps; output on stdout, a
usage error on stderr with exit code 2. stdout is the MCP channel in server mode, so the server
logs only to stderr.

**Publishing.** `PublishSingleFile`, `SelfContained`, `PublishTrimmed` (`TrimMode` full),
`InvariantGlobalization` (Kaitai's encodings come from `CodePagesEncodingProvider`, not ICU),
`EnableCompressionInSingleFile`, and `IsAotCompatible` on the project so the trim analyzers run in
every build and their warnings fail it. Not native AOT: trimmed IL is what was asked for and is
what the trim analysis covers. The SDK's tools are registered with `WithTools<KsyrtTools>()` and a
`JsonSerializerContext`, never by scanning the assembly, so the trimmer sees them. The YAML loader
reads with YamlDotNet's `Parser` and no deserializer, so it is trim-safe by construction; the
published-binary tests prove it rather than assume it.

**Tests** (`Ksyrt.Mcp.Tests`, mirroring the folders):

- `Paths`: both forms, the root, escapes of bad input, a missing member's error naming the members.
- `Listing`: each line shape above against small specs built in tests (every value kind, absent,
  failed, incomplete over a short input, pending under a tiny budget, bit fields, enums, windows,
  truncation, the response cap), and a gallery format (png) listed to depth 2 against a committed
  expected text, so a change to the format is a visible diff.
- `Sessions`: handles, eviction of the least recently used, a closed handle's answer, close
  disposing the input (the file can be deleted afterwards on Windows), concurrent calls on one
  handle and on two.
- `Files`: roots allow and refuse, `..` and a symbolic link out of a root refused.
- `Tools`: each tool through the SDK's in-memory client and server pair, including `spec_text`
  with an error (diagnostic shown, tree still open) and a bad handle (a tool error).
- **`Published`**: run only when `KSYRT_MCP_EXE` names a published binary. Each subcommand over
  a gallery format and sample, comparing with the in-process output; `check` on every gallery
  spec (the YAML loader, imports and `Check` under trimming); a `str` in a legacy encoding read
  (code pages under trimming and invariant globalization); and one MCP session over stdio -
  `initialize`, `tools/list`, `open`, `list`, `get`, `close` - with JSON-RPC written by the test.

**CI.** A `server` job in `build.yml`, a matrix of `win-x64` on Windows, `linux-x64` on Ubuntu and
`osx-arm64` on macOS: publish, check the binary's size is under 40 MB (a guard against trimming
quietly turning off), run `Ksyrt.Mcp.Tests` with `KSYRT_MCP_EXE` set, and upload the binary as an
artifact. `linux-arm64` and `win-arm64` are published on Ubuntu too and uploaded, untested, which
the README says. On a tag, the release job attaches the five binaries to the GitHub release, as
`ksyrt-mcp-<version>-<rid>` (`.exe` on Windows). The server's version is the core's.

**README.** A section "Use it from an AI": what the server does, downloading the binary, a client
configuration (`claude mcp add ksyrt -- /path/to/ksyrt-mcp --root ~/data` and the JSON form), the
tools in one line each, the line format in a short example, and the command-line mode.

**Not in this step**, listed so they are not forgotten: an `eval` tool (a Kaitai expression
against a node, which needs a public way to evaluate an expression in a node's scope); a `dump`
tool over `KsDump` for a small subtree as JSON; a `dotnet tool` package for users who do have
.NET; macOS signing and notarisation (an unsigned binary needs `xattr -d com.apple.quarantine`,
which the README says) - its steps are below, and it comes before the first release that ships the
server.

### Before the first server release: signing and installing

The install an agent runs is one line in a terminal (below), and a file downloaded from a shell is
not quarantined on macOS (`curl` and `gh release download` set no `com.apple.quarantine`) and has
no Mark of the Web on Windows (`Invoke-WebRequest` writes no `Zone.Identifier`), so neither
Gatekeeper nor SmartScreen looks at it. Signing is for the other ways in - a browser download, a
client that unpacks a bundle - and for trust. No `.app` and no `.pkg`: the binary is the whole
product.

#### macOS signing


The osx binaries are ad-hoc signed today (`codesign -dv` says `Signature=adhoc`), so a downloaded
one is refused by Gatekeeper until its quarantine flag is removed. Argonaut already signs and notarises 
with the same Developer ID; this follows its `publish.yml` and `scripts/package-macos.sh`, minus what a 
bare command-line binary does not need (no `.app`, no Velopack, no installer certificate).

1. **Secrets on this repository.** ksyrt has none. Set `MACOS_CERT_P12`, `MACOS_CERT_PASSWORD`,
   `NOTARY_KEY_P8`, `NOTARY_KEY_ID` and `NOTARY_ISSUER_ID` with `gh secret set -R
   sevanko90/ksyrt`, from the same local `.p12` and `.p8` as Argonaut's (GitHub never gives a
   secret's value back). The installer certificate is not needed. Argonaut's planned renewal script
   (`docs/signing-renewal-plan.md` there) then sets both repositories' secrets.
2. **Entitlements**, `Ksyrt.Mcp/entitlements.plist`: `com.apple.security.cs.allow-jit` and
   `com.apple.security.cs.allow-unsigned-executable-memory`, which CoreCLR needs under the hardened
   runtime. Not `disable-library-validation`: the single-file publish has no separate native
   libraries (the publish folder holds only `ksyrt-mcp`), so check that still holds when it is added.
3. **Sign in the `server` job, osx RIDs only, on a tag or `workflow_dispatch`** (secrets are not
   given to pull requests from forks, and notarising every PR is slow). Import the certificate
   into a temporary keychain exactly as Argonaut's "Import signing certs + notary credentials"
   step does (and delete it in an `always()` step), store the notary key with `xcrun notarytool
   store-credentials ksyrt-notary`, then:
   `codesign --force --timestamp --options runtime --entitlements Ksyrt.Mcp/entitlements.plist
   --sign "Developer ID Application: Marc Evans (5S97A7W8W5)" publish/ksyrt-mcp`.
   Re-signing a .NET single-file bundle after it is built is supported (the bundler leaves room
   for the signature); `codesign --verify --strict -vv` and `codesign -dv` (flags show `runtime`,
   Authority the Developer ID) check it.
4. **Test after signing, not before**: the order becomes publish, sign, run the `Published` tests.
   The hardened runtime is what would kill a binary missing an entitlement, and only the signed
   binary has it.
5. **Notarise**: `notarytool` does not take a bare Mach-O, so `ditto -c -k --keepParent` it into
   a zip, `xcrun notarytool submit ksyrt-mcp.zip --keychain-profile ksyrt-notary --wait`, and fail
   the job unless it says `Accepted` (on failure print `notarytool log`). A bare binary cannot be
   stapled, so Gatekeeper finds the ticket online the first time a quarantined copy runs - once,
   and only for a copy that came through a browser or a client that quarantines what it unpacks.
   The MCP install scripts' copies are never quarantined.
6. **Release** the notarised binary as before, and add `osx-x64` to the matrix (Intel Macs; it
   cross-publishes on the macOS runner, which also signs it). Drop the README's `xattr`
   workaround once it ships.
7. **Verify by hand once**: download the release asset in a browser (so it is quarantined), run it
   from a terminal and from an MCP client, and check `spctl --assess -vv --type install` on the zip.

#### Windows

Argonaut does not sign for Windows, so there is nothing to copy. An unsigned `.exe` from a browser
gets SmartScreen's "Windows protected your PC" (More info, Run anyway); from the MCP install script it
gets nothing. Signing is optional for the first release: Azure Trusted Signing is the cheap route
(a monthly fee, no hardware token; `signtool` or the `azure/trusted-signing-action` in the
`server` job on the Windows RIDs, after publish and before the `Published` tests), and
SmartScreen's warning fades as the signed binary gains reputation. Decide before the MCP Bundle
(below) ships, since that is the browser-free path where an unsigned binary would still be noticed.

#### Installing: one line, from the repository

The release publishes `SHA256SUMS` (one `sha256sum` line per binary, made in the release job from
the downloaded artifacts) beside the binaries, and two scripts at the repository's root install
the MCP server - only `ksyrt-mcp`, not the library, which is a NuGet package - from the latest
release, or the version given:

- **`install-mcp.sh`** (macOS, Linux; POSIX `sh`, needs `curl` or `wget`):
  `curl -fsSL https://raw.githubusercontent.com/sevanko90/ksyrt/main/install-mcp.sh | sh`.
  Finds the platform from `uname -s`/`uname -m` (osx-arm64, osx-x64, linux-x64, linux-arm64;
  anything else is a clear error naming the release page), downloads the binary and `SHA256SUMS`
  from the release, checks the hash (`shasum -a 256` on macOS, `sha256sum` on Linux) and stops on a
  mismatch, installs to `${KSYRT_MCP_INSTALL_DIR:-$HOME/.local/bin}/ksyrt-mcp` with no `sudo`, says
  if that folder is not on `PATH`, and runs `ksyrt-mcp --version` to prove it starts.
- **`install-mcp.ps1`** (Windows PowerShell 5.1 and PowerShell 7):
  `irm https://raw.githubusercontent.com/sevanko90/ksyrt/main/install-mcp.ps1 | iex`.
  Picks win-x64 or win-arm64 from `RuntimeInformation.OSArchitecture`, downloads with
  `Invoke-WebRequest` (so no Mark of the Web), checks the hash with `Get-FileHash`, installs to
  `$env:LOCALAPPDATA\Programs\ksyrt-mcp\ksyrt-mcp.exe`, adds that folder to the user's `PATH`
  (user scope, no administrator) if it is missing, and runs `--version`.
- Both take a version (`sh -s -- --version 0.2.0`, `-Version 0.2.0`) and a `--add-claude` /
  `-AddClaude` switch that runs `claude mcp add ksyrt -- <installed path>` when `claude` is on
  `PATH`; without it they print that line and the JSON form for other clients. Running either
  again upgrades in place. Neither needs .NET.
- `ksyrt-mcp --version` is added for them (prints the version, exits 0).
- **Tests**: a CI job on each OS runs its script against the release a tag just made (after the
  release job), installs into a temporary folder, and runs `--version`; and a run with a tampered
  `SHA256SUMS` must fail. The scripts are linted (`shellcheck`, `PSScriptAnalyzer`).
- The README's "Use it from an AI" leads with the two lines, then the manual download.

#### Finding it: the MCP Registry and an MCP Bundle

- **MCP Registry**: a `server.json` at the root, named `io.github.sevanko90/ksyrt` (GitHub
  verification), published with `mcp-publisher` from the release job once the binaries are up, so
  clients that browse the registry can find and install it. Check the registry's current package
  types when doing this: an MCP Bundle per platform, pointing at the release asset with its sha256,
  is the fit for a native binary.
- **MCP Bundle** (`.mcpb`, Claude Desktop's one-click install): a `manifest.json` declaring the
  binary as the server's command per platform, packed with the `mcpb` CLI in the release job, one
  per platform or one holding all of them. This is the path where signing shows, so it ships after
  macOS signing, and after the Windows decision.
- **Later, if asked for**: a Homebrew tap (`brew install sevanko90/tap/ksyrt-mcp`) for upgrades
  with everything else; another repository to keep, so not by default.

### Step 10 in detail: bounded caching

Step 5 bounded what a walk keeps; it did not bound what reading keeps. `KsArray` keeps every
element object a query makes in a `ConcurrentDictionary`, and every decoded element in another,
for the life of the tree. The walk is fine - it recycles its objects and keeps a checkpoint a
block - but a host drawing rows asks for real elements with `node[i]`, and each one stays:
scrolling through ten million MP3 frames keeps ten million objects and their memos, hundreds of
megabytes to gigabytes, and so does a dump. In order:

**0. What grows, and what does not.** Checked against the code before designing:

- **Arrays are the only place reading keeps a number of objects that grows with the input.** An
  object has one memo per attribute and instance of its type, so it keeps a spec-sized number of
  children; everything under an element is reached through the element and goes when it goes. An
  array's own state is bounded already: checkpoints, four recent blocks, the count, its placement.
- **Two caches in `KsArray` grow**: `children` (element objects) and `processed` (decoded
  elements), never trimmed, each allocating a dictionary node an entry.
- **Spilled decodes** are kept by the tree until it is disposed. Let an element go and decode it
  again, and it spills again into a new buffer the tree also keeps: disk would grow with
  scrolling. Item 4 stops that.
- **A chain through instances** (a type whose `pos:` instance is the next one of its type) keeps
  every link followed, since each link's memo holds the next. That grows only as far as something
  follows the chain node by node - `Locate` does not search instances - so it is left, and the
  README says so.

**1. The bound, set where the input is opened.**

```csharp
public sealed class ReadOptions
{
    public int ElementsKeptPerArray { get; init; } = 256;   // per array; 0 keeps none
    public int DecodedElementsKeptPerArray { get; init; } = 4; // per array; at most the above
}
```

- **Per read, not per spec, not global**: how much a host keeps depends on what it shows, and two
  trees over one spec (a panel and a background dump) may want different bounds. A negative value
  is refused when set.
- **256 by default**: a few screens of rows, so a window of consecutive rows never evicts itself
  (item 2), and small enough that an array nested in an element costs at most 256 × 256 elements
  kept (item 5). A host with its own row cache - Argonaut keeps rows by node identity, as its JSON
  view keeps rows from its index - needs Ksyrt's only between asking for a row and drawing it.
- **0 keeps none**: every query reads its element again. Slow, never wrong, and what the suites
  run with to prove it (Tests).

**2. The policy: one slot per element number, replaced on collision.** An array keeps a
`KsObject?[]` of at most `ElementsKeptPerArray` slots. Element `i` lives in slot `i % length`, and
an object knows its own number (`ElementIndex`), so a lookup is one read and a comparison, and
keeping is one compare-and-swap on the slot. Whatever was there is let go.

- **Bounded and allocation-free by construction.** No list, no counters, no timestamps. A hit
  allocates nothing; a miss allocates the element's object and nothing to keep it, where the
  dictionary allocated a node an entry.
- **A window of consecutive elements no longer than the bound never collides with itself**, which
  is how rows are drawn and how a dump or `Locate` following the caret moves.
- **Lock-free, like every memo**: the UI's reads and a background `Settle` publish into the same
  slots by compare-and-swap. While an element is kept, the first object published for it is the
  one every reader gets; a race with an eviction can make a second, which is harmless (item 3).
- **The slots grow to the bound**, doubling from 16 as higher elements are asked for, so an array
  of three elements does not cost 256 slots. Growing replaces the array by compare-and-swap and
  copies what fits; an entry lost to a race is only an eviction.
- **Rejected**: LRU needs a list updated on every hit, so a lock or a shared write per read
  between the UI and the background; clock needs a reference bit written on every hit and a hand;
  a ring of the last *n* kept needs a search, or a second index kept consistent with it. Each is
  more code for a better hit rate on access a host does not make, and a miss costs placing one
  element from a recent block or its checkpoint.
- Two elements whose numbers differ by a multiple of the length evict each other. Every answer is
  still right; each costs a re-read, and the README says the bound should cover what a host shows
  of one array at once.

**3. A node a host holds, and identity.**

- **A node of an element** is the array and the number, not the object, so it finds the element
  again whether kept or made anew.
- **A node of anything inside an element** holds the element's object, so it stays valid after
  the array lets the element go - the GC keeps the object for the node - and keeps everything
  worked out through it, a `Settle` of it included. Nothing is disposed on eviction, so nothing a
  node holds is freed under it.
- **Two objects for one place are safe.** Every memo is a pure function of the bytes and the spec,
  written once, so a second object works out the same answers - the look-back stubs of step 5
  already make a second object for an element beside the one its array keeps. The spec cannot tell
  them apart: Kaitai has no equality of user-type objects (the checker's comparison domains have
  none), so no expression observes object identity.
- **Node equality becomes structural**: the same tree and the same names and element numbers from
  the root, found by walking the holders' container chains, with reference equality of the
  holders first so an equal node usually costs one comparison, and no allocation. `GetHashCode` is
  structural already but `Equals` compares holders by reference, so a node found again after an
  eviction would hash equal and compare unequal, and a host's row dictionary would miss. This is
  the change a host sees, and why the release is 0.2.0.
- **`Settle` and eviction.** What a `Settle` publishes into an element is found by the next query
  while the element is kept, and through any node the host keeps inside it. A host settles what it
  draws, a window of rows the bound keeps; one that shows more rows of one array than the bound
  sees settled rows go pending and settles them again - wasted work, never a wrong answer.

**4. Decoded elements.** An element of a processed attribute holds its decoded bytes: a view's few
64 KB blocks, or a buffer of up to `DecodedMemoryCap`.

- **Kept with their element, in the same slots, and let go with it.** The element's object reads
  the decoded input, so keeping one without the other saves nothing. `ProcessedStream` gains the
  element number it decodes, as `KsObject` has.
- **At most `DecodedElementsKeptPerArray` per array** (default 4), or `ElementsKeptPerArray` if
  smaller: 256 buffers of 64 MB is 16 GB, and four is the order of one cap. It is the host's,
  because what it can afford is that number times `DecodedMemoryCap`: a host decoding many small
  elements keeps more, one short of memory fewer. Negative is refused, as for the element bound.
  Scrolling back over more than that many decoded elements decodes again, which is `Settle`'s work
  off the UI thread, as the first decode was.
- **A spilled decode is never let go.** The tree already owns its spill buffer for its life, so its
  spill list also records the processed node and stream, and a decode looks there first: found
  again, never spilled twice. The list is scanned, which is fine for entries that cost 64 MB each;
  a tree that never spills still allocates nothing for it.
- **The argument against a tree-wide bound does not apply to eviction.** A tree-wide *memory*
  bound on decoding was rejected because whether a node *failed* would depend on what was decoded
  before it. Eviction fails nothing: an element let go is read again and gives the same answer, so
  order changes what a query costs, never what it answers. The cap stays per attribute for that
  reason; the eviction bound is per array for another (item 5).

**5. Per array, not per tree.** A tree-wide bound would be as deterministic (item 4), and
tighter. It is not taken because it needs one structure every array shares, contended by the UI
thread and `Settle`, with eviction reaching into other arrays - a lock or a lock-free LRU, both
more code than a slot array each. A host scrolls one array at a time, which a per-array bound fits.
The price is nesting: an array inside an element keeps its own up to the bound, so the worst case
is the bound to the power of how deeply the arrays a host has opened nest - 65,536 elements for two
levels at the default - and an outer element let go frees everything under it.

**6. What is not bounded, on purpose.**

- **An array with an arbitrary look-back keeps every element it opens**, as now. Its forward pass
  (`ForwardTo`) leaves each element's looked-back value instances in that element's object, so
  element *n* reading element *m* finds it done; let *m* go and reading it again recurses back
  towards the start - the recursion step 5 removed for constant look-back. Without a per-element
  table of those values, which waits for a format that needs it, keeping them is the only correct
  choice. `AnalyseRepeats` reports the kind, so a host knows which arrays these are and can warn
  when such a format is applied, as Argonaut does. Decided: left unbounded until a format at size
  needs the table.
- **Constant look-back is unaffected**: its stubs are seeded from the values each checkpoint and
  recent block stores, never from kept objects, so eviction loses nothing it reads.
- **A chain through instances** (item 0).
- **The walk's own state** - checkpoints, recent blocks, the block being stepped, look-back
  states - is bounded already and unchanged.

**7. Words and the release.**

- `KsDump`'s comment and the README's "a dump keeps the objects it reaches" go: a dump keeps at
  most the bound per array. The README's "Large arrays" bullet and "Budgets and threads" say what
  the bound is, that a held node stays valid, and that a host showing more rows of one array than
  the bound should raise it; "What is not supported" gains the two unbounded cases of item 6.
  `KsArray.MemoryKept()` reports the elements kept too, for the tests.
- **0.2.0**: `VersionPrefix` 0.2.0 and a `CHANGELOG.md` entry - Added `ElementsKeptPerArray` and
  `DecodedElementsKeptPerArray`;
  Changed: an array keeps at most that many elements, and `KsNode` equality is structural -
  beside the `ksyrt-mcp` entry already under Unreleased. Argonaut moves its pin before its 2.2.
  Pushing the tag is the user's decision, as for 0.1.0.

**Tests**, beside each piece's own:

- **Retention**: an array of 1,000,000 elements of a small user type, each read through
  `root["records"][i]["x"]` with the nodes dropped, and a `WeakReference` to each element's object:
  after a full collection at most `ElementsKeptPerArray` are alive, at 256 and at 1. Scrolling back
  to element 0 and forward again keeps it so, and every value read the second time equals the first.
- **Memory**: the same scroll, `GC.GetTotalMemory(true)` before and after, stays under a ceiling
  that does not depend on the count (the bound's objects and the walk's checkpoints); today it grows
  with every element.
- **Allocation**: reading a kept element's value allocates nothing
  (`GC.GetAllocatedBytesForCurrentThread`, in the steady state as the walk tests measure); scrolling
  allocates per element only its object, and nothing for keeping it.
- **Counting input**: element 0 read again after scrolling past 10,000 reads only its own bytes,
  placed from its checkpoint, never from the array's start.
- **A held node**: a node of `records[5]["payload"]` kept through a scroll past 10,000 still reads
  the same and its object is alive; `records[5]["payload"]` found again is another object (checked
  internally), equal to it with the same hash, and a `Dictionary<KsNode, …>` keyed by the first
  finds the second.
- **Equality**: nodes are equal exactly when their paths are, across eviction, pending parents,
  look-back stubs and processed streams; comparing allocates nothing.
- **Nothing changes an answer**: the conformance runner, lazy equals eager (random orders and
  random budgets) and the gallery agreement run again with `ElementsKeptPerArray = 0` and give the
  same results as with the default.
- **Concurrency**: a background `Settle` and a reading thread over one array with a bound of 8, for
  a few seconds: every answer equals the single-threaded one, and nothing throws.
- **Decoded elements**: an array of 100 zlib elements read in turn keeps at most
  `DecodedElementsKeptPerArray` decoded buffers alive (weak references), at 4 and at 1; with a recording spill store and a cap below each element's
  decoded size, reading every element twice with a scroll between opens one spill buffer each.
- **Arbitrary look-back**: such an array reads its last element right after scrolling back and
  forth, and its kept count grows with what was read - the exemption is deliberate, and the test
  says so.

## Open questions

- **Whether to offer Ksyrt to the Kaitai project's list of tools** once it is complete.
