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
`tools/gallery-reference/make-references.sh` in the container its `Dockerfile` builds. Kaitai's compiler
and visualizer are GPLv3 and stay in the container; only their output is committed.

    docker build -t ksyrt-gallery-reference tools/gallery-reference
    docker run --rm -v "$PWD:/work" ksyrt-gallery-reference

Versions used, pinned in the `Dockerfile` and written by the script to `reference/VERSIONS.txt`:

| Tool | Version |
| --- | --- |
| Kaitai Struct compiler (release `.deb`) | 0.11 |
| `kaitai-struct-visualizer` gem (`ksdump`) | 0.11 |
| `kaitai-struct` runtime gem | 0.11 |
| Ruby (image `ruby:3.3-bookworm`) | 3.3.14, digest `sha256:e2bd2e75c5543d79ce392526f3b53ebae08d7004449771fac54d4303ab1ec22d` |

What ksdump does, as the references show it, and `KsDump` does the same: members of an object, `seq`
attributes, instances and parameters together, in alphabetical order; a node with no value is left out
of its object; bytes are one string of upper-case hexadecimal pairs separated by spaces; an enum value is
`<enum>_<member>`; numbers are numbers. ksdump stops at the first exception, which leaves its `.json` empty and
its complaint in `<sample>.error.txt`: `sqlite3/sample.db` is one (the format's own `as_str` reads `len_content`, which
is nil for an integer column), and Ksyrt must show an error somewhere in its dump of it.

## Differences

`differences.txt` lists each place Ksyrt's dump differs from a reference on purpose, or because the reference
is wrong, as `format/sample path: reason`. A difference that is not listed fails the agreement test, and a listed one
that is gone fails it too.
