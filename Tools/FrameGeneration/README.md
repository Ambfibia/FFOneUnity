# Frame generation in FFOne

The Windows x64 player uses the native plug-in in `Assets/Plugins/x86_64`.
The Windows build tries Direct3D 12 first. Use a window or a borderless SDR
display. The `-force-d3d11` launch option disables frame generation. Select **Graphics → Frame generation** and apply the change.
Upscaling quality is independent of this setting. The default is off.
The Unity Editor and Direct3D 11 use Unity's normal presentation path.

The plug-in uses [AMD FidelityFX SDK 2.4.0](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/tree/v2.4.0)
and [NVIDIA Streamline 2.14.16](https://github.com/NVIDIA-RTX/Streamline/releases/tag/v2.14.16).
The settings list checks each provider on the active adapter. DLSS Frame
Generation uses Streamline's Reflex and latency markers. DLSS Super
Resolution is provided separately by URP.

## Rebuild

Run `./Tools/FrameGeneration/Build.ps1` from PowerShell with Visual Studio
C++ x64 tools, the Windows SDK, and the project's Unity Editor installed.
Pass `-EditorData` with the path to `Editor/Data` for a custom installation.
The fetch scripts verify SHA-256, cache SDK inputs under `Logs/FrameGeneration`,
and copy release libraries and notices into the Unity project. The installed
player uses the packaged binaries without downloading an SDK.

## Presentation and checks

`WorldFrameGeneration` records world depth, motion and scene color before the
HUD. The plug-in snapshots these on Unity's command list. At the presentation
callback it copies the composited back buffer to the SDK swap chain in a
non-interactive child window. Unity must still present its own chain to keep
its DXGI buffer index in sync. The child is hidden when generation stops.

For validation, run a development build with `-force-d3d12 -force-d3d12-debug`.
Check the player log for the selected provider opening. Exercise preset changes,
resize, focus loss, menus and return to gameplay. Check for D3D12 validation
errors and verify displayed frames with the vendor tools. The in-game
simulation frame counter does not count interpolated frames.
