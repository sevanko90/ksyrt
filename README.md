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

Ksyrt is not part of the Kaitai Struct project. It follows the language as Kaitai's runtimes
implement it, and is tested against Kaitai's own test suite.

## Licence

MIT. See [LICENSE](LICENSE).
