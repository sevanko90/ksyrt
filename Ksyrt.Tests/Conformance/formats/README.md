# Kaitai Struct test-suite specs

The `.ksy` files here are the `formats/` folder of Kaitai's own test suite, copied unchanged
(subfolders included: `for_rel_imports` and `ks_path` are what the import specs import).

- Source: https://github.com/kaitai-io/kaitai_struct_tests, folder `formats/`
- Commit: `8c9dc3dca19b865ab2be69e26decebd7cb693be1` (2026-11-25)
- Files: 339
- Licence: MIT, reproduced below.

Ksyrt's tests read them from the test assembly's output folder (`Support/ConformanceFormats`):
step 2 loads every one and writes it back out (`Specs/SpecCorpusTests`); the conformance runner
of later steps reads the same files with the suite's inputs and expectations. Update them by
copying the folder from a newer commit and changing the commit above - never edit one in place.

The suite's deliberately broken specs are in its `formats_err/` folder, which is not vendored:
they fail in the compiler's type checking, which Ksyrt's later steps own. Every spec in
`formats/` is valid YAML with a valid structure; the ones expected to fail do so when read
(an unknown encoding, a validation that does not hold).

## Licence

MIT License

Copyright (c) 2019 Kaitai Project

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
