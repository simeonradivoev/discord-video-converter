# CLAUDE.md

Guidance for working on this repo. Read README.md for what the app does from a user's point of view.

## What this is

A Windows desktop app (WinForms, C#) that shrinks videos to fit Discord's upload limit using ffmpeg, plus a per-user installer (`Setup.exe`). The owner wants **minimal dependencies**: end users need nothing but Windows and ffmpeg (Setup installs ffmpeg via winget). No Python, no NuGet, no Visual Studio, no .NET SDK. The app was originally a Python/tkinter script and was rewritten in C# for that reason, so don't reintroduce Python or other runtimes.

## Hard constraints

- **C# 5 only.** Windows' built-in compiler (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`) is C# 5: no `$"..."` interpolation, `?.`, `nameof`, expression-bodied members, `out var`, auto-property initializers, tuples, `using static`, or pattern matching. Lambdas, LINQ, `async`/`Task` from .NET 4.5, optional/named args and object initializers are fine.
- **.NET Framework 4.5 API only.** Never call an API that doesn't exist in .NET Framework 4.5. When building on Linux, always compile against the reference assemblies (`-nostdlib -r:/usr/lib/mono/4.5-api/...`), never mono's own library: mono has newer overloads and the compiler silently binds to them. That's how `Setup.exe` once crashed on Windows with *Method not found: System.String.Split(Char, ...)* (and `TrimEnd(char)` would have been next). `BuildTests.AppAndSetupUseOnlyApisThatExistOnWindows` audits every reference in the built exes; keep it passing.
- **UTF-8 BOM** on any `.cs` file containing non-ASCII (✓ … · × → etc.). Without one, Windows' csc reads the file in the local code page and garbles the text. There's a test for this.
- **Invariant culture** for every number in file names, settings, ffmpeg arguments and displayed sizes (`Fmt.Inv`, `Fmt.Num`, `Fmt.Size`, `Fmt.TryParseNumber`). The owner's Windows is Bulgarian (comma decimal separator), so `8.5` must never become `8,5`. Parsing accepts both `,` and `.`.
- **Settings JSON keys** (`size_preset`, `custom_mb`, `codec`, `last_dir`, …) stay compatible with the Python version's `%APPDATA%\DiscordVideoConverter\settings.json`.
- **Keep Setup's ffmpeg search** (`Installer.FindFfmpeg` in setup.cs) in sync with the app's `Tools.Find` (src/Core.cs).

## Build and test

Windows:
```
build.bat        -> build\Discord Video Converter.exe + build\Setup.exe (app bundled as resource "app.exe", plus icon.ico, icon.png, README.md)
run_tests.bat    -> build.bat, then compiles tests/Tests.cs against the app exe and runs it (filter: run_tests.bat <name-part>)
```

Linux (how changes are developed and verified without Windows; needs `mono-devel`, `ffmpeg`, `xvfb`, `imagemagick` for screenshots):
```
tests/run_tests.sh [filter]   # builds exactly like build.bat (C# 5, 4.5 reference assemblies), runs tests under xvfb + mono
```
Build output goes to `build/` (git-ignored, along with `tests/bin/`). Never commit exes; GitHub Actions builds release binaries. Both build scripts generate `build/Version.cs` from `version.txt` (assembly version attributes + `BuildInfo.Version`), and it's compiled into both exes, so the code reads the version from `BuildInfo.Version` and never hard-codes it.

## Versioning, commits, releases

- **Commit messages must follow Conventional Commits** (`feat:`, `fix:`, `feat!:`/`BREAKING CHANGE:`, `perf:`, `refactor:`, `docs:`, `test:`, `build:`, `ci:`, `chore:`, `style:`, `revert:`, optional `(scope)`). `.github/workflows/commits.yml` rejects others on pull requests. Pick the type by its effect on users: `feat` bumps minor, `fix` bumps patch, `!` bumps major.
- **release-please** (`release-please-config.json`, `.release-please-manifest.json`, release type `simple`) owns `version.txt` and `CHANGELOG.md`. Don't edit them by hand; the manifest and `version.txt` must match (tested).
- `.github/workflows/release.yml`: test job on `windows-latest` (Chocolatey ffmpeg, `run_tests.bat` with `CI` set, so no `pause`), then release-please, then a publish job that builds the tagged version and uploads `DiscordVideoConverter-<v>-Setup.exe` and `-portable.exe` to the release.
- The repo started at 1.0.0 (the old Python script); the initial C# commit is `feat!:`, so the first release is 2.0.0.

To look at the UI on Linux: run the exe with `mono` under `xvfb-run` and screenshot with `import -window root`. Mono's WinForms rendering differs a little from Windows (e.g. checked toggle buttons, progress bar style), but layout problems show up.

Tests use env vars to isolate themselves: `DVC_CONFIG_DIR` (settings), `DVC_LOG_DIR` (error.log), `DVC_INSTANCE_PORT` (single-instance port). The app reads these too, so don't remove them. `Encoder.Runner` can be swapped to fake ffmpeg (see `OvershootFallbackTests`).

## Architecture

- `src/Core.cs`: `Settings` + `SettingsStore` (JSON via `JavaScriptSerializer`), `MediaInfo` (ffprobe JSON, rotation handling), `Planner.Compute` (bitrate budget, Auto resolution by bits per pixel: H.264 0.045, VP9 0.032; Auto fps; audio step-down), `Encoder` (two-pass x264/libvpx-vp9, progress from `-progress pipe:1`, retries with lower bitrate, then lower resolution; cancel kills ffmpeg and deletes the partial file), `Instance` (single instance over a localhost TCP port).
- `src/MainForm.cs`: UI. Controls are public so tests can drive them; `OpenDialog` can be replaced in tests. Preview frames come from ffmpeg as PNG on a worker thread with request coalescing. UI updates from threads go through `Ui()` (BeginInvoke).
- `src/QuickForm.cs`: quick convert; its file list can grow while it runs.
- `src/Program.cs`: args (`--quick`, files), `Instance.Claim`, `Serve` after the handle is created, logging of unhandled exceptions.
- `setup.cs`: installer and uninstaller (`Setup.exe /uninstall` is what Apps & features calls). Writes only to HKCU. Uninstall removes only files it installed, never the whole folder. It also deletes Python-version leftovers (`discord_video_converter.py`, `launcher.cfg`, `icon.png`, logs).

## Lessons learned (each has a regression test)

- **Drag & drop**: the Python version subclassed the window procedure via ctypes and called into Tk from inside it, which crashed. The C# app uses WinForms' own `AllowDrop`/`DragDrop` on every control, so keep it that way.
- **Single instance**: the side that closes a TCP connection first keeps the port in TIME_WAIT, and on Windows with `ExclusiveAddressUse` that blocks re-binding for minutes. So the server waits for the client to close first, and `Claim` retries both binding and connecting for ~3 s. Don't set `ReuseAddress`: mono maps it to `SO_REUSEPORT`, which lets several instances listen at once.
- **VP9 overshoot**: on very busy footage libvpx bottoms out at max quantizer and the file stays too big at any bitrate. `Encoder.Encode` steps down the resolution when the size shrinks by less than 7% between attempts.
- **Measuring quality**: WebM stores millisecond timestamps, so ffmpeg's `ssim`/`psnr` filters pair the wrong frames when comparing to a 30/60 fps source and report nonsense. Decode both sides to y4m with `-fps_mode passthrough` first, then compare.
- **Window height**: adding settings rows once pushed Convert off-screen. Convert/progress live in a bottom bar outside the settings panel, and the settings panel has `AutoScroll`. `UiTests.ConvertButtonsVisibleWithTallestSettings` checks this at the minimum window size.
- **Custom size minimum** is 0.5 MB (`Settings.Resolve` clamps it); tests that need a small limit must use ≥ 0.5.

## Working with the owner

- Windows user (Bulgarian locale), files live in `E:\Apps\discord-video-converter`. Solo game developer; prefers practical tools with few moving parts.
- Discord facts the design relies on: H.264 MP4 and VP9 WebM embed and play; HEVC and AV1 uploads don't (they show as downloads). The default limit is 20 MB, with a 10 MB preset.
- When adding a feature or fixing a bug, add a test in `tests/Tests.cs`, rebuild the exes, and run the full suite.
