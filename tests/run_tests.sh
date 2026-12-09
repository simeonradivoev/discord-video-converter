#!/usr/bin/env bash
# Linux/mono version of run_tests.bat (used to develop and check this project without Windows).
# Builds exactly like build.bat (C# 5 against the .NET Framework 4.5 reference assemblies) into build/.
#   tests/run_tests.sh [name-filter]
# Needs: mono-devel (mcs, mono, Mono.Cecil), ffmpeg, and a display (runs itself under xvfb-run if needed).
set -euo pipefail
cd "$(dirname "$0")/.."
if [ -z "${DISPLAY:-}" ] && command -v xvfb-run >/dev/null; then
  exec xvfb-run -a -s "-screen 0 1920x1080x24" "$0" "$@"
fi
VERSION=$(tr -d ' \r\n' < version.txt)
mkdir -p build tests/bin
cat > build/Version.cs <<EOF
// Generated from version.txt - do not edit
[assembly: System.Reflection.AssemblyVersion("$VERSION.0")]
[assembly: System.Reflection.AssemblyFileVersion("$VERSION.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$VERSION")]
static class BuildInfo { public const string Version = "$VERSION"; }
EOF
API=/usr/lib/mono/4.5-api
REFS="-nostdlib -r:$API/mscorlib.dll -r:$API/System.dll -r:$API/System.Core.dll -r:$API/System.Drawing.dll -r:$API/System.Windows.Forms.dll -r:$API/System.Web.Extensions.dll"
mcs -langversion:5 $REFS -target:winexe -optimize+ -win32icon:icon.ico "-out:build/Discord Video Converter.exe" src/*.cs build/Version.cs
mcs -langversion:5 $REFS -target:winexe -optimize+ -win32icon:icon.ico -out:build/Setup.exe \
  "-resource:build/Discord Video Converter.exe,app.exe" -resource:icon.ico,icon.ico -resource:icon.png,icon.png -resource:README.md,README.md \
  setup.cs build/Version.cs
cp "build/Discord Video Converter.exe" tests/bin/
mcs -langversion:5 $REFS -debug -target:exe -out:tests/bin/Tests.exe "-r:tests/bin/Discord Video Converter.exe" tests/Tests.cs
mono --debug tests/bin/Tests.exe "$@"
