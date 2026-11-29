# CLAUDE.md

Ksyrt is a Kaitai Struct **runtime**: it reads a binary format described by a `.ksy` file by
interpreting the file, where Kaitai's own compiler generates source code. "rt" is that
distinction - runtime against compiled. Its first host is Argonaut's hex view, but it knows
nothing of any host. The plan is [docs/plan.md](docs/plan.md).

## Concept: multi-GB inputs, minimal allocation, nothing read until asked for

Hosts point this at files of many gigabytes and draw the result while the user scrolls. So:

- **Laziness is the architecture.** Nothing reads an attribute until something asks for it, or
  for something placed after it - and placing an attribute needs the previous one's *size*, never
  its contents. A feature that must read ahead says so in its design and in a test.
- **Allocations are a cost to justify.** Integers are read from spans, through a `stackalloc`
  buffer when a span comes back short. Byte arrays and strings are decoded only when a value is
  asked for, never to lay something out. Values are structs, so arithmetic does not box. No LINQ
  on a read path.
- **Memory grows with what is looked at, not with the input.** A structure kept per element of a
  repeat (a checkpoint table) is sparse; anything proportional to the input's size needs a
  reason in its design.
- **Heavy work is the host's to schedule.** Every query takes a budget and comes back pending
  rather than running past it; unbudgeted work runs in `Settle`, which a host calls from a
  background thread. The runtime has no threads and no async of its own.
- **It never blocks and never throws out of the tree API.** A value that cannot be read is an
  error on its node and the rest stays readable. A read past the end of an input still arriving
  is *incomplete*, not an error - waiting is the host's decision.
- **Benchmarks for hot paths** (primitive reads, expression evaluation, a repeat walk) go in
  `Ksyrt.Tests/Benchmarks`, and a change to a hot path runs them.

## Reading the input: `IBinaryInput`

Every read goes through `IBinaryInput` (`Ksyrt/Input`). Its two traps are silent, so:

- **`GetContiguousSpan` returns up to what was asked for**, short at an internal boundary. A loop
  advances by the length returned and treats an empty span as the end.
- **`AvailableLength` is what has arrived, not a total.** Never snapshot it. Read
  `LengthSettled` **before** `AvailableLength`, every time both are needed, and use those two
  values together; the other order lets an input settle between the reads and hands back an old
  length with a settled flag.
- **Anything finalised at the end of the data** (an `eos` repeat's count, `size-eos`, a
  terminator never found) is conditional on `LengthSettled`, or a partial answer is frozen into a
  memo forever.
- A test input that grows (the equivalent of Argonaut's `GrowingByteSource`) is the only thing
  that exercises this; every other input is settled from birth.

## Kaitai semantics

- **The reference is the language as Kaitai's runtimes implement it**, not what seems sensible.
  The C# runtime's `KaitaiStream` (MIT) is the source for reading rules - bit reads, alignment,
  terminators, `process_*` - ported to spans, never wrapped: it is a `BinaryReader` with one
  mutable position and allocates on every byte read. Code ported from it is credited in
  `THIRD-PARTY-NOTICES.txt`.
- **Kaitai's compiler is GPLv3 and never enters the build.** It runs only in the tooling that
  writes reference outputs, which are committed as data.
- **Unsupported features are listed, not guessed at.** A schema using one fails at the attribute
  that uses it, naming the feature.

## Memos: written once, pure, no locks

Every result in the object graph is a pure function of the input's bytes and the schema, and is
published once as an immutable value. Two threads working out the same result can only do the
work twice, never disagree, so the read path takes no locks. Anything that would make a result
depend on read order or on mutable state breaks this, and is not allowed.

## Ownership: whoever opens something disposes it

One level at a time, and nobody releases what was handed to them. `IDisposable` is the signal
that the holder must dispose, so it appears only on what the holder opened:

- **The input is the host's.** It is handed to Ksyrt, so Ksyrt never releases it - which is why
  `IBinaryInput` is not `IDisposable`.
- **The tree is the host's.** `spec.Open(input, options)` returns an `IDisposable` tree; the host
  disposes it, and keeps the input (and any store) alive until it has.
- **A store the host passes in is borrowed.** `ISpillStore` is not `IDisposable`; Ksyrt never
  closes it, and the host owns its lifetime.
- **What Ksyrt opens through a host's factory is Ksyrt's.** Each `ISpillBuffer` from
  `store.Open` is disposed by Ksyrt - on eviction, or when the tree is disposed - never by the
  host, which never sees it.

A new type that holds a resource decides which row it is before it is written, and the plan's
"Ownership" table gains it.

## Project layout: folders by feature, not by technical layer

Folders are namespaces, named for what they hold. The top level is **the language's features**,
each owning everything about itself - reading its keys out of a spec, checking them, and reading
the input for them - rather than a "parser" layer, a "model" layer and an "evaluator" layer that
every feature is smeared across. `Repeats` holds the `repeat` keys, the count, the element
lookup and the checkpoint table; `Processing` holds `process:`, the built-in processors and the
custom-processor registry.

- **What every feature builds on moves down, not sideways**: `Input`, `Streams`, `Specs` (the
  loaded file and its positions) and `Expressions`. A feature referencing another is legitimate
  only as composition.
- **No loose files at the root namespace.** Every file goes in a folder named for its concern;
  `LayoutTests` rejects a type in `Ksyrt` itself.
- **An interface lives with the code that consumes it**, never in a `Contracts` or `Interfaces`
  folder.
- **Tests mirror the source** (`Ksyrt.Tests/Repeats` tests `Ksyrt/Repeats`); shared test helpers
  go in `Support`, benchmarks in `Benchmarks`, vendored conformance data in `Conformance`.
- **Nothing references a host.** `LayoutTests` rejects a reference to Argonaut or Avalonia.

## Naming: say what it means, not what it is

Names carry intent. A member named for its *type* or its *mechanism* forces every reader to go
find out what it is for.

- **Banned as a whole name**: `Token`, `Cancel`, `Handle`, `Data`, `Info`, `Item`, `Value`,
  `Manager`, `Helper`, `Process`, `Update`. Each names a category, not a role. (Kaitai's
  own vocabulary - an attribute's `value:`, `process:` - is fine as a key's text; it is the C#
  member that says what it means: `ValueInstance`, `ProcessedStream`.)
- **Cancellation tokens are named for the event that fires them**, in the present participle:
  `Settle(node, stopping)`, never `token` or `ct`.
- **Methods say what stops, not that something is cancelled.** `RequestStop()`, not `Cancel()`.
- **Two things of the same type in one class are distinguished by name** - never one bare and one
  qualified.
- **Type-suffixed private fields are fine** where the type genuinely is the meaning and only one
  exists. The rule bites hardest on public members, which is most of a library's surface.

## Doc comments

The public API is the product: every public member has a doc comment saying what it promises,
including what it does not (a short span, a pending result). `GenerateDocumentationFile` is on
and warnings are errors, so a missing one fails the build.

## The lazy core: what placing and reading keep, and what they never do

- **Placing is not reading.** An attribute is placed from the end of the one before it
  (`KsObject.PlaceSeq`), and a placement asks of the attribute's bytes only that they are there
  (`KsStream.CanRead`), plus the sizes and conditions its own expressions name. Values are read
  when asked for and are not kept, except objects and arrays, which carry their own memos.
- **Only final answers are memoised.** `Incomplete` is never published, and neither is anything
  caused by the nesting limit (`KsObject.IsTransient`): it depends on how deep a read happened to
  start, not on the bytes. Everything else - a placement, a failure, a value instance's result - is
  written once with a compare-and-swap, and two threads can only do the same work twice.
- **A walk of a repeat keeps starts, not objects.** `KsArray` places elements with
  `TransientChildren`, which keeps nothing, so memory is eight bytes per element walked and not an
  object each; the object of an element is made when that element is asked for.
- **Order never changes an answer.** `LazyEqualsEagerTests` reads every case of the suite in
  reading order and in a shuffled one and compares every node. Anything that would differ - an
  array's range depending on whether it had been walked, `_io.pos` in an instance depending on
  who asked first (it is where the first `seq` attribute that needs the instance starts, or the
  end of the `seq`) - is defined as a function of the spec instead.
- **Unsupported is an error on a node.** A `process:` nobody registered, an import
  nobody supplied or an opaque type nobody supplied is a `Spec` or `Decoding` problem naming it; it fails that node's value
  and leaves placing, and so every sibling, alone. Nothing throws out of `Ksyrt.Tree`.
- **A conformance case that starts passing is listed.** `Ksyrt.Tests/Conformance/passing.txt` is
  the pass list; `KSYRT_UPDATE_CONFORMANCE=1` rewrites it from a run.
