# Discord Video Converter

A small Windows app that shrinks videos so they fit under Discord's upload limit (20 MB by default), with a preview, trimming and settings. It's a single native `.exe` that runs on the .NET Framework built into Windows, so the only other thing it needs is ffmpeg, and Setup installs that for you.

![Main window](docs/screenshot.png)

## Install

Download **DiscordVideoConverter-x.y.z-Setup.exe** from the [Releases](../../releases) page (or build it yourself, see below) and run it. It:

- installs **ffmpeg** automatically with `winget` if it isn't on your PC yet (or shows a download link if winget isn't available)
- installs the app for **your user only, no admin rights needed** (default `%LOCALAPPDATA%\Programs\Discord Video Converter`, changeable)
- lets you choose what to add to Windows:
  - **Start Menu** and **Desktop** shortcuts
  - **Send to → Discord Video Converter** (open in the app) and **Send to → Discord (quick convert)**
  - **Right-click a video → Discord Video Converter** with *Open in app (trim, preview)* and *Quick convert for Discord* (Windows 11: under *Show more options*, or Shift+right-click)
  - **Open with → Discord Video Converter** (your default video player isn't changed)
- registers in **Settings → Apps → Installed apps**, where you can uninstall it

Running Setup.exe again shows **Update** / **Uninstall**, remembers your choices and keeps your settings. Updating from the older Python version cleans up its leftover files.

If Windows shows "Windows protected your PC", click **More info → Run anyway**: the app isn't code-signed.

Requirements: Windows 10 or 11 (.NET Framework 4.5+ is built in) and ffmpeg (installed by Setup).

There's also a **portable** exe on the Releases page that runs without installing.

## Using it

**Open videos** any of these ways: *Add…* in the app, drag & drop files or whole folders onto the window, right-click → *Open in app*, *Open with*, or *Send to*. Selecting several videos in Explorer opens them all in **one** window (later launches hand their files to the window that's already open).

**Quick convert** (right-click or Send to) skips the window: a small progress box converts with your saved settings, copies the result to the clipboard and closes itself. Files that are already under the limit are passed through as-is.

In the main window:

- **Preview**: drag along the timeline to see any frame. **Preview output** encodes 4 seconds around the playhead with your real settings so you can judge the quality before converting. Double-click the preview or press Space to play (uses `ffplay` if available, otherwise your default player).
- **Trim**: drag the blue handles, press `I` / `O` at the playhead, or type times (`1:23.5`) into the boxes. A shorter clip gets more bitrate, so it looks better at the same size.
- **Convert** converts the selected video; **Convert all** does the whole list. The result is copied to the clipboard so you can paste it straight into Discord with Ctrl+V.

Keyboard: `←` / `→` seek 1 s (`Shift` for 0.1 s), `I` / `O` set start / end, `Space` play, `Delete` remove from list.

## Settings

| Setting | What it does |
|---|---|
| **Max size** | `< 10 MB`, `< 20 MB`, or **Custom** (any size in MB, decimals allowed, minimum 0.5). |
| **Codec** | **H.264 (MP4)**: fast, plays everywhere. **VP9 (WebM)**: noticeably sharper at the same size and still plays inline in Discord, but encodes several times slower. |
| **Resolution** | **Auto** picks the sharpest resolution that still looks clean at the available bitrate (VP9 can keep a higher one). Or force 1080p…360p / Original. Never upscales. |
| **Frame rate** | **Auto** drops 60 fps to 30 when space is tight; or force 60/30/24 / Original. |
| **Audio kbps** | 48–160 kbps (AAC for H.264, Opus for VP9), or None. Lowered automatically for very long clips. |
| **Encoder speed** | x264 preset (veryfast…slower). Slower = better quality per MB. For VP9, faster settings rarely save time on busy footage (they overshoot and need retries). |
| **File suffix** | Added to the output name (default `_discord`). |
| **Save to** | Output folder; empty = next to the original. |
| **Copy result to clipboard** / **Show in folder when done** | What happens after converting. |

The panel under the settings shows the clip length, format, output resolution, bitrates, target and the exact output file name before you convert.

**Output file names**: `<name><suffix>_<size>MB.<ext>`, next to the original, e.g. `clip_discord_20MB.mp4`, `clip_discord_10MB.mp4`, `clip_discord_8.5MB.webm`. The original is never overwritten. Converting the same video again at the same size replaces the earlier output.

## How it stays under the limit

1. The bitrate is calculated from the size limit and clip length, keeping a 3% safety margin plus room for the container.
2. Resolution and frame rate are lowered (in Auto) when the bitrate would be too low for them to look good.
3. It encodes in two passes (x264 or libvpx-vp9), which hits a target size far more accurately than one pass.
4. If the file still comes out too big, it re-encodes at a proportionally lower bitrate, and if lowering the bitrate stops helping (VP9 can bottom out on very busy footage) it drops to the next lower resolution.

## H.264 vs VP9 (tested)

Same size limit, 720p, measured with SSIM (1.0 = identical to the source):

| Clip | Bitrate | H.264 | VP9 |
|---|---|---|---|
| Busy, fast-moving (game-like) | 10 MB/min | 0.768 | **0.823** |
| Busy, fast-moving (game-like) | 20 MB/min | 0.808 | **0.876** |
| Heavy film grain | 10 MB/min | 0.809 | **0.816** |
| Heavy film grain | 20 MB/min | 0.812 | **0.821** |

On detailed footage VP9 at the 10 MB rate beats H.264 at the 20 MB rate; on grainy footage the difference is small (both remove the grain). VP9 took roughly 3–10× longer to encode.

**Discord playback**: H.264 MP4 and VP9 WebM both play inline. H.265/HEVC and AV1 uploads currently show as a download instead of a player, which is why they aren't offered. Hardware VP9 encoding exists only on Intel GPUs and would give up the quality advantage, so it isn't used.

## Files and logs

- Settings: `%APPDATA%\DiscordVideoConverter\settings.json` (same file the older Python version used, so settings carry over)
- Errors: `error.log` in the install folder
- Uninstall: Settings → Apps, or `Setup.exe` → Uninstall. Only the files Setup installed are removed; you can choose to delete your settings too.

## Troubleshooting

- **"ffmpeg wasn't found"**: run Setup.exe again (it installs ffmpeg), or click Yes in the message and pick the folder that contains `ffmpeg.exe`.
- **Right-click entry missing on Windows 11**: it's under *Show more options* (or Shift+right-click).
- **Something went wrong**: check `error.log` in the install folder.
- **"Windows protected your PC"**: the exes aren't code-signed; click **More info → Run anyway**.

## Building from source

Everything builds with the C# compiler that ships with Windows; no Visual Studio, SDK or NuGet packages.

```
build.bat        builds build\Discord Video Converter.exe and build\Setup.exe (with the app bundled inside)
run_tests.bat    builds everything, then runs the test suite
```

Build output goes to `build\` and isn't committed; release binaries are built by GitHub Actions.

The code is C# 5 against .NET Framework 4.5 (what Windows' built-in `csc.exe` supports). Project layout:

```
src/Core.cs        settings, ffprobe, size/bitrate planning, two-pass encoding, single-instance handoff
src/MainForm.cs    main window: file list, preview, trimming, settings, convert
src/QuickForm.cs   quick-convert progress window
src/Timeline.cs    seek bar with trim handles, and the dark theme
src/Program.cs     entry point: arguments, single instance, error logging
setup.cs           Setup.exe: ffmpeg install, files, shortcuts, Explorer menus, Apps & features, uninstall
tests/Tests.cs     test suite (self-contained runner, no framework)
tests/tools/       .NET API compatibility checker and install/uninstall harness used by the tests
tests/run_tests.sh the same test run on Linux with mono (used for development)
.github/workflows/ build + test on Windows, releases, commit-message check
version.txt        current version (managed by release-please)
build.bat, run_tests.bat, icon.ico, icon.png, docs/screenshot.png
```

### Tests

`run_tests.bat` (Windows) or `tests/run_tests.sh` (Linux + mono) runs ~60 tests: size presets and settings, bitrate/resolution planning, output names, number formatting on non-English Windows, real H.264 and VP9 encodes that must fit the limit, trimming, cancelling, the overshoot fallback, single-instance handoff, the UI (layout, presets, trimming, drag & drop, preview, converting), quick mode with several simultaneous launches, and Setup (builds with Windows' compiler, uses only .NET APIs that exist on Windows, install/update/uninstall). Every bug found so far has a regression test. Pass a name to run a subset, e.g. `run_tests.bat Encoding`. Tests use their own temporary settings folder and port, so they don't touch your settings or an open app.

## Versions and releases

Versions follow [Semantic Versioning](https://semver.org) and are worked out automatically from commit messages, which follow [Conventional Commits](https://www.conventionalcommits.org):

| Commit message | Meaning | Version change |
|---|---|---|
| `fix: keep audio in sync after trimming` | bug fix | patch: 2.0.0 → 2.0.1 |
| `feat: add a 50 MB preset` | new feature | minor: 2.0.0 → 2.1.0 |
| `feat!: drop Windows 7 support`, or a `BREAKING CHANGE:` footer | breaking change | major: 2.0.0 → 3.0.0 |
| `docs:`, `test:`, `refactor:`, `build:`, `ci:`, `chore:`, `perf:`, `style:` | other changes | no release on their own |

An optional scope is allowed: `fix(setup): ...`. Pull requests are checked for this format.

How a release happens (`.github/workflows/release.yml`):

1. Every push and pull request is built and tested on Windows (GitHub's `windows-latest`, with ffmpeg from Chocolatey). The build is attached to the run as an artifact.
2. On the default branch, [release-please](https://github.com/googleapis/release-please) keeps a **release PR** open with the next version number and the new `CHANGELOG.md` entries.
3. Merging that PR tags the version (`v2.1.0`), creates a GitHub Release with the changelog, and a Windows job builds and attaches `DiscordVideoConverter-<version>-Setup.exe` and `DiscordVideoConverter-<version>-portable.exe`.

`version.txt` and `CHANGELOG.md` are maintained by release-please; don't edit them by hand. One-time GitHub setting: **Settings → Actions → General → "Allow GitHub Actions to create and approve pull requests"** must be on for the release PR.
