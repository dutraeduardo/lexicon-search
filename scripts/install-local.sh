#!/usr/bin/env bash
set -euo pipefail

# User-space installer for lexicon-search CLI (no sudo required).
# Publishes Lexicon.Cli in Release mode to ~/.local/share/lexicon-search/cli/
# and installs an executable wrapper at ~/.local/bin/lexicon.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
INSTALL_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/lexicon-search/cli"
BIN_DIR="${HOME}/.local/bin"
WRAPPER_PATH="${BIN_DIR}/lexicon"

if [[ -z "${DOTNET_ROOT:-}" && -d "${HOME}/.dotnet" ]]; then
  export DOTNET_ROOT="${HOME}/.dotnet"
fi

if [[ -n "${DOTNET_ROOT:-}" && -d "${DOTNET_ROOT}" ]]; then
  export PATH="${DOTNET_ROOT}:${PATH}"
fi

if ! command -v dotnet >/dev/null 2>&1; then
  echo "Error: dotnet SDK not found on PATH or in ${HOME}/.dotnet." >&2
  exit 1
fi

echo "Publishing Lexicon.Cli (Release) -> ${INSTALL_DIR}"
mkdir -p "${INSTALL_DIR}" "${BIN_DIR}"

dotnet publish "${REPO_ROOT}/src/Lexicon.Cli/Lexicon.Cli.csproj" \
  --configuration Release \
  --no-self-contained \
  --output "${INSTALL_DIR}" \
  -p:UseAppHost=false

cat > "${WRAPPER_PATH}" <<EOF
#!/usr/bin/env bash
set -euo pipefail

if [[ -z "\${DOTNET_ROOT:-}" && -d "\${HOME}/.dotnet" ]]; then
  export DOTNET_ROOT="\${HOME}/.dotnet"
fi

if [[ -n "\${DOTNET_ROOT:-}" && -d "\${DOTNET_ROOT}" ]]; then
  export PATH="\${DOTNET_ROOT}:\${PATH}"
fi

exec dotnet "${INSTALL_DIR}/lexicon.dll" "\$@"
EOF

chmod +x "${WRAPPER_PATH}"

echo "Installed wrapper -> ${WRAPPER_PATH}"
echo "Verify with: lexicon --help"
case ":${PATH}:" in
  *":${BIN_DIR}:"*) ;;
  *) echo "Note: Add ${BIN_DIR} to your PATH to invoke 'lexicon' from any directory." ;;
esac
