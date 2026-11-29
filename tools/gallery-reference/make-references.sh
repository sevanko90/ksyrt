#!/bin/sh
# Writes the reference dump of every gallery sample with the Kaitai compiler's own tools. Run by hand in the
# container (see the Dockerfile), from the repository root mounted at /work; never in the build, never in CI.
#
# For each format in the table below and each sample file of it, writes
#   Ksyrt.Tests/Gallery/reference/<format>/<sample>.json
# with `ksdump --format json`, and records the tool versions in Ksyrt.Tests/Gallery/reference/VERSIONS.txt.
# One -I only: a second one replaces the first. Absolute imports (/common/riff) are found under it.
# A sample ksdump stops on (it raises at the first error) leaves whatever it printed in the .json and its
# complaint in <sample>.error.txt; the agreement test compares Ksyrt only up to where the reference ends.
set -u

gallery=Ksyrt.Tests/Gallery
formats="$(pwd)/$gallery/formats"
samples="$gallery/samples"
out="$gallery/reference"

mkdir -p "$out"
{
  echo "kaitai-struct-compiler: $(kaitai-struct-compiler --version 2>&1 | head -n 1)"
  echo "kaitai-struct-visualizer: $(gem list --exact kaitai-struct-visualizer 2>/dev/null | tail -n 1)"
  echo "ruby: $(ruby --version)"
} > "$out/VERSIONS.txt"

# format name -> spec, relative to the formats folder
while read -r format spec; do
  [ -z "$format" ] && continue
  for sample in "$samples/$format"/*; do
    [ -f "$sample" ] || continue
    name=$(basename "$sample")
    mkdir -p "$out/$format"
    echo "$format/$name"
    ksdump --format json -I "$formats" "$sample" "$formats/$spec" \
      > "$out/$format/$name.json" 2> "$out/$format/$name.error.txt"
    [ -s "$out/$format/$name.error.txt" ] || rm -f "$out/$format/$name.error.txt"
  done
done <<'TABLE'
avi media/avi.ksy
bmp image/bmp.ksy
elf executable/elf.ksy
gif image/gif.ksy
gzip archive/gzip.ksy
ico image/ico.ksy
mach_o executable/mach_o.ksy
microsoft_pe executable/microsoft_pe.ksy
ogg media/ogg.ksy
png image/png.ksy
quicktime_mov media/quicktime_mov.ksy
sqlite3 database/sqlite3.ksy
wav media/wav.ksy
zip archive/zip.ksy
TABLE
