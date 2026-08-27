#!/usr/bin/env bash
# Vendor the cccc complexity binary (single Rust binary) into vendor/.
# Usage: ./scripts/vendor-cccc.sh
set -euo pipefail

VERSION="${1:-v1.6.0}"
DEST="$(cd "$(dirname "$0")/.." && pwd)/vendor"
mkdir -p "$DEST"

case "$(uname -s)-$(uname -m)" in
  Linux-x86_64)  TARGET="x86_64-unknown-linux-musl" ;;
  Linux-aarch64) TARGET="aarch64-unknown-linux-musl" ;;
  Darwin-x86_64) TARGET="x86_64-apple-darwin" ;;
  Darwin-arm64)  TARGET="aarch64-apple-darwin" ;;
  *)
    echo "unsupported platform: $(uname -s)-$(uname -m)" >&2
    exit 1
    ;;
esac

URL="https://github.com/moznion/cccc/releases/download/${VERSION}/cccc-${VERSION}-${TARGET}.tar.gz"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

echo "fetching $URL"
curl -sL "$URL" -o "$TMP/cccc.tar.gz"
tar xzf "$TMP/cccc.tar.gz" -C "$TMP"
install -m 0755 "$TMP/cccc" "$DEST/cccc"
echo "installed: $DEST/cccc"
echo "add to your shell: export QLX_CCCC_BIN=$DEST/cccc"
