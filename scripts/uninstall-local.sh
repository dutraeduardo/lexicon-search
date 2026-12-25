#!/usr/bin/env bash
set -euo pipefail

# User-space uninstaller for lexicon-search CLI (no sudo required).

INSTALL_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/lexicon-search/cli"
WRAPPER_PATH="${HOME}/.local/bin/lexicon"

if [[ -e "${WRAPPER_PATH}" ]]; then
  rm -f "${WRAPPER_PATH}"
  echo "Removed ${WRAPPER_PATH}"
else
  echo "Not found (skipping): ${WRAPPER_PATH}"
fi

if [[ -d "${INSTALL_DIR}" ]]; then
  rm -rf "${INSTALL_DIR}"
  echo "Removed ${INSTALL_DIR}"
else
  echo "Not found (skipping): ${INSTALL_DIR}"
fi

# Clean empty parent directory if nothing else lives there.
PARENT_DIR="$(dirname "${INSTALL_DIR}")"
if [[ -d "${PARENT_DIR}" ]]; then
  rmdir "${PARENT_DIR}" 2>/dev/null || true
fi

echo "Uninstall complete."
