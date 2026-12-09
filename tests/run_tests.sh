#!/usr/bin/env bash
# Linux / macOS version of run_tests.bat: builds the app (build.sh), then builds and runs the tests.
#   tests/run_tests.sh [name-filter]
# Needs: .NET 8 SDK and ffmpeg (encoding tests are skipped without it). UI tests run on Avalonia's headless
# platform; the quick-convert test starts the real app, so on Linux it runs under xvfb-run when there's no display.
# Setup.exe (the Windows installer) tests need mono's mcs + Mono.Cecil (mono-devel) and are skipped without them.
set -euo pipefail
cd "$(dirname "$0")/.."
if [ "$(uname -s)" = Linux ] && [ -z "${DISPLAY:-}" ] && command -v xvfb-run >/dev/null; then
  exec xvfb-run -a -s "-screen 0 1920x1080x24" "$0" "$@"
fi
./build.sh
dotnet build tests/Tests.csproj -nologo -v q -c Release
dotnet tests/bin/Release/net8.0/Tests.dll "$@"
