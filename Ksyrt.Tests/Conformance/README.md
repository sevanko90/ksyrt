# Kaitai Struct test suite

The files here are parts of Kaitai's own test suite, copied unchanged:

- `formats/` - the suite's specs, one per language feature (subfolders included:
  `for_rel_imports` and `ks_path` are what the import specs import). 339 files.
- `formats_err/` - its deliberately broken specs, each opening with a comment that gives the
  compiler's expected error. 156 files.
- `src/` - the binary inputs the cases parse. 60 `.bin` files.
- `spec/ks/` - the language-neutral expectations (`.kst`), one per case: the input, then
  `asserts` of an `actual` and an `expected` expression, or the `exception` reading it must
  end in. 320 files.

Source: https://github.com/kaitai-io/kaitai_struct_tests, commit
`8c9dc3dca19b865ab2be69e26decebd7cb693be1` (2026-11-25). Licence: MIT, reproduced below.

Ksyrt's tests read them from the test assembly's output folder (`Support/ConformanceFormats`).
Step 2 loads every spec of `formats/` with no diagnostic and writes it back out
(`Specs/SpecCorpusTests`); of `formats_err/`, the specs whose error is in the file's structure
(a bad name, an unknown key, a malformed `meta`, broken YAML) give the diagnostic listed in
`Specs/SpecErrorCorpusTests`, and the rest - errors of types, expressions and values, which later
steps own - load clean until those steps list them. Step 3 parses every expression and
`type`/`process` reference in `formats/` (`Expressions/ExpressionCorpusTests`), and lists the
`formats_err/` specs whose error is a parse error. Step 4's conformance runner
(`ConformanceRunnerTests`) opens each `.kst`'s spec over its input and
evaluates every assert in the spec's own expression language; `passing.txt` is the committed list
of cases that pass. A case that passes and is not listed fails the test until it is added (a
newly passing case is a change to record), and a listed case that fails is a regression, so the
list only grows. Setting `KSYRT_UPDATE_CONFORMANCE=1` rewrites `passing.txt` from a run.

### The broken specs

`Types/SpecCheckTests` holds all of `formats_err/` to what its comments say: for each spec, a
diagnostic - found loading or by `KsSpecChecks.Check` - on the line the comment's path leads to, of the
kind the compiler's sentence means (wording is the compiler's own, so `Support/ExpectedSpecError` maps
sentences to `SpecProblem`s). `formats_err_passing.txt` is the pass list, kept as `passing.txt` is. All
154 broken specs pass; the other two files of the folder, `params_def_top_imported.ksy` and
`params_def_subtype_imported.ksy`, are not errors but the specs the `params_call_*` cases import. What
is looser than the compiler:

- `expr_sizeof_value_dynamic3.ksy` opens with `# ?`: the suite states no error. The test expects what
  its twin `expr_sizeof_value_dynamic2.ksy` gets.
- A `_sizeof` of something whose size depends on what is read is an error to the compiler, and to
  `Check` only as a whole `value:` (`_sizeof`, `name._sizeof`); inside a larger expression it is read
  at run time as for any other.
- The compiler warns about an encoding it does not know; `Check` warns too, though reading a string
  with it fails its node.

Update them by copying the four folders from a newer commit and changing the commit above - never
edit one in place.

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

## Gallery

`gallery/common/vlq_base128_le.ksy` is not part of the suite: it is the format gallery's
variable-length quantity spec (CC0), reproduced because the suite's `imports_abs` case imports it
from `/common/vlq_base128_le` and Kaitai 2.0's compiler no longer bundles the gallery. The runner
gives each spec's loader a `DirectoryImportResolver` over the case's folder, `formats/ks_path` and
`gallery/`, and the four opaque specs the suite uses (`hello_world`, `params_def`,
`opaque_external_type_02_child`, `term_strz`).
