<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Mosaic: Arrange live regions from different windows"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Mosaic</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Mosaic/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Mosaic/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Mosaic/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Mosaic/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#make-a-dashboard">Make a dashboard</a> &middot; <a href="#privacy-and-limits">Privacy</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Mosaic/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Watch a chart or build log alongside your own clock, countdown, system meters and notes. Mosaic is a local, interactive dashboard.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Mosaic/releases/latest/download/Mosaic-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Mosaic/releases/latest/download/Mosaic-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Mosaic/releases/latest/download/Mosaic-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Mosaic/releases/latest/download/Mosaic-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Mosaic** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Mosaic.exe`. Keep `rusty-mosaic-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Mosaic.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Mosaic-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Mosaic/releases/latest/download/SHA256SUMS.txt) from the same release.

## Make a dashboard

1. Select **+ Window** and choose a visible window. Filter the picker by title or app. Restore minimized windows and click **Refresh** if necessary. Or start with **+ Widget**; no source window is required.
2. Drag on the live image in either direction, edit the label and select **Add tile**. **Whole window** removes the crop. Duplicate a tile to watch a different part of the same source.
3. Drag a tile to move it or pull its lower-right grip to resize it. **Snap** uses 5% steps. **Grid** arranges all tiles and keeps adjusting when tiles are added or removed until you move or resize one. Choose an obscured tile in the tile list, or right-click a tile to change its stacking order.
4. Use **Layouts** to create, duplicate, rename, open or delete a dashboard. The selector at the top switches layouts. Up to 24 layouts and 12 tiles (windows and widgets combined) per layout are supported.

Double-click a window tile to activate the original app; input is not forwarded through the image. Minimized, hidden and closed windows lose their image. Restoring the source resumes capture; **Reconnect** lets you replace a closed source while retaining its region and placement. Review the crop before applying it. Crops are relative to the whole window including its frame, not to particular text or controls.

## Add and use widgets

Select **+ Widget**, choose a type, configure it and click **Add widget**. All widgets use the same grid, placement, stacking, duplication and removal controls as windows. Double-click a widget or select it and choose **Edit**. Use **Apply** to keep edits. Select a small or obscured tile from the list to reach its controls.

- **Countdown:** set 1 second to 23 hours 59 minutes 59 seconds. Start, pause, resume or reset in the tile or selection toolbar. A visual “Time’s up” replaces the digits at zero. Changing duration or duplicating the tile resets it. A running timer stores its deadline, so switching layouts, hiding Mosaic, sleep and restarts do not pause it. System clock changes can affect remaining time. No background alarm or notification runs.
- **Clock:** choose local Windows time or UTC, 12/24-hour display, date and seconds. It refreshes at the next displayed second or minute.
- **System load:** show CPU, physical memory or both. Choose whether to include used/total memory. Mosaic samples Windows `GetSystemTimes` and `GlobalMemoryStatusEx` once a second while displaying a meter. CPU needs two samples and may be limited to the current processor group on systems with over 64 logical processors. No process list or sample history is saved.
- **Note:** enter up to 2,000 characters. Select text for **Bold**, **Italic** or **Code** and adjust size and color. Preview before applying. The supported text syntax is `# Heading`, `- bullet`, `**bold**`, `_italic_` and `` `code` ``; use paired inline markers on one line. Scroll long notes. Links, images and HTML are not executed or fetched.

| Shortcut | Action |
| --- | --- |
| Ctrl+N / Ctrl+Shift+N | Add a window / add a widget |
| Ctrl+D | Duplicate the selected tile |
| Ctrl+H | Hide / reveal all Mosaic content |
| Enter / Delete | Edit the selected tile / ask to remove it |
| Arrows / Shift+Arrows | Move / resize the selected tile |
| Ctrl+G | Arrange in an automatic grid |
| Ctrl+F / Esc | Focus picker search / dismiss a dialog |
| Ctrl+B | Collapse or expand the sidebar |

## Privacy and limits

- **Before sharing:** visible notes, labels, source tooltips, picker results and full-window crop previews can all be seen by anyone viewing Mosaic. Use **Hide** or **Ctrl+H** in Mosaic for a privacy curtain. It hides content, including dialogs, and stops all capture until you reveal it. The curtain is session-only. Another sharing app may cache frames; this is not Windows capture exclusion.
- Only window tiles on the active dashboard and a source explicitly opened for editing are captured. **Pause** stops dashboard window feeds, not widgets or a crop preview you open. Switching to Layouts or Guide also releases dashboard capture. Windows marked private by Rusty Stage are excluded from picking and capture.
- Windows Graphics Capture targets individual windows, not the desktop. Windows may mark them with a capture border. No screen-grab fallback, recording, audio, upload or telemetry is used. A source can change what it shows, including when switching browser tabs.
- Layouts autosave to `%LOCALAPPDATA%\Rusty\Mosaic.WinUI\layouts.json`. This includes **plain-text notes**, widget settings, countdown state, titles, executable names, labels, geometry and window/process identities, **not images**. Do not store secrets in notes. Reopening restores the last layout and checks the window handle, thread, PID and process creation time; Mosaic does not search for similar titles. Earlier window-only layouts open directly. To return to an older Mosaic version, keep a backup and remove widgets from all layouts first. If the file is unreadable, saving is disabled to preserve it. Close Mosaic and move it aside to reset.
- Requires Windows 10 version 1903 or later with Windows Graphics Capture and D3D11; current Windows 11 is recommended. Protected content or unsupported windows can be unavailable or black. SDR only. Each source uses a bounded two-frame pool and a shared cropped GPU readback for its regions, sampled up to 10 times per second. Maximum 8192 pixels per side and 24 million aggregate source pixels; shrink large source windows if needed.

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

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Mosaic.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyMosaic.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Mosaic.exe` in the build output. Keep `rusty-mosaic-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build

Use stable Rust (MSVC), Visual Studio C++ Build Tools and a Windows SDK with the resource compiler. The UI is vendored here; no other Rusty application or service is required.

```powershell
cargo test --locked
cargo run --locked
.\release.ps1
```

Tests cover legacy and mixed layouts, capture eligibility, countdown persistence, clock formatting, CPU intervals, rich notes, synthetic geometry and an in-memory D3D11 texture, not desktop content.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
