![Rusty Mosaic](docs/images/banner.svg)

# Rusty Mosaic

[Download Mosaic for Windows x64 or ARM64](https://github.com/rusty-win-tools/Mosaic/releases/latest)

Watch a chart, a build log and a few lines of another app together. Mosaic is a local, interactive dashboard: each tile shows a live region of a window you choose. Extract the release and run `Mosaic.exe`.

## Make a dashboard

1. Select **Add tile** and choose a visible window. Filter the picker by title or app. Restore minimized windows and click **Refresh** if necessary.
2. Drag on the live image in either direction, edit the label and select **Add tile**. **Whole window** removes the crop. Duplicate a tile to watch a different part of the same source.
3. Drag a tile to move it or pull its lower-right grip to resize it. **Snap** uses 5% steps. **Grid** arranges all tiles and keeps adjusting when tiles are added or removed until you move or resize one. Choose an obscured tile in the tile list, or right-click a tile to change its stacking order.
4. Use **Layouts** to create, duplicate, rename, open or delete a dashboard. The selector at the top switches layouts. Up to 24 layouts and 12 tiles per layout are supported.

Double-click activates the original app; input is not forwarded through the image. Minimized, hidden and closed windows lose their image. Restoring the source resumes capture; **Reconnect** lets you replace a closed source while retaining its region and placement. Review the crop before applying it. Crops are relative to the whole window including its frame, not to particular text or controls.

| Shortcut | Action |
| --- | --- |
| Ctrl+N / Ctrl+D | Add a tile / duplicate the selected region |
| Enter / Delete | Edit the selected tile / ask to remove it |
| Arrows / Shift+Arrows | Move / resize the selected tile |
| Ctrl+G | Arrange in an automatic grid |
| Ctrl+F / Esc | Focus picker search / dismiss a dialog |
| Ctrl+B | Collapse or expand the sidebar |

## Privacy and limits

- Only the active dashboard and a source explicitly opened for editing are captured. **Pause** stops dashboard feeds, not a crop preview you open. Switching to Layouts or Guide also releases dashboard capture.
- Windows Graphics Capture targets individual windows, not the desktop. Windows may mark them with a capture border. No screen-grab fallback, recording, audio, upload or telemetry is used. A source can change what it shows, including when switching browser tabs.
- Layouts autosave to `%LOCALAPPDATA%\Mosaic\layouts.json`. This includes titles, executable names, labels, geometry and window/process identities, **not images**. Reopening restores the last layout and checks the window handle, thread, PID and process creation time; Mosaic does not search for similar titles. If the file is unreadable, saving is disabled to preserve it. Close Mosaic and move it aside to reset.
- Requires Windows 10 version 1903 or later with Windows Graphics Capture and D3D11; current Windows 11 is recommended. Protected content or unsupported windows can be unavailable or black. SDR only. Each source uses a bounded two-frame pool and a shared cropped GPU readback for its regions, sampled up to 10 times per second. Maximum 8192 pixels per side and 24 million aggregate source pixels; shrink large source windows if needed.

## Build

Use stable Rust (MSVC), Visual Studio C++ Build Tools and a Windows SDK with the resource compiler. The UI is vendored here; no other Rusty application or service is required.

```powershell
cargo test --locked
cargo run --locked
.\release.ps1
```

Tests use synthetic geometry, layout data and an in-memory D3D11 texture, not desktop content.
