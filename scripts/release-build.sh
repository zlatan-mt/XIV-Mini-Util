#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT_DIR/projects/XIV-Mini-Util/XivMiniUtil.csproj"
RELEASE_ROOT="$ROOT_DIR/projects/XIV-Mini-Util/bin/Release"
DOTNET_BIN="${DOTNET_BIN:-dotnet}"

is_api15_hooks() {
  [[ -f "$1/Dalamud.dll" && -f "$1/Lumina.Excel.dll" && -f "$1/Dalamud.deps.json" ]] &&
    grep -Eq '"Dalamud/15\.[0-9][^"]*"[[:space:]]*:' "$1/Dalamud.deps.json"
}

if [[ -n "${DALAMUD_HOME:-}" ]]; then
  if ! is_api15_hooks "$DALAMUD_HOME"; then
    echo "DALAMUD_HOME does not contain Dalamud API 15: $DALAMUD_HOME" >&2
    exit 1
  fi
else
  # Default assumes WSL with the Windows user profile mounted under /mnt/c.
  HOOKS_ROOT="${DALAMUD_HOOKS_ROOT:-/mnt/c/Users/${WIN_USER:-$USER}/AppData/Roaming/XIVLauncher/addon/Hooks}"
  DALAMUD_HOME=""
  for candidate in "$HOOKS_ROOT"/*; do
    if is_api15_hooks "$candidate" && [[ -z "$DALAMUD_HOME" || "$candidate" -nt "$DALAMUD_HOME" ]]; then
      DALAMUD_HOME="$candidate"
    fi
  done
  if [[ -z "$DALAMUD_HOME" ]]; then
    echo "No Dalamud API 15 hooks found under: $HOOKS_ROOT" >&2
    echo "Set DALAMUD_HOME or DALAMUD_HOOKS_ROOT to the correct path." >&2
    exit 1
  fi
fi

stage="$(mktemp -d "${TMPDIR:-/tmp}/xmu-release.XXXXXXXX")"
trap 'rm -rf -- "$stage"' EXIT

echo "Using hooks: $DALAMUD_HOME"
DALAMUD_HOME="$DALAMUD_HOME" DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  "$DOTNET_BIN" build "$PROJECT" -c Release -o "$stage" -p:DevPluginOutputDir=

manifest="$stage/XivMiniUtil.json"
package="$stage/XivMiniUtil/latest.zip"
for artifact in "$manifest" "$package"; do
  if [[ ! -f "$artifact" ]]; then
    echo "Release artifact was not generated: $artifact" >&2
    exit 1
  fi
done

mkdir -p "$RELEASE_ROOT/XivMiniUtil"
cp "$manifest" "$RELEASE_ROOT/XivMiniUtil.json"
cp "$package" "$RELEASE_ROOT/XivMiniUtil/latest.zip"
cp "$package" "$ROOT_DIR/XivMiniUtil.zip"
echo "Created: $ROOT_DIR/XivMiniUtil.zip"
