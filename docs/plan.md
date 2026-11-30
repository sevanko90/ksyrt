# Ksyrt plan

Goal: a Kaitai Struct runtime for .NET that reads any format a `.ksy` file describes - ZIP, ISO,
MKV, a game's save files - by interpreting it, lazily, over inputs of many gigabytes, with no
dependency on any host. Complete and tested on its own terms: conformance with Kaitai's own test
suite, and agreement with the reference compiler's output over the format gallery.

Its first host is Argonaut's hex view; that integration is planned in Argonaut
(`docs/kaitai-interpreter-plan.md` there).

This plan says what Ksyrt is and what is left to build. The design below is the current state.
What each finished step built and what it found on the way - profiles, bugs, the reasons behind
the smaller decisions - is in `docs/history.md`.

Status: **0.1.0 released**, with the MCP server (`ksyrt-mcp`). 319 of the suite's 320 conformance
cases pass (the one left is a `ks-debug` case), all 154 broken specs give their error, and
thirteen gallery formats agree with the reference compiler but for three listed bugs of the
reference. Next, in order: step 10, bounded caching, released as 0.2.0 before Argonaut builds its
panel; signing and installing, before the first release that ships the server; step 8, Kaitai
Struct 2.0, once 2.0 reaches beta.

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
  enum path or a type path means where the expression is, implemented over the
  resolved spec - and user-type members through `IExpressionUserType`, each to a type and a
  slot; it resolves every operator and method against its operands' types and reports type
  errors at the offending node. `ResultType` is what the compiler checks an `if`, a `size` or a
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

The class is public: `RepeatAccess { Arithmetic, SizeOnlyWalk, FullParseWalk }` on
`KsNode.RepeatAccess`, and, without opening an input, `spec.AnalyseRepeats()` - every repeated
attribute by type path and name, with its class and look-back kind. A table is not a repeat and
has no class. A `switch-on` whose cases all have one fixed size is fixed; an `if` never is.

A walk records a **checkpoint** every 1,024 elements (element number → offset, in a growable
`long[]`), so reaching element `i` later costs a seek to the nearest checkpoint and at most 1,023
steps. Ten million elements cost about ten thousand longs. Drawing rows asks for consecutive
elements, so an array also keeps the starts of at most four recent 1,024-element blocks it stepped
through (8 KB each): scrolling costs one block walk per 1,024 rows. A walk allocates nothing per
element: it reuses one transient object per nesting level.

**Look-back state.** An element whose value depends on earlier elements' values (delta encoding:
`value: _parent.samples[_index - 1].value + delta`) cannot be decoded from its offset alone. The
type checker finds these references statically:

- **A constant look-back** (`_parent.items[_index - k].member`, `k` constant, up to 8, `member`
  a `seq` scalar or a value instance one level deep): each checkpoint also stores the `k` values
  the dependency reads, so a jump restarts from the nearest checkpoint with its state, and
  stepping forward keeps a window of the last `k` elements - never a recursion to element 0.
- **An arbitrary look-back** (any other reference to the array from its elements, or one inside
  a switch element, a terminator, `repeat-until` or `size-eos`): read forwards from the array's
  start, pending under a budget, and its elements are all kept (step 10). `AnalyseRepeats`
  reports it, so a host can warn.

A value instance cannot read itself through the array (`value: _parent.samples[_index - 1].value
+ delta`): the checker rejects it as a type-inference cycle, as the compiler does. An element
reading a different instance of the elements before it is what look-back carries.

**Elements kept.** A walk keeps checkpoints, never elements. An element a query asks for is kept by
its array, one slot per element number, up to `ReadOptions.ElementsKeptPerArray` (256 by
default); one let go is read again from its block when asked, and gives the same answer. Designed
in "Step 10" below.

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
  ready, failed, incomplete or **pending**. A budget is a `KsBudget(bytesRead, steps)` carried by
  the node: `node.Budgeted(budget)` meters that node and every node reached from it (children,
  elements, `Locate` paths); a node without one is unlimited - right for small formats and a
  background thread, wrong for drawing. `Refill()` once a frame. A budget belongs to one thread
  at a time. Node equality ignores it.
- Past the budget the work stops with its progress published, so asking again carries on.
  **Pending is never memoised**, like incomplete: an expression meeting a pending operand is
  pending, not failed.
- A budget too small to finish one element, or one block of look-back steps, never makes
  progress; such a node needs `Settle`.
- **`tree.Settle(node, stopping)`** does a node's pending work with no budget, synchronously,
  checking `stopping` at every step: its value for a scalar, its end for an object, its count and
  end for an array - not its descendants. It returns `Done`, `Incomplete` (the host waits for the
  input and calls again) or `Stopped`, keeps everything finished before a stop, and publishes
  through the memos, so a later budgeted query finds it done.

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

`tree.Walk` walks every repeat on the **kept spine** - the root, and the objects of its `seq`
attributes that are not repeated, recursively - in input order. Arrays inside an element are not
walked: elements are transient, and `Locate` walks inside the one element it needs. `byteBudget`
is distance covered in the input, not bytes read: a size-only walk covers a 4 MB slice reading a
few kilobytes. It holds nothing of its own (see "Ownership").

A host drives it in a loop on a background thread. Argonaut wraps it in one of its own background
indexes; a host with no such machinery runs the same loop in a `Task`. A host that never drives it
still works: an element past the walk comes back pending, and budgeted queries make slow progress
on their own. Checkpoints are published as the walk goes, without locks, so a long walk becomes
usable a part at a time.

**Which node holds a byte.** A viewer asks "the caret is at byte `X`: what is there?".
`tree.Locate(offset, budget)` answers top-down - the root attribute containing `X` (a few header
reads), then the element of a repeat containing it (arithmetic, a table, or the checkpoints),
then down into that element - and returns a `KsLocation`: a status (`Found`, `Pending`,
`Incomplete`, `Outside`) and the nodes root first, each carrying the budget. Pending is when `X`
is past where the walk has reached and the budget runs out first. Only `seq` attributes are
searched - a positioned instance is somewhere else by definition - and it stops at a scalar, a
string, bytes, or a processed attribute (an offset of the input cannot name a decoded byte).

**Keeping an index.** `tree.DetachIndex()` returns the finished checkpoints as an immutable
snapshot, and `ReadOptions.KeptIndex` hands one back to `spec.Open`, so a host that reopens the same
spec over the same bytes does not walk again. A snapshot holds the spec's fingerprint (a SHA-256 of
its YAML as `ToYaml` writes it, then each import's identity and YAML), the tree's start, and per
walked array its checkpoints, look-back values and how its walk ended; one whose fingerprint or
start does not match is ignored (`KsTree.AdoptedIndex` says which). Recent blocks are not kept: they
are a cache. Ksyrt checks that the snapshot was made by the same spec; whether the bytes are the
same is the host's to know (Argonaut keys it by origin and checks the origin's version). A snapshot
is plain data: nothing to dispose.

### Processed data and hooks

`process:` says a sized attribute's bytes are encoded - `zlib`, `xor(key)`, `rol(n)`/`ror(n)`,
or a custom processor - and its type is parsed from the *decoded* bytes, which exist nowhere in
the input. Everywhere else Ksyrt reads through windows on the input and copies nothing; decoded
bytes have to live somewhere. Real cases: a game save that is a small header and one zlib blob
holding everything else, a zlib stream inside a container (SWF, PNG's `IDAT`), a save XOR'd with a
key.

- **Placing never decodes.** A processed attribute is placed from its raw size (after `pad-right`
  and the terminator, Kaitai's order), so everything after it places as before; decoding happens
  when its value or object is asked for.
- **Arguments are evaluated per attribute and per element**, so `xor(_index)` works, and `_io`
  inside is the decoded stream.
- **Ranges under a processed attribute count in its decoded bytes.** `KsNode.DecodedFrom` is the
  processed attribute they count in - the node itself for a processed attribute, whose own
  `Range` is its raw bytes - and an invalid node when the range is of the tree's input. A host
  maps a decoded range back to `DecodedFrom.Range`. `Locate` and `StructureWalk` stop at a
  processed attribute, and snapshots record nothing under it.

**Ksyrt's own one-byte transforms need no buffer.** `xor` and `rol`/`ror` (amounts modulo 8)
decode byte *i* from input byte *i* and its position alone, so they are a **decoding view**: an
`IBinaryInput` over the raw attribute's window that decodes a 64 KB block when a read first needs
it and keeps at most four recent blocks, each a fresh immutable array never written after it is
published. Memory is bounded per view, any size of attribute is readable, and it is as lazy as
everything else.

**zlib and every host processor are decoded into a buffer** - zlib because a deflate stream
cannot be entered in the middle, a host's because its code may throw, and a view failing
part-way would have served bytes before the failure and none after:

- **Decoding runs in `Settle`**, never on a budgeted query: the node is pending until its bytes
  are decoded and sealed, and so is its `Status`. An unbudgeted query decodes inline, which small
  formats use. A stopped decode keeps nothing, its spill buffer included. Readers never see a
  half-decoded buffer, which is what makes moving it from memory to a store (below) safe. Reading
  while decoding is still running is a later refinement; the growth contract already allows it,
  but the move would need care.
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
- **Decoded buffers are memos, kept with their attribute**: in its object, or with its element for a
  repeat. An array lets elements go past a bound (step 10), keeping the decoded bytes of at most
  `DecodedElementsKeptPerArray` of them, and a decoded element let go is decoded again if asked for;
  node equality is by path, so a host's row key still finds it. A spilled decode is kept by the tree
  and never let go, so it is never spilled twice. A tree-wide memory bound would make whether a node
  fails depend on what was decoded before it, which breaks "order never changes an answer". So the
  cap is per attribute and deterministic, and memory grows with the processed nodes kept - each at
  most the cap, the rest spilled or failed. Once sealed, a buffer's chunks never return to the pool:
  a byte value may still be reading them.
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
    Processors = registry,           // default none: custom processors by name
    KeptIndex = snapshot,            // default none: a walk's index from an earlier tree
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

**Custom processors** (`process: my_cipher(key)`) are registered by the dotted name a spec
writes, in a `KsProcessorRegistry` passed in `ReadOptions.Processors`: an `IKsByteTransform`
(byte *i* from byte *i*, the simpler interface to write) or an `IKsDecoder` (anything else,
writing to a sink that says when to stop). Both are buffered (above). A name not registered fails
the node, and an exception from host code fails its node with the message - the one place Ksyrt
catches what it did not throw.

**Opaque types** (`ks-opaque-types: true`) are specs supplied by name in
`SpecOptions.OpaqueTypes`, their top-level type used with its parameters. One read by host code
rather than by a spec is not supported.

**Imports** resolve at `Load` through an `IKsyImportResolver` in `SpecOptions`, so Ksyrt never
touches the file system; `Ksyrt.Storage.DirectoryImportResolver` is the ready-made one (relative
to the importer's folder, absolute from each search folder in turn). Each import loads once by
identity, so a circular import stops; one not found is a diagnostic at its entry. Names resolve
as the compiler does: an imported spec by its `meta/id`, its nested types and enums through `::`,
a local name winning, each type keeping its own file's `meta`. `_parent` and `_root` follow the
generated code across specs: an object of another spec's type has no `_parent`, and its `_root`
is itself if it is that spec's top-level type, else null. Without a resolver, each import is one
diagnostic.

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
- An object's and the root's range have no end (`KsRange.Length` is -1), and a `str` node's
  length is known only by decoding it; both are candidates for the API.

**Checking and dumping.** Loading is lazy, so most errors of types and expressions surface when
an attribute is compiled. `KsySpec.Check()` compiles every attribute and instance eagerly and
returns them, each at its key's line and column - what a host's "check spec" calls. `KsDump`
writes a tree as JSON in exactly `ksdump`'s shape (members sorted by name, bytes as upper-case
hex pairs, an enum as `<enum>_<member>`), streaming, under the node's budget, with a pending or
incomplete node as a marker and a failed one as its error; a dump keeps every object it reaches,
as any read does.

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
  Argonaut will use it to translate C and C# structs, when it brings them back.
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

Each step ends with its tests passing and the package usable for what it covers. Numbers are
kept as first planned, since other documents refer to them; the remaining steps are listed in the
order they ship.

### Done

Each in a line; `docs/history.md` has the detail.

1. **Skeleton and reading.** `IBinaryInput`, the stream value type, every primitive, byte
   ranges and encodings, checked against the C# runtime as an oracle.
2. **Specs.** YAML to positioned keys, the type tree and `meta`, diagnostics, specs built in
   code, the YAML writer; Kaitai's test-suite specs vendored, every one loading clean.
3. **Expressions.** Parser, type checker and evaluator, with the suite's self-contained expected
   values ported.
4. **The lazy core.** The object graph with write-once memos, `seq` placed from sizes alone,
   sub-streams, `if`, `switch-on`, enums, `contents`, `valid`, parameters, instances, the three
   repeats, the checker over resolved names, and the public tree.
5. **Large-file guarantees.** A walk allocating about 8 bytes an element, checkpoints with recent
   blocks, each repeat's class, budgets, `Settle`, `StructureWalk`, `Locate`, index snapshots,
   constant look-back carried by the checkpoints.
6. **Processing, hooks and imports.** `process:` through decoding views and capped, spillable
   buffers; custom processors; imports through a host resolver; opaque types; `Ksyrt.Storage`;
   2.0 specs refused with one clear diagnostic.
7. **Complete.** `KsySpec.Check()`, the `ksdump`-shaped writer, gallery agreement, robustness,
   the README, and the `0.1.0` release.
9. **The MCP server.** `ksyrt-mcp`, a trimmed single-file host for AIs, per platform.

"Complete" means: every conformance case is either passing or on a written list with a reason,
the gallery formats agree with the reference compiler, and the laziness tests hold.

### Next

- **Step 10, bounded caching**, released as 0.2.0, before step 8 and before Argonaut builds its
  panel over node identities (Argonaut pins 0.1.0 until then). Detail below.
- **Signing and installing**, before the first release that ships the server. Detail below.
- **Step 8, Kaitai Struct 2.0**, once 2.0 reaches beta (its integer rules are still work in
  progress in the alpha, so building against them earlier would be built twice). `KsLanguage.V2`
  end to end as "Language versions" above describes: the enum syntax, the integer typing rules in
  the checker and the evaluator, bit fields' storage types, `SpecOptions.AssumedLanguage`, and the
  2.0 test suite vendored with its own pass list. The YAML writer writes a spec in the language it
  was read as.

### Step 10: bounded caching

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
  `DecodedElementsKeptPerArray` decoded buffers alive (weak references), at 4 and at 1; with a
  recording spill store and a cap below each element's decoded size, reading every element twice
  with a scroll between opens one spill buffer each.
- **Arbitrary look-back**: such an array reads its last element right after scrolling back and
  forth, and its kept count grows with what was read - the exemption is deliberate, and the test
  says so.


### Signing and installing, before the first server release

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


## Open questions

- **Whether to offer Ksyrt to the Kaitai project's list of tools** once it is complete.
