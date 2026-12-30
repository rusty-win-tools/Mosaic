![Rusty Mosaic](docs/images/banner.svg)

# Rusty Mosaic

[Download Mosaic for Windows x64 or ARM64](https://github.com/rusty-win-tools/Mosaic/releases/latest)

Watch a chart or build log alongside your own clock, countdown, system meters and notes. Mosaic is a local, interactive dashboard. Extract the release and run `Mosaic.exe`.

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
- Layouts autosave to `%LOCALAPPDATA%\Mosaic\layouts.json`. This includes **plain-text notes**, widget settings, countdown state, titles, executable names, labels, geometry and window/process identities, **not images**. Do not store secrets in notes. Reopening restores the last layout and checks the window handle, thread, PID and process creation time; Mosaic does not search for similar titles. Earlier window-only layouts open directly. To return to an older Mosaic version, keep a backup and remove widgets from all layouts first. If the file is unreadable, saving is disabled to preserve it. Close Mosaic and move it aside to reset.
- Requires Windows 10 version 1903 or later with Windows Graphics Capture and D3D11; current Windows 11 is recommended. Protected content or unsupported windows can be unavailable or black. SDR only. Each source uses a bounded two-frame pool and a shared cropped GPU readback for its regions, sampled up to 10 times per second. Maximum 8192 pixels per side and 24 million aggregate source pixels; shrink large source windows if needed.

## Build

Use stable Rust (MSVC), Visual Studio C++ Build Tools and a Windows SDK with the resource compiler. The UI is vendored here; no other Rusty application or service is required.

```powershell
cargo test --locked
cargo run --locked
.\release.ps1
```

Tests cover legacy and mixed layouts, capture eligibility, countdown persistence, clock formatting, CPU intervals, rich notes, synthetic geometry and an in-memory D3D11 texture, not desktop content.
