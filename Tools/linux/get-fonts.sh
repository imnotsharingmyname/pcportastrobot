#!/usr/bin/env bash
# Downloads the openly licensed Noto fonts (SIL Open Font License) that AnyPS5's libSceFont accepts
# in place of the console's system fonts. Mirrors Tools/release/get_fonts.ps1 for Linux releases.
# Usage: Tools/linux/get-fonts.sh [OUT_DIR] [LICENSES_DIR]
set -euo pipefail

OUT="${1:-Build/RunHybrid/anyps5-fonts}"
LICENSES_DIR="${2:-}"
NOTO="https://raw.githubusercontent.com/notofonts/notofonts.github.io/main/fonts"
NOTO_CJK="https://raw.githubusercontent.com/notofonts/noto-cjk/main/Sans/OTC"

mkdir -p "$OUT"
if [ -n "$LICENSES_DIR" ]; then
  mkdir -p "$LICENSES_DIR"
fi

download() {
  local url="$1"
  local dest="$2"
  if [ -s "$dest" ]; then
    return 0
  fi
  local tmp="${dest}.tmp"
  rm -f "$tmp"
  curl -fsSL --retry 3 --retry-delay 2 -o "$tmp" "$url"
  mv -f "$tmp" "$dest"
}

for w in Light Regular Medium Bold LightItalic Italic MediumItalic BoldItalic; do
  download "$NOTO/NotoSans/full/ttf/NotoSans-${w}.ttf" "$OUT/NotoSans-${w}.ttf"
done

for family in NotoSansThai NotoSansArabic; do
  for w in Light Regular Medium Bold; do
    download "$NOTO/${family}/full/ttf/${family}-${w}.ttf" "$OUT/${family}-${w}.ttf"
  done
done

for w in Light Regular Medium Bold; do
  download "$NOTO_CJK/NotoSansCJK-${w}.ttc" "$OUT/NotoSansCJK-${w}.ttc"
done

LICENSE_TARGET="${LICENSES_DIR:-$OUT}"
download "https://raw.githubusercontent.com/notofonts/latin-greek-cyrillic/main/OFL.txt" "$LICENSE_TARGET/OFL-NotoSans.txt"
download "https://raw.githubusercontent.com/notofonts/noto-cjk/main/Sans/LICENSE" "$LICENSE_TARGET/OFL-NotoSansCJK.txt"

COUNT=$(find "$OUT" -maxdepth 1 -type f \( -name '*.ttf' -o -name '*.ttc' \) | wc -l)
if [ "$COUNT" -lt 20 ]; then
  echo "error: expected at least 20 font files in $OUT, found $COUNT" >&2
  exit 1
fi
echo "Staged $COUNT system font files in $OUT"
