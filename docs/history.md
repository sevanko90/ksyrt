# Ksyrt history

What each finished step built, and what it found on the way, kept because the reasons behind
smaller decisions live here. `docs/design.md` holds the current design and `docs/plan.md` what is
left; where history and the design differ, the design is right. Written as each step was planned
and finished, so it reads in the future tense in places and refers to steps by number.

## The finished steps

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

## Step 5 in detail: large-file guarantees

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

## Step 6 in detail: processing, hooks and imports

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

## Step 7 in detail: complete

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

"Complete" means what the plan's Steps list says. Every conformance and `formats_err` case is passing or
on a written list with a reason, the gallery agrees with the reference or each difference is
listed, and the laziness, lazy-equals-eager and robustness tests hold.

## The README's usage example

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

## Step 9 in detail: the MCP server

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
which the README says) - its steps are in `docs/steps/signing-and-installing.md`, and it comes before the first release that ships the
server.

