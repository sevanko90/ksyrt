#!/bin/sh
# Checks a packed Ksyrt.nupkg holds what a release must: the README the package page shows, the licence
# text, the third-party notices, the library for net10.0 with its documentation, and a version with no
# prerelease suffix. Run by the release job of .github/workflows/build.yml, and by hand:
#
#   dotnet pack Ksyrt/Ksyrt.csproj -c Release -o packages && tools/package/check-package.sh packages/Ksyrt.0.1.0.nupkg
set -eu

package=${1:?usage: check-package.sh <Ksyrt.x.y.z.nupkg>}
listing=$(unzip -Z1 "$package")
failed=0

need() {
  if ! printf '%s\n' "$listing" | grep -qx "$1"; then
    echo "missing from the package: $1" >&2
    failed=1
  fi
}

need README.md
need LICENSE
need THIRD-PARTY-NOTICES.txt
need lib/net10.0/Ksyrt.dll
need lib/net10.0/Ksyrt.xml
need Ksyrt.nuspec

version=$(unzip -p "$package" Ksyrt.nuspec | sed -n 's|.*<version>\(.*\)</version>.*|\1|p')
case "$version" in
  *-*) echo "the version $version has a prerelease suffix" >&2; failed=1 ;;
  '') echo "the package has no version" >&2; failed=1 ;;
esac

unzip -p "$package" Ksyrt.nuspec | grep -q '<readme>README.md</readme>' || { echo "the nuspec does not name the README" >&2; failed=1; }
unzip -p "$package" Ksyrt.nuspec | grep -q 'type="expression">MIT<' || { echo "the nuspec does not say MIT" >&2; failed=1; }

[ "$failed" -eq 0 ] && echo "$package is a release: version $version."
exit "$failed"
