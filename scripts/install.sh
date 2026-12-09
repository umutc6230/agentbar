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
  URL="https://github.com/${REPO}/releases/latest/download/${ASSET}"
else
  URL="https://github.com/${REPO}/releases/download/${VERSION}/${ASSET}"
fi

mkdir -p "$INSTALL_DIR"
echo "Downloading ${ASSET} from ${URL}..."
curl -fSL "$URL" -o "$BIN_PATH"
chmod +x "$BIN_PATH"

echo "Installed AgentBar to ${BIN_PATH}"
if ! echo ":$PATH:" | grep -q ":${INSTALL_DIR}:"; then
  echo "Add ${INSTALL_DIR} to your PATH:"
  echo "  export PATH=\"${INSTALL_DIR}:\$PATH\""
fi
echo "Run 'agentbar --probe' or 'agentbar' to start."
