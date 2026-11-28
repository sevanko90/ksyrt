# Ksyrt plan

Goal: a Kaitai Struct runtime for .NET that reads any format a `.ksy` file describes - ZIP, ISO,
MKV, a game's save files - by interpreting it, lazily, over inputs of many gigabytes, with no
dependency on any host. Complete and tested on its own terms: conformance with Kaitai's own test
suite, and agreement with the reference compiler's output over the format gallery.

Its first host is Argonaut's hex view; that integration is planned in Argonaut
(`docs/kaitai-interpreter-plan.md` there).

Status: planned. The repository holds the project skeleton and the input contract.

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
- **Laziness is designed in from the first commit**, not added later.
- **It never blocks and never throws out of the tree API.** A value needing more work than the
  caller allowed comes back pending; one that cannot be read comes back as an error on its node,
  and the rest stays readable - the way the Kaitai web IDE shows a partial parse.
- **It targets the current Kaitai language (0.11)** and lists what it does not support.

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
- **A test oracle**: the runtime's NuGet package, referenced by `Ksyrt.Tests` only, reads the
  same random bytes as Ksyrt's stream, for every primitive, bit width and terminator
  combination, and the two must agree.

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
| `Repeats` | `repeat: expr / until / eos`, element lookup, the checkpoint table |
| `Instances` | value instances and positioned instances |
| `Processing` | `process:`, the built-in processors, custom processors, the decoded-size cap |
| `Imports` | `meta/imports` and `IKsyImportResolver` |
| `OpaqueTypes` | types read by host code, registered by name |
| `Budgets` | the budget, query results (ready, failed, incomplete, pending) and `Settle` |
| `Tree` | the public tree a host walks, and node identity |
| `Dump` | the JSON writer in `ksdump`'s shape |

## Design

### Streams and objects

A **stream** is a value type: the input, a window `[start, end)`, and a bit position. `size:` on
an attribute opens a sub-stream over its bytes, which bounds everything under it - a child can
never read past it, and a type it does not understand is skipped cleanly. Sub-streams cost nothing
but the struct.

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

Kaitai's expressions are typed: integers, floats, booleans, strings, byte arrays, enums, user
types, arrays. Ksyrt parses each once to a syntax tree, checks its types against the resolved
spec, and evaluates it over `KsValue`, a struct holding an integer, double, bool or reference -
so arithmetic does not box. Kaitai's semantics where they differ from C#'s: `%` and integer `/`
on negatives, string and array methods, `.to_i`, `.as<>`, `_io`, `_parent`, `_root`, `_index`,
`_`.

### Repeats

Arrays are the large-file case - a million ZIP entries, every cluster of a film:

- **Elements of a fixed size**: element `i` is at `start + i × size`. Arithmetic, constant time,
  nothing stored.
- **Elements of variable size**: found by walking from the start. The walk records a
  **checkpoint** every 1,024 elements (element number → offset, in a growable `long[]`), so
  reaching element `i` later costs a seek to the nearest checkpoint and at most 1,023 steps. Ten
  million elements cost about ten thousand longs.
- **`repeat-expr`**: the count is the expression's value, known up front, even when the elements
  are not.
- **`repeat-until` and `repeat: eos`**: the count is unknown until the walk reaches the end. The
  array reports "at least `n` so far" and whether its walk is complete.

### Budgets

Some answers are free (a fixed-size field's value) and some are a scan (the count of a
`repeat-until` over a 4 GB file). The caller decides how much it will pay:

- Every query takes a **budget** - bytes read and steps taken - and returns a result that is
  ready, failed, incomplete or **pending**.
- **`Settle(node, stopping)`** does the pending work with no budget, synchronously, honouring the
  `CancellationToken`. It is for a background thread, and publishes through the memos, so a
  later budgeted query finds it done.
- A walk over a repeat publishes its checkpoints as it goes, so a long scan becomes visible a part
  at a time.

### Processed data and hooks

- **`process:`** decodes a sized attribute's bytes into a buffer and parses its type from a
  `MemoryInput` over it. Nodes under it carry a stream identity of their own, which a host maps
  back to the raw attribute's range. The decoded size is capped (configurable); over the cap the
  node fails with a message rather than allocating gigabytes. A host may supply a store for big
  decoded buffers (Argonaut would spill to a temp file).
- **Custom processors** (`process: my_cipher(key)`) and **opaque types** are registered by name:
  the escape hatch for whatever the language cannot describe.
- **Imports** resolve through an `IKsyImportResolver` the host supplies, so Ksyrt never touches
  the file system.

### The public tree

What a host walks, deliberately UI-free:

- A **node** has a name, a kind (scalar, string, byte array, object, array), its type as text, its
  range (offset, size if known, and a bit offset and width for bit fields), its stream, its value
  (typed, decoded on demand), the enum name for an enum value, its `doc`, and its `-` keys.
- An object's **children** are its `seq` attributes in order, then its instances, each resolved
  only when asked for. An array's children are indexable as well as enumerable.
- Nodes are cheap structs referring into the memoised graph, so a host can drop them freely.
- Each node has an **identity** that stays the same for the life of the graph - the path of
  attribute and element numbers from the root - which a host can use as a row key.

### Specs

YAML is read with YamlDotNet's representation model (MIT, trimming-safe because it does not
deserialize by reflection) into keys that keep their line and column, so every problem points at
its line. A spec can also be **built in code** - Argonaut uses that to translate C and C#
structs - and written back out as YAML.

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

1. **Skeleton and reading.** `IBinaryInput` and `MemoryInput` (done); the stream value type,
   every primitive (`u1`-`u8`, `s1`-`s8`, `f4`, `f8`, `b1`-`b64` in both bit endiannesses),
   `bytes` with `size`/`size-eos`/`terminator`, `str`/`strz` with encodings (legacy code pages
   through `CodePagesEncodingProvider`), and the `KaitaiStream` oracle tests.
2. **Specs.** YAML to keys with positions, diagnostics, specs built in code.
3. **Expressions.** Parser, type checker, evaluator, with the expression-only conformance cases.
4. **The lazy core.** Objects and memos, `seq`, sub-streams, `if`, all three repeats, `switch-on`,
   enums, `contents` and `valid`, parameters, value and positioned instances, `_io`, `_parent`,
   `_root`, `_index`. The conformance runner and its pass list arrive here.
5. **Large-file guarantees.** Static size analysis, arithmetic arrays, checkpoints, budgets,
   `Settle` with cancellation, the counting, synthetic and growing input tests.
6. **Processing, hooks and imports.** `process:` with the size cap, custom processors, opaque
   types, the import resolver.
7. **Complete.** The `ksdump`-shaped JSON writer, the gallery agreement tests, robustness tests,
   benchmarks, the README's list of what is unsupported and where Ksyrt differs, a first package
   release.

"Complete" means: every conformance case is either passing or on a written list with a reason,
the gallery formats agree with the reference compiler, and the laziness tests hold.

## Open questions

- **How big a processed buffer may grow** before it needs a host's store, and the default cap.
- **Whether to offer Ksyrt to the Kaitai project's list of tools** once it is complete.
- **CI**: GitHub Actions on Windows, macOS and Linux, as Argonaut's - the growth races surfaced
  only on Windows there.
