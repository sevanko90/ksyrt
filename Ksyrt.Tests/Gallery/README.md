# The format gallery

Real formats from Kaitai's format library, a few sample files of each, and the reference compiler's
dump of every sample. Ksyrt's dump of a sample must agree with the reference
(`Dump/GalleryAgreementTests`), and every sample is also read in every order, under budgets, truncated,
corrupted and as it arrives (`Tree/RobustnessTests`, `Conformance/LazyEqualsEagerTests`).

## Formats

`formats/` holds `.ksy` files copied unchanged from
https://github.com/kaitai-io/kaitai_struct_formats at commit `8d8353c5059e6cff0d9500313d6650000aab92c2`
(2026-11-07), in the folders they have there, so the absolute imports (`/common/riff`) resolve against
`formats/`. Only formats whose `meta/license` is permissive were taken. Each file's licence is the one
its own `meta/license` states (the library has no single licence file):

| File | Licence |
| --- | --- |
| `archive/gzip.ksy`, `archive/zip.ksy` | CC0-1.0 |
| `common/dos_datetime.ksy`, `common/riff.ksy`, `common/vlq_base128_be.ksy`, `common/vlq_base128_le.ksy` | CC0-1.0 |
| `database/sqlite3.ksy` | CC0-1.0 |
| `executable/elf.ksy`, `executable/microsoft_pe.ksy` | CC0-1.0 |
| `executable/mach_o.ksy` | MIT |
| `image/bmp.ksy`, `image/exif.ksy`, `image/gif.ksy`, `image/icc_4.ksy`, `image/ico.ksy`, `image/png.ksy` | CC0-1.0 |
| `media/avi.ksy`, `media/ogg.ksy`, `media/quicktime_mov.ksy` | CC0-1.0 |
| `media/wav.ksy` | BSD-3-Clause-Attribution |
| `serialization/asn1/asn1_der.ksy` | CC0-1.0 |

`mach_o.ksy` (MIT) and `wav.ksy` (BSD-3-Clause-Attribution) name their licence in `meta/license` and
carry no copyright line of their own; the files are kept as they are, and the credit for them is in
`THIRD-PARTY-NOTICES.txt` at the repository root. The format library has no `tar`; `cpio_old_le` was not
needed.

## Samples

`samples/<format>/` holds small valid files of each format (a few hundred bytes to a few kilobytes), made by
`tools/gallery-reference/make-samples.py`: standard-library Python with fixed inputs, so running it again
gives the same bytes (apart from what Python's `zlib` and `sqlite3` write about themselves). They were made
by that script and are data; Ksyrt's tests read them, they are never rebuilt in a test run.

## References

`reference/<format>/<sample>.json` is `ksdump --format json` of the sample, written by
`tools/gallery-reference/make-references.sh` in the container its `Dockerfile` builds (Kaitai's compiler
and visualizer are GPLv3 and stay in it; only their output is committed). `reference/VERSIONS.txt` names
the tool versions used. **There are no references yet**: they need Docker, and the agreement test is
skipped until they are committed (its skip reason says so). Until then the shape `KsDump` writes is
provisional - see `Dump/GalleryAgreementTests`.

## Differences

`differences.txt` lists each place Ksyrt's dump differs from a reference on purpose, or because the reference
is wrong, as `format/sample path: reason`. A difference that is not listed fails the agreement test, and a listed one
that is gone fails it too.
