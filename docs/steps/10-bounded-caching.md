# Step 10: bounded caching

Part of the Ksyrt plan ([plan.md](../plan.md)); the design it changes is in
[design.md](../design.md).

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

**7. The MCP server passes them through.** An AI driving `ksyrt-mcp` knows what it is about to
read - a few fields of a header, or every element of a huge array - and can choose for itself:

- `open` gains two optional arguments, `elements_kept_per_array` and
  `decoded_elements_kept_per_array`, defaulting to Ksyrt's. They go into the tree's
  `ReadOptions`, so they hold for the life of the handle; changing them means opening again.
- The tool's description says what each trades - memory against reading elements again when
  scrolled back to - so a model can decide without reading the docs; `open`'s response states the
  values in effect.
- A negative value, or a decoded bound above the element bound, is a tool error saying what is
  accepted, as for any bad argument.
- The command line's subcommands take the same as `--elements-kept-per-array` and
  `--decoded-elements-kept-per-array`.
- **Tests**: through the in-memory client, `open` with both set reports them and a bad value is a
  tool error; a subcommand with the flags gives the same listing as without.

**8. Words and the release.**

- `KsDump`'s comment and the README's "a dump keeps the objects it reaches" go: a dump keeps at
  most the bound per array. The README's "Large arrays" bullet and "Budgets and threads" say what
  the bound is, that a held node stays valid, and that a host showing more rows of one array than
  the bound should raise it; "What is not supported" gains the two unbounded cases of item 6.
  `KsArray.MemoryKept()` reports the elements kept too, for the tests.
- **0.2.0**: `VersionPrefix` 0.2.0 and a `CHANGELOG.md` entry - Added `ElementsKeptPerArray` and
  `DecodedElementsKeptPerArray`;
  Changed: an array keeps at most that many elements, and `KsNode` equality is structural -
  beside the `ksyrt-mcp` entry already under Unreleased, which gains `open`'s two new arguments. Argonaut moves its pin before its 2.2.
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
