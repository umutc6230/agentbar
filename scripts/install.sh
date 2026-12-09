#!/usr/bin/env bash
set -euo pipefail

REPO="umutc6230/agentbar"
INSTALL_DIR="${AGENTBAR_INSTALL_DIR:-$HOME/.local/bin}"
BIN_PATH="$INSTALL_DIR/agentbar"

OS="$(uname -s)"
ARCH="$(uname -m)"

case "$OS" in
  Linux)  OS_TAG="linux" ;;
  Darwin) OS_TAG="osx" ;;
  *)
    echo "Unsupported OS: $OS (expected Linux or Darwin/macOS)" >&2
    exit 1
    ;;
esac

case "$ARCH" in
  x86_64|amd64)  ARCH_TAG="x64" ;;
  arm64|aarch64) ARCH_TAG="arm64" ;;
  *)
    echo "Unsupported architecture: $ARCH (expected x86_64 or arm64)" >&2
    exit 1
    ;;
esac

ASSET="agentbar-${OS_TAG}-${ARCH_TAG}"
VERSION="${1:-latest}"

if [ "$VERSION" = "latest" ]; then
  BASE="https://github.com/${REPO}/releases/latest/download"
else
  BASE="https://github.com/${REPO}/releases/download/${VERSION}"
fi
URL="${BASE}/${ASSET}"

if command -v sha256sum >/dev/null 2>&1; then
  SHA256="sha256sum"
elif command -v shasum >/dev/null 2>&1; then
  SHA256="shasum -a 256"
else
  echo "Need sha256sum or shasum to verify the download." >&2
  exit 1
fi

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

echo "Downloading ${ASSET} from ${URL}..."
if ! curl -fSL "$URL" -o "$TMP_DIR/$ASSET"; then
  echo "No ${ASSET} in this release. See https://github.com/${REPO}/releases or build from source (README)." >&2
  exit 1
fi
curl -fsSL "${BASE}/SHA256SUMS.txt" -o "$TMP_DIR/SHA256SUMS.txt"

# install only a file whose checksum the release lists
# SHA256SUMS.txt is written on Windows (CRLF); a "*" before the name marks binary mode in some tools
EXPECTED="$(awk -v f="$ASSET" '{ sub(/\r$/, ""); n = $2; sub(/^\*/, "", n); if (n == f) print tolower($1) }' "$TMP_DIR/SHA256SUMS.txt")"
ACTUAL="$($SHA256 "$TMP_DIR/$ASSET" | awk '{ print tolower($1) }')"
if [ -z "$EXPECTED" ] || [ "$EXPECTED" != "$ACTUAL" ]; then
  echo "Checksum mismatch for ${ASSET}: expected '${EXPECTED}', got '${ACTUAL}'. Nothing installed." >&2
  exit 1
fi

mkdir -p "$INSTALL_DIR"
mv "$TMP_DIR/$ASSET" "$BIN_PATH"
chmod +x "$BIN_PATH"

echo "Installed AgentBar to ${BIN_PATH}"
if ! echo ":$PATH:" | grep -q ":${INSTALL_DIR}:"; then
  echo "Add ${INSTALL_DIR} to your PATH:"
  echo "  export PATH=\"${INSTALL_DIR}:\$PATH\""
fi
echo "Run 'agentbar --probe' or 'agentbar' to start."
