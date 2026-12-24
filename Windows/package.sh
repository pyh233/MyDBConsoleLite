#!/bin/bash
# Usage: Windows/package.sh [x64|x86] after publishing the self-contained app.
set -eu
cd "$(dirname "$0")/.."
if [ -x .build/nsis-tools/bin/makensis ]; then
  export NSISDIR="$PWD/.build/nsis-tools/share/nsis"
  export PATH="$PWD/.build/nsis-tools/bin:$PATH"
fi
command -v makensis >/dev/null || { echo "Install NSIS 3 (brew install makensis)." >&2; exit 1; }

publish=.build/win-publish
if [[ "${1:-}" == x86 ]]; then publish="$publish-x86"; fi
python3 Shared/notices.py "$publish"
python3 Windows/package.py "$@"
