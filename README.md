<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Image Converter: Convert and resize batches of pictures"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Image Converter</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/ImageConverter/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/ImageConverter/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/ImageConverter/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/ImageConverter/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#convert-images">Convert images</a> &middot; <a href="#limits-and-privacy">Privacy</a> &middot; <a href="#build-and-test">Build</a> &middot; <a href="https://github.com/rusty-win-tools/ImageConverter/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Convert a folder's worth of still images to new files on Windows. Preview the selected source, check the final dimensions and choose how to handle transparency before starting the batch.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/ImageConverter/releases/latest/download/ImageConverter-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/ImageConverter/releases/latest/download/ImageConverter-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/ImageConverter/releases/latest/download/ImageConverter-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/ImageConverter/releases/latest/download/ImageConverter-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Image Converter** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `ImageConverter.exe`. Keep `rusty-imageconverter-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`ImageConverter.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\ImageConverter-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/ImageConverter/releases/latest/download/SHA256SUMS.txt) from the same release.

Use Windows 10 or 11 with a graphics driver that supports OpenGL. No separate image codecs, administrator rights or account are required.

## Convert images

1. Drop local files onto the window or choose **Add files** (`Ctrl+O`). Select up to 128 files at a time. The queue accepts PNG, JPEG/JFIF, BMP, WebP, single-page TIFF and still GIF.
2. Select a row, click the preview or press `Ctrl+I` for the full path and details. Orientation is applied before measuring. The preview uses the chosen background, not a simulation of compression artifacts.
3. Choose an output format. Keep original dimensions, limit the long edge, or fit inside a width × height box in pixels. Images keep their proportions and are not cropped or enlarged.
4. Leave **Save to** set to **Beside each original**, or choose a writable local folder (`Ctrl+D`). Press **Convert** (`Ctrl+Enter`). The same settings apply to all unsaved rows.
5. Select **Show file** or open **Saved files** to find a copy in Explorer or copy its path. If a row fails, open **Details**, fix the problem and convert again. Saved rows are skipped until all succeed, when **Convert again** makes a fresh set.

| Output | Settings |
| --- | --- |
| PNG | Lossless, optional stronger compression, optional transparency |
| JPEG | Quality 1–100, white or black background |
| WebP | Lossless, optional transparency |
| BMP | Uncompressed RGB, white or black background |
| TIFF | Uncompressed single page, optional transparency |

Transparent areas appear over a checkerboard when **Keep transparency** is on. Turning it off composites the image onto the chosen background. Resizing uses Lanczos filtering with premultiplied alpha for transparent edges.

### Shortcuts and safe saving

- `Ctrl+Up` / `Ctrl+Down` select a row. `Delete` removes the focused row; **Clear queue** removes all rows. Neither deletes files.
- `Esc` closes details or cancels a batch. Cancellation and closing wait for the active codec operation; finished copies stay intact.
- `Tab` / `Shift+Tab` move focus. `Ctrl+B` toggles the sidebar. Theme controls are at the bottom of the sidebar.

The app writes a staging file in the destination and publishes only a complete, nonempty copy. For example, `Beach.jpg` becomes `Beach - converted.png`, then `Beach - converted (2).png`. A pre-existing file is never replaced. Allow enough space for the new files.

## Limits and privacy

Processing is offline, one file at a time. The app does not upload images, contact a conversion service or store the queue, thumbnails or export list between sessions. Appearance and the session lock live under `%LOCALAPPDATA%\Rusty\ImageConverter.WinUI`. Windows file dialogs, the clipboard and any sync software for folders you choose operate independently.

Use local drive paths, not network shares. Animated PNG, WebP and GIF and multi-page TIFF are rejected rather than silently reduced to one frame. Some specialized TIFF layouts are unsupported. Sources must be at most 48 megapixels, 16,384 pixels per side, 256 MiB on disk and 256 MiB of decoded pixels; working buffers require additional memory. Color output is 8-bit RGB or RGBA. Original metadata, including GPS, embedded color profiles and print resolution, is not copied. Keep the original for high-bit-depth or color-managed work.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

From Hub or a shortcut, `ImageConverter.exe --handoff "C:\Example\input"` routes local
paths through the same import flow at startup. Use supported input types only.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\ImageConverter.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyImageConverter.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `ImageConverter.exe` in the build output. Keep `rusty-imageconverter-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build and test

Use current stable Rust with the Windows MSVC target, Visual Studio C++ Build Tools and the Windows SDK (including `rc.exe`). For ARM64, install the matching Rust target and MSVC tools. From a developer PowerShell in this repository:

```powershell
cargo test --locked
cargo clippy --locked --all-targets -- -D warnings
.\release.ps1
```

Use `.\release.ps1 -Architecture x64` or `.\release.ps1 -Architecture arm64` to select a target explicitly. The script produces the self-contained WinUI ZIP in `dist`. Tests generate their own small images to check actual codec round trips, EXIF rotation, transparency, resizing, limits, cancellation and mixed-batch recovery.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
