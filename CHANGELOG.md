# Changelog

All notable changes to Ksyrt are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and Ksyrt follows
[Semantic Versioning](https://semver.org/).

## [0.1.0] - 2026-11-29

The first release: a Kaitai Struct runtime for .NET that reads a format by interpreting its `.ksy`
file, lazily, over inputs of many gigabytes.

### Added

- **Reading**: every primitive, bit field, `bytes`, `str`/`strz` with their encodings, `contents`,
  `size`, `terminator`, `pad-right`, `valid`, enums, `if`, `repeat` (`expr`, `until`, `eos`), switches,
  parameters, instances (`pos`, `io`, `value`), `meta/endian` and `bit-endian` including switched
  endianness, and the expression language with Kaitai's integer rules.
- **The tree**: `KsySpec.Load`, `spec.Open(input)` and `spec.Open(input, at: offset)` give a `KsTree` whose
  nodes (`KsNode`) read nothing until asked, describe themselves (name, kind, type, range, doc, path), and
  never throw: a value that cannot be read is an error on its node.
- **Inputs**: `IBinaryInput` and `MemoryInput`; `MappedInputSource` for files; inputs that grow, with
  `Incomplete` kept apart from errors.
- **Large inputs**: arithmetic access to fixed-size repeats, checkpoints for walks of the rest, `KsBudget`
  and `Pending`, `tree.Settle`, `tree.Walk`, `tree.Locate`, kept indexes.
- **Processing**: `process: xor`, `rol`, `ror` and `zlib`, custom processors, decoded-data caps and spill
  stores (`TempFileSpillStore`), imports through a resolver (`DirectoryImportResolver`), opaque types.
- **`KsySpec.Check()`**: the errors of names, types and values in a spec, found all at once and
  positioned, with warnings for encoding names and style. It reports every one of the 154 broken specs
  of Kaitai's test suite (`formats_err`) as the compiler does.
- **`KsDump.Write`**: a node and everything under it as JSON, streamed, with markers for what a budget stopped or has not arrived. Its shape is that of `ksdump --format json` (members by name, hexadecimal bytes, `enum_member` names, parameters as members), held to the reference compiler's output over the gallery.
- Conformance with Kaitai's test suite (`Ksyrt.Tests/Conformance`), a gallery of thirteen real formats
  with samples, and robustness tests over truncated, corrupted, random and arriving inputs.

### Not supported

See "What is not supported" in the README. Kaitai Struct 2.0's language is planned.
