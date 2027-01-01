<p align="center"><img src="Resources/Brand/NashiIcon.png" width="128" alt="Nashi"></p>
<h1 align="center">Nashi</h1>
<p align="center">Local file conversion, editing, and drag-and-wheel tools for macOS and Windows.</p>
<p align="center">
  <a href="https://github.com/orkunisitmak/nashi-app/releases/latest">Latest release</a> ·
  <a href="https://orkunisitmak.github.io/nashi-app/#playground">Browser playground</a> ·
  <a href="https://orkunisitmak.github.io/nashi-app/">Full guide</a> ·
  <a href="README.tr.md">Türkçe</a> ·
  <a href="SECURITY.md">Security</a>
</p>

Nashi is an open-source desktop app for converting and editing local files through drag-and-wheel menus, keyboard shortcuts, and a Home/Library workspace. It covers **46 input formats**, **300 conversion routes**, **27 tools**, and **6 file actions**, plus public web-media downloads, live progress, and signed automatic updates.

You can try all 27 tools in the [interactive browser playground](https://orkunisitmak.github.io/nashi-app/#playground) without installing anything (supported image, PDF, and audio exports are real; desktop-only operations are labeled previews).

Nashi is independently developed and inspired by [Tangerine](https://tangerineformac.com/)'s drag-and-wheel interaction. It is not affiliated with Tangerine or LEAP STUDIO and contains no proprietary reference-app binaries or artwork.

## Demo

[![Nashi real screen recording: Finder drag, conversion wheel, crop and video trim](docs/assets/showcase/nashi-demo.gif?v=50e9219b2083)](https://orkunisitmak.github.io/nashi-app/#demo)

**[Watch the 95-second screen recording](https://orkunisitmak.github.io/nashi-app/#demo)** · **[Türkçe demo](https://orkunisitmak.github.io/nashi-app/tr/#demo)** · [MP4](https://orkunisitmak.github.io/nashi-app/assets/showcase/nashi-demo.mp4?v=50e9219b2083)

Recorded on macOS 0.7.3: dragging files in Finder, converting to JPG from the wheel, cropping an image, and trimming a video with In/Out handles. Pauses and longer previews are shortened; retained actions play at normal speed. English and Turkish captions are available in the video player.

| macOS · Home | macOS · Crop image |
| :---: | :---: |
| [![Nashi Mac Home with file selection and quick actions](docs/assets/showcase/mac-home.png)](docs/assets/showcase/mac-home.png) | [![Nashi Mac crop editor with a square selection and aspect ratio controls](docs/assets/showcase/mac-crop.png)](docs/assets/showcase/mac-crop.png) |
| **macOS · Video trim** | **Windows · 0.7.5** |
| [![Nashi video trim editor with In and Out handles and a selected range](docs/assets/showcase/mac-trim.png)](docs/assets/showcase/mac-trim.png) | [![Nashi native Windows 0.7.5 Home in the dark theme](docs/assets/showcase/windows-home-preview.png)](docs/assets/showcase/windows-home-preview.png) |

The Windows screenshot is a native UI test capture from the released 0.7.5 code, verified in [PR #1](https://github.com/orkunisitmak/nashi-app/pull/1). Demo files contain only Nashi's own artwork; no personal files or account details appear in any capture.

## Features

macOS and Windows share the same 46-format, 27-tool catalog defined in [FeatureCatalog.json](Resources/FeatureCatalog.json).

- **Images** (`JPG`, `PNG`, `WebP`, `HEIC`, `TIFF`, `AVIF`, `BMP`; `SVG` as input only) — Convert between image formats and to PDF. Tools for `JPG`, `PNG`, `WebP`, `HEIC`, and `TIFF`: Compress, Metadata, Edit Photo, Annotate Photo, Add BG, Crop Image, and Redact Photo, plus Create PDF and Create Collage for several files (these two also accept `SVG`). Read QR Codes works with every image format.
- **Video** (`MP4`, `MOV`, `MKV`, `WebM`, `AVI`, `WMV`, `GIF`) — Convert between these formats, and extract audio from any of them except `GIF` (`MP3`, `M4A`, `WAV`, `FLAC`, `OGG`). Tools for `MP4`, `MOV`, and `MKV`: Compress, Metadata, Remove Audio, Trim Video, Crop Video, Change Video Speed, Video Snapshots, Split Video, Redact Video, and Join Videos (multiple files). `GIF` supports metadata removal and QR reading.
- **Audio** (`MP3`, `M4A`, `WAV`, `FLAC`, `OGG`, `OPUS`, `AIFF`, `WMA`) — Convert between all 8 audio formats. Tools for `MP3`, `M4A`, `WAV`, and `FLAC`: Compress, Metadata, Normalize Volume, Audio Visualizer, Trim Audio, Convert Audio Channels, and Bleep Audio.
- **PDF and documents** (`PDF`, `DOCX`, `Pages`, `PPT`, `PPTX`, `TXT`, `MD`, `RTF`, `RTFD`, `textClipping`, `HTML`, `EPUB`) — Convert `PDF` to `DOCX`, `Pages`, `PPTX`, `XLSX`, `JPG`, `PNG`, `EPUB`, `TXT`, or `MD`. Convert text documents and `EPUB` to `PDF`, `DOCX`, `Pages`, and other text formats, slides to `PDF`, `JPG`, or `PNG`, and `HTML` to `PDF`. PDF tools: Compress, Metadata, Split PDF, Organize PDF, Merge PDFs, and Read QR Codes.
- **Spreadsheets** (`XLSX`, `ODS`, `CSV`, `TSV`; `XLS` as input only) — Convert between spreadsheet formats and to PDF.
- **Archives and subtitles** (`ZIP`, `TAR`, `GZIP`; `RAR` as input only; `SRT`, `VTT`) — Convert between archive formats, Extract Archive, convert between `SRT` and `VTT`, and export either one to `TXT`.
- **Desktop workflows and web downloads** — Drag-and-wheel menus for conversions, tools, and 6 file actions (Share / Windows Share, Float shelf, Copy, Move, Copy Path, Terminal); copied-link public web-media downloads; 8-layout window-arrangement wheel; Home and Library history (last 50 exports and clipboard imports); System, Light, and Dark appearance.

## Download and first launch

- **macOS (Apple Silicon, macOS 13+):** Download [Nashi-macOS-arm64.zip](https://github.com/orkunisitmak/nashi-app/releases/latest/download/Nashi-macOS-arm64.zip), extract it, move `Nashi.app` to `Applications`, and open it.
- **Windows (x64):** Download [Nashi-Windows-x64.zip](https://github.com/orkunisitmak/nashi-app/releases/latest/download/Nashi-Windows-x64.zip), extract the entire archive into its own writable folder, and run `Nashi.exe`. It is self-contained (.NET 10 / WPF), so no separate .NET install is required. Keep the portable folder together so updates can replace the app safely; Library and preferences live in `%LOCALAPPDATA%\Nashi`. See [Windows features and platform differences](windows/README.md) and [desktop parity details](docs/DESKTOP-PARITY.md).

### First-launch security notice

These first public builds do not have Apple notarization or Windows Authenticode publisher signing. Your operating system may require first-launch approval (see [Apple's guidance](https://support.apple.com/en-us/102445)). Nashi does not disable system security settings or request administrator access. Official release assets include SHA-256 checksums; a CI build artifact alone is not an official signed update.

### Optional runtime tools

Core native image and PDF tools (and ZIP on Windows) work immediately. On first launch, **Finish setup → Download missing tools** downloads the Media group (`FFmpeg`/`ffprobe`, `yt-dlp`, `Deno`) and the Office group (`LibreOffice`) in sequence directly from upstream, verifying pinned SHA-256 hashes before installing.

- Existing tools are preserved; cancelled or failed downloads can be retried for only the missing group.
- **Tools ready** appears only when both groups are available.
- Exact versions, upstream URLs, SHA-256 hashes, and licenses are listed in [docs/dependencies.md](docs/dependencies.md).

On macOS, Nashi also detects manually installed tools in standard locations — including Homebrew (`/opt/homebrew/bin`, `/opt/homebrew/opt/ffmpeg-full/bin`), `/usr/local/bin`, MacPorts (`/opt/local/bin`), `/Applications/LibreOffice.app`, and user-installed Deno (`~/.deno/bin/deno`) — without requiring symbolic links.

## Shortcuts

| Action | macOS | Windows |
| --- | --- | --- |
| Drag wheel: convert / tools / file actions | `Shift` / `Command` / `Control` | `Shift` / `Ctrl` / `Alt` |
| Download copied public link | `Control+Shift+D` | `Ctrl+Shift+D` |
| Choose files | `Command+O` | `Ctrl+O` |
| Paste files, folders, text, images, or links | `Command+V` | `Ctrl+V` |
| Open wheel for selected files | `Return` or `Command+Return` | `Enter`, `Ctrl+Enter`, or `Ctrl+Space` |
| Switch Home / Library | `Command+1` / `Command+2` | `Ctrl+1` / `Ctrl+2` |
| Search Library | `Command+F` | `Ctrl+F` |
| Library item: navigate / preview / reuse | `Up`/`Down`, `Space`, `Return` | `Up`/`Down`, `Space`, `Enter` |
| Remove selected files from Home list (originals kept) | — | `Delete` |
| Arrange a dragged window (8 layouts) | `Shift` or `Command` while dragging | `Shift` or `Alt` while dragging |
| Settings / Check for updates | `Command+,` / `Command+U` | `Ctrl+,` / `Ctrl+U` |
| Media editor: play/pause / play selected range | `Space` / `Shift+Space` | `Space` / `Shift+Space` |
| Media editor: seek 1 s / frame step (0.1 s audio) | `Left`/`Right` / `Shift+Left`/`Right` | `Left`/`Right` / `Shift+Left`/`Right` |
| Media editor: mark In / Out range | `I` / `O` | `I` / `O` |
| Crop editor: select, lock aspect ratio, save | Drag, `Shift`, `Return` | Drag, `Shift`, `Enter` |

Drag modifiers are customizable in Settings. Standard editing and paste shortcuts inside text fields are preserved. On Windows, global drag wheels and `Ctrl+Shift+D` pause while a fullscreen game or video is in front, or while an excluded executable listed in Settings → General is active.

See the complete [macOS shortcut sheet](https://orkunisitmak.github.io/nashi-app/#shortcuts), [Türkçe kısayollar](https://orkunisitmak.github.io/nashi-app/tr/#shortcuts), [Windows guide](windows/README.md), and [cross-platform shortcut map](docs/DESKTOP-PARITY.md).

## Command line (`nashi-cli`)

`nashi-cli` is a standalone executable in the Swift package. It builds and runs on macOS only, because the shared engine uses AppKit. Build it with `swift build --product nashi-cli` (output: `.build/debug/nashi-cli`). Run `scripts/setup-exiftool.sh` once first: image metadata tools, and image conversions that keep metadata, need ExifTool.

Available subcommands: `convert`, `tool`, `inspect`, `hash`, `catalog`, `capabilities`, and `dependencies`.

Check conversion targets and tools for a format without reading any files from disk (`--multiple` reports multi-file selection tools; `catalog` dumps the full matrix):

```sh
.build/debug/nashi-cli capabilities .JPEG
.build/debug/nashi-cli capabilities png --multiple
```

Convert a file or run a tool with JSON options (`--json` prints output paths as a JSON array):

```sh
.build/debug/nashi-cli convert jpg photo.png --options '{"outputDirectory":"./out","quality":0.85}' --json
.build/debug/nashi-cli tool removeMetadata photo.jpg --options '{"outputDirectory":"./out","imageMetadata":{"removeAll":true}}'
```

Inspect media/image/PDF properties, verify checksum files, or check which external tools are detected:

```sh
.build/debug/nashi-cli inspect clip.mp4
.build/debug/nashi-cli hash --verify SHA256SUMS
.build/debug/nashi-cli dependencies
```

## Build

### macOS

Requires Apple Silicon, macOS 13+, and Xcode / Swift 6.

```sh
scripts/setup-exiftool.sh
swift build --product Nashi
swift build --product nashi-cli
scripts/build-app.sh release
```

`scripts/build-app.sh release` writes the public app bundle to `build/Nashi.app`. Large media and Office runtimes are not bundled; they install through the app's setup screen. Source builds use an ad-hoc signature unless you supply your own ignored signing profile (`Configuration/Signing.plist`). Signing private keys are never distributed.

### Windows

Requires the .NET 10 SDK.

```sh
dotnet publish windows/Nashi.Windows -c Release -o build/windows/Nashi
```

See [windows/README.md](windows/README.md) for Windows build and verification details.

### Running tests

```sh
# macOS Swift test suite (or filter to a specific test target/class)
swift test
swift test --filter NashiUpdatesTests

# Verify Swift and shared JSON catalogs match
python3 scripts/check-feature-parity.py

# Windows engine and security checks
dotnet run --project windows/Nashi.Verify -c Release
```

For Windows native desktop smoke tests (`Nashi --smoke-test`) and verification scope, see [windows/FEATURE-PARITY.md](windows/FEATURE-PARITY.md#commands-and-evidence).

## Privacy and updates

- File conversion and editing run locally. Originals are preserved.
- Web downloads contact the media site you choose.
- No analytics, cloud account, or browser-cookie import is built in.
- Official releases check for updates through this public GitHub repository without a GitHub account or token.
- macOS verifies the signed Sparkle feed and archive; Windows verifies the manifest, archive hash, version, and signature before replacing the app.
- Active operations finish or cancel before the app exits for an update. Portable Windows updates keep the previous folder as a recoverable backup.
- Report suspected security issues privately as described in [SECURITY.md](SECURITY.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.

- Bug fixes, translations, documentation, and tests can go directly to a pull request.
- For new features or UI/behavior changes, open an issue first so the proposal can be discussed and accepted.
- Use synthetic, redistributable test fixtures; never contribute private files, credentials, or proprietary Tangerine code, binaries, artwork, or screenshots.

## License and credits

- Nashi's original source code is licensed under the [MIT License](LICENSE).
- Nashi is independent from and not affiliated with Tangerine or LEAP STUDIO. No purchase flow or reference-app account is required.
- Vendored libraries and upstream runtime tools retain their own licenses:
  - [macOS third-party notices](Resources/THIRD-PARTY-NOTICES.txt)
  - [Windows third-party notices](windows/THIRD-PARTY-NOTICES.txt)
  - [Runtime setup versions, hashes, and licenses](docs/dependencies.md)
