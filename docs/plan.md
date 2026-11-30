# Ksyrt plan

Goal: a Kaitai Struct runtime for .NET that reads any format a `.ksy` file describes - ZIP, ISO,
MKV, a game's save files - by interpreting it, lazily, over inputs of many gigabytes, with no
dependency on any host. Complete and tested on its own terms: conformance with Kaitai's own test
suite, and agreement with the reference compiler's output over the format gallery.

Its first host is Argonaut's hex view; that integration is planned in Argonaut
(`docs/kaitai-interpreter-plan.md` there).

The documents:

- **This plan**: what is decided, where things stand, what is next.
- **[design.md](design.md)**: how Ksyrt works, as it stands - the input, streams, expressions,
  repeats, budgets, walks, processing, ownership, the public tree, specs, language versions, the
  MCP server, testing.
- **[steps/](steps/)**: the detail of each step still to build.
- **[history.md](history.md)**: what each finished step built and found. Where it and the design
  differ, the design is right.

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

## Status

**0.1.0 released**, with the MCP server. 319 of the suite's 320 conformance cases pass (the one
left is a `ks-debug` case), all 154 broken specs give their error, and thirteen gallery formats
agree with the reference compiler but for three listed bugs of the reference.

## Steps

Each step ends with its tests passing and the package usable for what it covers. Numbers are
kept as first planned, since other documents refer to them.

### Done

Each in a line; [history.md](history.md) has the detail.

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

### Next, in the order they ship

- **Step 10, bounded caching**, released as 0.2.0, before step 8 and before Argonaut builds its
  panel over node identities (Argonaut pins 0.1.0 until then): an array keeps at most
  `ReadOptions.ElementsKeptPerArray` elements, and the decoded bytes of at most
  `DecodedElementsKeptPerArray`; node equality becomes structural.
  [steps/10-bounded-caching.md](steps/10-bounded-caching.md).
- **Signing and installing**, before the first release that ships the server: macOS signing and
  notarisation, optional Windows signing, one-line install scripts, the MCP Registry and an MCP
  Bundle. [steps/signing-and-installing.md](steps/signing-and-installing.md).
- **Step 8, Kaitai Struct 2.0**, once 2.0 reaches beta (its integer rules are still work in progress
  in the alpha, so building against them earlier would be built twice). `KsLanguage.V2` end to end
  as [design.md](design.md)'s "Language versions" describes: the enum syntax, the integer typing
  rules in the checker and the evaluator, bit fields' storage types, `SpecOptions.AssumedLanguage`,
  and the 2.0 test suite vendored with its own pass list. The YAML writer writes a spec in the
  language it was read as.

## Open questions

- **Whether to offer Ksyrt to the Kaitai project's list of tools** once it is complete.
