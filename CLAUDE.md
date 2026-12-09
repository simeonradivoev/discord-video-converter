# CLAUDE.md

Guidance for working on this repo. Read README.md for what the app does from a user's point of view.

## What this is

A desktop app for Windows, Linux and macOS that shrinks videos to fit Discord's upload limit using ffmpeg. C# on .NET 8 with Avalonia 11 (code-only UI, no XAML), published as a self-contained single file per OS, so users install nothing but ffmpeg. Windows also gets a per-user installer (`Setup.exe`, which installs ffmpeg via winget). It started as a Python/tkinter script, became a WinForms app (C# 5, Windows' built-in csc), and was then ported to Avalonia for Linux/macOS. Don't reintroduce Python or other runtimes; keep dependencies to Avalonia (+ Avalonia.Headless for tests).

## Hard constraints

- **Setup.exe stays C# 5 / .NET Framework 4.5** (`setup.cs`, built by Windows' `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), so it runs on any Windows without downloads. In `setup.cs`: no `$"..."`, `?.`, `nameof`, expression-bodied members, `out var`, auto-property initializers, tuples, `using static`, pattern matching, and no API newer than .NET Framework 4.5. When building it with mono, compile against the reference assemblies (`-nostdlib -r:/usr/lib/mono/4.5-api/...`): mono's own library has newer overloads and the compiler silently binds to them (that's how Setup.exe once crashed with *Method not found: System.String.Split(Char, ...)*). `BuildTests.SetupUsesOnlyApisThatExistOnWindows` audits it.
- The app (`src/`) and tests are modern C# / .NET 8: anything goes, but keep `Nullable` and implicit usings off (as in `Directory.Build.props`).
- **UTF-8 BOM** on any `.cs` file containing non-ASCII (✓ … · × → etc.). Required for `setup.cs` (old csc reads BOM-less files in the local code page); kept for all sources so the rule is simple. There's a test.
- **Invariant culture** for every number in file names, settings, ffmpeg arguments and displayed sizes (`Fmt.Inv`, `Fmt.Num`, `Fmt.Size`, `Fmt.TryParseNumber`). The owner's Windows is Bulgarian (comma decimal separator), so `8.5` must never become `8,5`. Parsing accepts both `,` and `.`.
- **Settings JSON keys** (`size_preset`, `custom_mb`, `codec`, `last_dir`, …) stay compatible with the Python version's `%APPDATA%\DiscordVideoConverter\settings.json` (`SettingsFileTests`).
- **Keep Setup's ffmpeg search** (`Installer.FindFfmpeg` in setup.cs) in sync with the Windows part of `Tools.Find` (src/Core/Core.cs). On macOS/Linux `Tools.Find` also checks `/opt/homebrew/bin`, `/usr/local/bin`, `~/.local/bin` etc., because GUI apps there don't get the shell PATH.
- In a `Window` subclass, `Theme` means Avalonia's `StyledElement.Theme`: the app's theme helper class is therefore called `Skin`.

## Build and test

Needs the .NET 8 SDK (and ffmpeg for the encoding tests).
```
build.bat            Windows: dotnet publish (win-x64, single file) -> build\Discord Video Converter.exe; csc -> build\Setup.exe (app bundled as resource "app.exe", plus icon.ico, icon.png, README.md)
run_tests.bat        Windows: build.bat, then builds and runs tests (filter: run_tests.bat <name-part>)
./build.sh [rid]     Linux/macOS: build/publish/DiscordVideoConverter + build/DiscordVideoConverter-<v>-linux-x64.tar.gz or -osx-*.zip (.app, ad-hoc codesigned)
tests/run_tests.sh   Linux/macOS: build.sh, then the tests (under xvfb-run on Linux without a display)
dotnet tests/bin/Release/net8.0/Tests.dll [filter]   just the tests, once built
```
Build output goes to `build/`, `bin/`, `obj/` (git-ignored). Never commit binaries; GitHub Actions builds releases. The version comes from `version.txt` via `Directory.Build.props` (assembly versions; the code reads `BuildInfo.Version`); `build.bat` also generates `build/Version.cs` for setup.cs. Never hard-code the version.

UI tests run the real windows on Avalonia.Headless (Skia rendering, so preview frames decode) and pump the dispatcher with `Env.Pump`. To look at the UI: `dotnet tests/bin/Release/net8.0/Tests.dll --screenshot out.png [video] [--quick]` renders the window to a PNG, no display needed. `docs/screenshot.png` (shown in the README) is made this way (recipe in README → Tests); regenerate it when the main window's look changes. The only test that needs a display is `QuickModeTests.ThreeQuickConvertsAtOnceShareOneWindow` (starts the real published app three times).

Setup.exe tests: on Windows they compile setup.cs with csc; elsewhere they need mono's `mcs` + Mono.Cecil (`mono-devel`) and skip without it. `InstallUpdateUninstall` only runs under mono (it would touch the real registry on Windows).

The test harness may set `NoDefaultCurrentDirectoryInExePath`, so batch files call each other by full path (`call "%~dp0build.bat"`).

## Versioning, commits, releases

- **Commit messages must follow Conventional Commits** (`feat:`, `fix:`, `feat!:`/`BREAKING CHANGE:`, `perf:`, `refactor:`, `docs:`, `test:`, `build:`, `ci:`, `chore:`, `style:`, `revert:`, optional `(scope)`). `.github/workflows/commits.yml` rejects others on pull requests. Pick the type by its effect on users: `feat` bumps minor, `fix` bumps patch, `!` bumps major.
- **release-please** (`release-please-config.json`, `.release-please-manifest.json`, release type `simple`) owns `version.txt` and `CHANGELOG.md`. Don't edit them by hand; the manifest and `version.txt` must match (tested).
- `.github/workflows/release.yml`: test jobs on `windows-latest` (Chocolatey ffmpeg, `run_tests.bat` with `CI` set, so no `pause`), `ubuntu-latest` (apt ffmpeg, xvfb, mono-devel) and `macos-latest` (brew ffmpeg); then release-please; then publish jobs that upload `DiscordVideoConverter-<v>-Setup.exe`, `-portable.exe`, `-linux-x64.tar.gz`, `-osx-arm64.zip`, `-osx-x64.zip`.
- The repo started at 1.0.0 (the old Python script); the initial C# commit is `feat!:`, so the first release is 2.0.0.

Tests use env vars to isolate themselves: `DVC_CONFIG_DIR` (settings), `DVC_LOG_DIR` (error.log), `DVC_INSTANCE_PORT` (single-instance port). The app reads these too, so don't remove them. `Encoder.Runner` can be swapped to fake ffmpeg (see `OvershootFallbackTests`).

## Architecture

- `src/Core/Core.cs` (class library, no UI): `Settings` + `SettingsStore` (System.Text.Json via the `Json` helper: objects become `Dictionary<string, object>`, arrays `object[]`, numbers `double`), `MediaInfo` (ffprobe JSON, rotation handling), `Planner.Compute` (bitrate budget, Auto resolution by bits per pixel: H.264 0.045, VP9 0.032; Auto fps; audio step-down), `Encoder` (two-pass x264/libvpx-vp9, progress from `-progress pipe:1`, retries with lower bitrate, then lower resolution; cancel kills ffmpeg and deletes the partial file), `Instance` (single instance over a localhost TCP port), `Tools` (ffmpeg search, install hint per OS), `Proc` (process start with `ArgumentList`).
- `src/App/MainWindow.cs`: main window. Controls are public so tests can drive them; `OpenDialog` replaces the file picker in tests; `Browse()` finishes synchronously when it's set. Preview frames come from ffmpeg as PNG on a worker thread with request coalescing. UI updates from threads go through `Ui()` (posts to `Dispatcher.UIThread`). Avalonia has no message box: use `Dialogs.Show` (Skin.cs).
- `src/App/QuickWindow.cs`: quick convert; its file list can grow while it runs.
- `src/App/Timeline.cs`: custom-drawn seek bar with trim handles. `src/App/Skin.cs`: Discord-like colours over the Fluent dark theme (resource overrides), control factories, dialogs.
- `src/App/Platform.cs`: per-OS pieces. Clipboard files: Windows writes CF_HDROP itself (P/Invoke), macOS uses `osascript` (`POSIX file`), Linux sets `text/uri-list` + `x-special/gnome-copied-files` + text through Avalonia. Show in folder: `explorer /select` / `open -R` / D-Bus `FileManager1.ShowItems`, falling back to `xdg-open <dir>`.
- `src/App/Program.cs`: args (`--quick`, files), `Instance.Claim` before Avalonia starts, `Serve` once the window has opened, logging of unhandled exceptions, macOS Finder "Open With" via `IActivatableLifetime` file activation (macOS sends files as events, not arguments).
- `setup.cs`: Windows installer and uninstaller (`Setup.exe /uninstall` is what Apps & features calls). Writes only to HKCU. Uninstall removes only files it installed, never the whole folder. It also deletes Python-version leftovers (`discord_video_converter.py`, `launcher.cfg`, `icon.png`, logs).
- `packaging/linux/install.sh` / `uninstall.sh`: per-user install to `~/.local/opt/discord-video-converter`, `.desktop` files with video MIME types (main + `--quick %F`), Nautilus/Nemo scripts, Dolphin service menu (KF5 + KF6). LF line endings (tested). `packaging/macos/Info.plist`: bundle with `CFBundleDocumentTypes` for videos; `@VERSION@` is filled in by build.sh.

## Lessons learned (each has a regression test)

- **Drag & drop**: the Python version subclassed the window procedure via ctypes and called into Tk from inside it, which crashed. The app uses the toolkit's own drag & drop (Avalonia `DragDrop`, `AllowDrop` set on the window and inherited), and handles drops by posting to the dispatcher.
- **Single instance**: the side that closes a TCP connection first keeps the port in TIME_WAIT, and on Windows with `ExclusiveAddressUse` that blocks re-binding for minutes. So the server waits for the client to close first, and `Claim` retries both binding and connecting for ~3 s. Don't set `ReuseAddress`: on mono it became `SO_REUSEPORT`, which let several instances listen at once.
- **VP9 overshoot**: on very busy footage libvpx bottoms out at max quantizer and the file stays too big at any bitrate. `Encoder.Encode` steps down the resolution when the size shrinks by less than 7% between attempts.
- **Measuring quality**: WebM stores millisecond timestamps, so ffmpeg's `ssim`/`psnr` filters pair the wrong frames when comparing to a 30/60 fps source and report nonsense. Decode both sides to y4m with `-fps_mode passthrough` first, then compare.
- **Window height**: adding settings rows once pushed Convert off-screen. Convert/progress live in a bottom bar outside the settings panel, and the settings panel is a `ScrollViewer`. `UiTests.ConvertButtonsVisibleWithTallestSettings` checks this at the minimum window size.
- **Custom size minimum** is 0.5 MB (`Settings.Resolve` clamps it); tests that need a small limit must use ≥ 0.5.
- **Avalonia drag & drop tests**: `IStorageItem` can't be implemented by user code, so tests drop paths via the legacy `DataFormats.FileNames`; `Platform.DroppedPaths` reads both.

## Working with the owner

- Windows user (Bulgarian locale), files live in `E:\Apps\discord-video-converter`. Solo game developer; prefers practical tools with few moving parts.
- Discord facts the design relies on: H.264 MP4 and VP9 WebM embed and play; HEVC and AV1 uploads don't (they show as downloads). The default limit is 20 MB, with a 10 MB preset.
- Accepted trade-offs of the cross-platform version: downloads are ~45 MB each (self-contained .NET + Avalonia), building needs the .NET 8 SDK, macOS builds aren't notarized (right-click → Open the first time).
- When adding a feature or fixing a bug, add a test in `tests/Tests.cs`, rebuild, and run the full suite.
