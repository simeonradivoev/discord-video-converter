@echo off
rem Builds the app and Setup.exe (build.bat), then builds and runs the tests (.NET 8 SDK needed).
rem Needs ffmpeg for the encoding tests (they're skipped without it). Tests use their own temporary
rem settings folder and port, so your real settings and an open app aren't touched.
rem   run_tests.bat            all tests
rem   run_tests.bat Encoding   only tests whose name contains "Encoding"
setlocal
cd /d "%~dp0"
call "%~dp0build.bat" || goto :fail
dotnet build tests\Tests.csproj -nologo -v q -c Release || goto :fail
dotnet tests\bin\Release\net8.0\Tests.dll %*
set RC=%errorlevel%
rem no pause on CI servers (GitHub Actions sets CI=true)
if not defined CI ( echo. & pause )
exit /b %RC%
:fail
echo Build failed.
if not defined CI pause
exit /b 1
