@echo off
rem Builds the app, Setup.exe and the tests with the C# compiler built into Windows, then runs the tests.
rem Needs ffmpeg for the encoding tests (they're skipped without it). Tests use their own temporary
rem settings folder and port, so your real settings and an open app aren't touched.
rem   run_tests.bat            all tests
rem   run_tests.bat Encoding   only tests whose name contains "Encoding"
setlocal
cd /d "%~dp0"
call build.bat || goto :fail
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist tests\bin mkdir tests\bin
copy /y "build\Discord Video Converter.exe" tests\bin\ >nul
"%CSC%" /nologo /target:exe /out:tests\bin\Tests.exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll ^
    /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll "/r:tests\bin\Discord Video Converter.exe" tests\Tests.cs || goto :fail
tests\bin\Tests.exe %*
set RC=%errorlevel%
rem no pause on CI servers (GitHub Actions sets CI=true)
if not defined CI ( echo. & pause )
exit /b %RC%
:fail
echo Build failed.
if not defined CI pause
exit /b 1
