<div align="center">

<img src="src/FluentYTDL.Frontend/src/assets/logo.png" width="112" alt="FluentYTDL icon">

# FluentYTDL

**A polished, easy-to-use video downloader for Windows**

Works with YouTube and X, powered by yt-dlp, with Fluent and Liquid Glass skins you can switch at any time

[简体中文](README.md) · **English**

[![Latest release](https://img.shields.io/github/v/release/SakuraForgot/FluentYTDL-Net-?include_prereleases&style=flat-square&label=release&color=0078D4)](https://github.com/SakuraForgot/FluentYTDL-Net-/releases)
[![Checks](https://img.shields.io/github/actions/workflow/status/SakuraForgot/FluentYTDL-Net-/checks.yml?branch=main&style=flat-square&label=checks)](https://github.com/SakuraForgot/FluentYTDL-Net-/actions/workflows/checks.yml)
[![GPL-3.0 license](https://img.shields.io/badge/license-GPL--3.0-2563EB?style=flat-square)](LICENSE)
![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![React 19](https://img.shields.io/badge/React-19-149ECA?style=flat-square&logo=react&logoColor=white)

[Install](#install) · [Features](#features) · [Screenshots](#screenshots) · [Development](#development) · [Architecture](#architecture)

<img src=".github/images/workbench-glass.en.webp" width="860" alt="The Download page in the Liquid Glass skin, choosing a quality for a 4K HDR video">

</div>

## Install

> [!NOTE]
> Version 4.0 is currently a public preview. Please report problems in [Issues](https://github.com/SakuraForgot/FluentYTDL-Net-/issues).

1. Open [Releases](https://github.com/SakuraForgot/FluentYTDL-Net-/releases) and download the file whose name ends in `-win-x64-full.zip`.
2. Extract it to a folder you can write to, not `C:\Program Files`.
3. Run `FluentYTDL.exe`. The components it needs are included.

64-bit Windows 10 and 11 are supported. The app is not code-signed, so Windows may warn about an unknown publisher on first launch. Once you have confirmed that the file came from this repository's Releases page, choose "More info", then "Run anyway".

**Moving from 3.x**: 3.x cannot upgrade to 4.0 automatically. Extract the new version to a new folder, then import your settings and download history under **Settings → Components & updates → Import legacy data**.

## Features

| Feature | Details |
|---|---|
| 🔗 **Paste and download** | YouTube videos, playlists and channels, plus X posts; paste several links at once, or turn on automatic download after pasting |
| 🎞️ **Pick your quality** | Choose by resolution in Standard mode, or pick exact video and audio streams in Pro mode, including HDR and multiple audio tracks |
| 🎧 **Take only what you need** | Download just the audio, subtitles, thumbnail or silent video; convert audio to MP3, M4A, Opus, FLAC or WAV |
| 💬 **Subtitles and dubs** | Manual, auto-generated and auto-translated subtitles, embedded or saved separately; prefer original or dubbed audio by language order |
| 🗂️ **Presets** | Save several sets of download settings and switch between them; back up and restore your settings |
| 📋 **Batch downloads** | Every video in a list is its own task, and videos you already have can be skipped; pause, resume, automatic retry and batch actions |
| 🔀 **Guest or account** | Download without signing in; if one way fails, the app can switch to the other automatically |
| 🏷️ **Metadata** | Writes the title, author, date, chapters and cover; descriptions and similar details can be turned off separately |
| 🔍 **Media inspection** | See a local file's codecs, audio tracks, subtitles and cover, and check that it is intact |
| 🔄 **In-app updates** | Update the app and components such as yt-dlp and FFmpeg from within the app; a failed app update restores the previous version |
| 🔒 **Your data stays local** | Settings, history and logs live in the `data\` folder next to the app; sign-in data is encrypted with Windows DPAPI |

Recording ongoing live streams is not supported yet. See the [changelog](CHANGELOG.md) (Chinese) for what changed in each version.

## Screenshots

Both skins support light, dark and system themes. The interface is available in Simplified Chinese and English.

<table>
<tr>
<th width="50%">Fluent (default)</th>
<th width="50%">Liquid Glass</th>
</tr>
<tr>
<td><img src=".github/images/workbench-fluent.en.webp" alt="Fluent skin, light theme, Download page"></td>
<td><img src=".github/images/workbench-glass.en.webp" alt="Liquid Glass skin, dark theme, Download page"></td>
</tr>
<tr>
<td><img src=".github/images/tasks-fluent.en.webp" alt="Fluent skin, dark theme, Tasks page"></td>
<td><img src=".github/images/tasks-glass.en.webp" alt="Liquid Glass skin, light theme, Tasks page"></td>
</tr>
</table>

<sub>Screenshots use built-in sample data.</sub>

## Development

### Run from source

You need Windows, [.NET SDK 11](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org/) 22.12 or later. Double-click `run-dev.cmd`, or run it in a terminal:

```powershell
.\run-dev.cmd
```

The first run installs the frontend packages and downloads yt-dlp, FFmpeg and the other components. If the app is already running, it is rebuilt and restarted when the code has changed; otherwise the existing window is brought up.

| Option | What it does |
|---|---|
| `-Hmr` | Enable frontend hot reload; closes a running development instance first |
| `-Fast` | Skip the build when output already exists |
| `-Restart` | Close the running development instance and start again |
| `-CleanData` | Clear the development sandbox data, then launch |
| `-ResetTools` | Sync the external components again |
| `-SelfCheck` | Only run the headless self-check |

While the app is running, `-CleanData` and `-ResetTools` must be combined with `-Restart`.

### Scripts

The scripts live in `scripts\`. PowerShell 7 is recommended, for example:

```powershell
pwsh -ExecutionPolicy Bypass -File .\scripts\run-tests.ps1
```

| Script | What it does |
|---|---|
| `run-tests.ps1` | Run all .NET tests, the frontend type check and the static checks |
| `gen-contracts.ps1` | Generate the frontend's TypeScript types and a JSON Schema from the C# contracts |
| `get-tools.ps1` | Download the bundled components to `out\bundled-tools\`; `-Update` first moves the list to the newest versions |
| `pack-portable.ps1` | Build and pack into `out\release\`: full package, update package, checksums and update manifest |
| `test-package.ps1` | Extract the full package and start it once to confirm it works |
| `test-update.ps1` | Rehearse app updates, including interrupted and broken ones; repeatedly opens the app window |

The release steps are described in [App updates and distribution](docs/规划/应用更新与分发.md#怎么发布) (Chinese).

### Contributing

Bug reports, translations and code are welcome. Please read the [contributing guide](CONTRIBUTING.md), [code of conduct](CODE_OF_CONDUCT.md) and [security policy](SECURITY.md) first.

- Run `run-tests.ps1` before you commit; everything must pass.
- Run `gen-contracts.ps1` after changing a contract. Do not edit `generated.ts` by hand.
- Read the [host window chrome constraints](docs/正式/host-window-chrome.md) (Chinese) before changing the window frame.
- If you use an AI coding agent, have it read [AGENTS.md](AGENTS.md) (Chinese) first.

## Architecture

The business rules live in the C# core library; the interface only shows state and collects choices. Both sides share one set of contracts, defined in C#.

```mermaid
flowchart LR
    UI["React 19 frontend<br/>Fluent / Liquid Glass"]
    Host["WinForms host<br/>WebView2 + Mica window"]
    Core["Core library<br/>extract · plan · download"]
    Tools["External components<br/>yt-dlp · FFmpeg · Deno"]
    Data[("Local data folder<br/>SQLite · settings · logs")]

    UI <-->|IPC| Host
    Host --> Core
    Core --> Tools
    Core --> Data
```

| Directory | Contents |
|---|---|
| `src/FluentYTDL.Contracts/` | Single source of truth for cross-language types (settings, tasks, IPC), and code generation |
| `src/FluentYTDL.Core/` | UI-independent core: link recognition, extraction, download planning, post-processing, accounts and updates |
| `src/FluentYTDL.Host/` | WinForms desktop host: window frame, WebView2, sign-in window |
| `src/FluentYTDL.Frontend/` | React + TypeScript + Tailwind CSS + Zustand frontend; `src/components/liquid-glass/` is upstream code (4.0.3), do not modify it |
| `src/FluentYTDL.Updater/` | Standalone updater: replaces the program files and restores the previous version if the new one is not ready within 90 seconds |
| `src/FluentYTDL.ToolBundler/` | Used only for packaging: downloads and verifies the component versions pinned in `scripts/bundled-tools.json` |
| `tests/` | xUnit tests, a test launcher and anonymized regression samples |
| `scripts/` | Development, test, contract generation and release scripts |
| `docs/` | Project documents (Chinese), see the [index](docs/README.md) |
| `out/` | All build, sandbox, test and release output (ignored by Git) |

> [!IMPORTANT]
> Build and test output may only go to `out/`. Do not leave `bin/`, `obj/` or test reports under `src/` or `tests/`.

See the [architecture document](docs/正式/架构.md) (Chinese) for the detailed design.

## Acknowledgements

- [yt-dlp](https://github.com/yt-dlp/yt-dlp): media extraction and downloading
- [FFmpeg](https://ffmpeg.org/): audio and video processing
- [Deno](https://deno.com/): JavaScript runtime
- [AtomicParsley](https://github.com/wez/atomicparsley): MP4 tag and cover writing
- [bgutil-ytdlp-pot-provider](https://github.com/Brainicism/bgutil-ytdlp-pot-provider): YouTube verification component
- [liquid-glass](https://github.com/bilalgursen/liquid-glass): Liquid Glass components

## License

The source code is licensed under [GPL-3.0](LICENSE). The [trademark policy](TRADEMARK.md) protects the project's identity without reducing the rights granted by the GPL; the [academic integrity notice](ACADEMIC_HONESTY.md) explains attribution expectations and adds no license restrictions. Third-party licenses are listed in [licenses/](licenses/README.md).

Only download content you have the right to save, and follow your local laws and each platform's terms of service. This project is not affiliated with YouTube, X or their parent companies.
