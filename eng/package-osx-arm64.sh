#!/usr/bin/env bash
# Package a fresh Native AOT publish directory without modifying the build or NuGet cache.
set -euo pipefail

root=${1:-dist/aot-osx-arm64}
archive=${2:-dist/Crafto-aot-osx-arm64.tar.xz}
command -v xz >/dev/null || { echo 'Install xz first (brew install xz).' >&2; exit 1; }
[[ -x "$root/Crafto" ]] || {
    echo "Incomplete Native AOT publish directory: $root" >&2; exit 1;
}
[[ $(lipo -archs "$root/Crafto") == arm64 ]] || {
    echo 'Expected an arm64 executable.' >&2; exit 1;
}

mkdir -p "$(dirname "$archive")"
output_dir=$(cd "$(dirname "$archive")" && pwd -P)
if [[ "$output_dir/" == "$(cd "$root" && pwd -P)/"* ]]; then
    echo 'Place the archive outside the publish directory.' >&2; exit 1
fi
work=$(mktemp -d "$output_dir/.osx-package.XXXXXX")
trap 'rm -rf "$work"' EXIT
stage="$work/stage"
mkdir "$stage"
# Keep all runtime assets, including newly introduced native libraries, but not debug symbols.
export COPYFILE_DISABLE=1
tar -cf - --exclude='*.dSYM' --exclude='*.pdb' -C "$root" . | tar -xf - -C "$stage"
skia="$stage/libSkiaSharp.dylib"
# UI releases may link Skia statically. Thin only when a sidecar is actually published.
if [[ -f "$skia" ]]; then
    lipo -verify_arch arm64 "$skia"
    if [[ $(lipo -archs "$skia") != arm64 ]]; then
        lipo "$skia" -thin arm64 -output "$work/skia-arm64.dylib"
        mv "$work/skia-arm64.dylib" "$skia"
    fi
    [[ $(lipo -archs "$skia") == arm64 ]]
fi
tar -cf - -C "$stage" . | xz -6 -c > "$work/archive.tar.xz"
xz -t "$work/archive.tar.xz"
mv "$work/archive.tar.xz" "$archive"
printf 'Created %s\n' "$archive"
