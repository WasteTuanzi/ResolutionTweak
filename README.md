# ResolutionTweak

[![Steam Workshop](https://img.shields.io/badge/Steam-Workshop-blue?logo=steam)](https://steamcommunity.com/sharedfiles/filedetails/?id=3770049925)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

A Rain World mod that renders the game's finished frame at a modern display resolution while preserving its pixel-art look.

## Architecture (2.2)

Rain World keeps its logical resolution and its original Futile render texture. ResolutionTweak presents that texture through one material on the game's existing RawImage. The world, menus and HUD still share a frame. This preserves room visibility and the original UI layout. It cannot add native-resolution glyph detail or completely isolate translucent text from moving backgrounds.

- The display adapter redirects display requests in `Options.OnLoadFinished` and `Menu.OptionsMenu.Update`. Other callers of Unity's Screen API stay independent.
- The presenter uses one pass and allocates no intermediate render textures. When the source or window changes, it updates the shader and the mouse mapping from the same content rectangle.
- In Windows windowed mode, enable **Resizable Window** to drag any edge or corner and preserve the client area's aspect ratio. **Target Width** remains editable. Dragging saves the width after 0.4 seconds of inactivity, within the existing 1366–7680 range.
- The selected resolution button reports the current output size. Its bracketed ratio identifies the game's content preset. On an ultrawide display, a 16:9 game can fill the height and have black bars on the sides.

## Installation

### Steam Workshop (Recommended)

Subscribe to the mod on the Steam Workshop. It will automatically download and install.

### Manual Installation

1. Download the latest release from the [Releases](https://github.com/WasteTuanzi/ResolutionTweak/releases) page.
2. Extract the contents into your Rain World `mods` folder.
3. Enable the mod in the game's mod menu, then **restart the game**.

### Linux / SteamOS / Steam Deck / Steam Machine

This release has been tested on Windows. Under Proton the Windows player uses the Windows shader bundle. The native Linux bundle is built separately. The Win32 drag handler is only installed in the Windows player. Proton, native Linux and handheld behaviour still need device testing.

If BepInEx does not start under Proton, check the [BepInEx Proton/Wine guide](https://docs.bepinex.dev/articles/advanced/proton_wine.html) and try the Steam launch option `WINEDLLOVERRIDES="winhttp=n,b" %command%`. Check `BepInEx/LogOutput.log` for load errors or shader warnings. Verify the actual size on the selected resolution button. Test fullscreen at the compositor's resolution, menu hit testing near each edge and the return to windowed mode.

## Configuration

Use Options or Remix. Fullscreen requests the desktop size with `FullScreenWindow`. Windowed mode computes height from the selected game preset. Windows limits requested sizes to the monitor work area, allowing for window decorations. A saved width can exceed the available space. The selected button shows the actual result.

The scaling dropdown displays three entries at a time. Scroll to see the fourth.

| Mode | Sampling |
|------|----------|
| Nearest | Picks one source texel. Uneven pixel widths are inherent at fractional scales. |
| Smooth | Uses one linear sample on D3D11 and blends four texels manually on other backends. The source remains point-filtered. Sharpness ranges from 1 to 100. |
| EdgePred | Evaluates a Scale2x corner with contrast-relative colour tolerance. Clear decisions preserve source colours and ambiguous matches blend gradually. |
| FiveTap | Combines a centre sample and four diagonal samples. Small colour differences are ignored and the centre retains weight when diagonal evidence is weak. |

## Compatibility

Missing or unsupported shaders fall back to the game's RawImage.

- Input Display 2.3.1 uses physical mouse coordinates for hit testing and dragging. When loaded, its three affected methods use logical coordinates. To recover an offscreen position, move the cursor into the game and hold the configured position key.
- Helping Hand checks the physical window against the logical resolution every update. For the recognised callback, ResolutionTweak skips that correction and preserves the original update chain. Other window management mods may still conflict.
- Once the window settles, LateUpdate checks its dimensions and the Futile texture reference. Geometry and shader parameters change only when needed. Pending width or sharpness edits also check a save timer.

## Building from Source

### 1. Shader bundles

Prebuilt bundles are included. To rebuild both from `shaders/ResolutionTweakPresent.shader`, run the following command in PowerShell with your local Unity 2020.3.49f1 editor path.

```powershell
./tools/BuildPresent.ps1 -Unity 'E:\Unity\Editor\2020.3.49f1c1\Editor\Unity.exe'
```

The script uses an isolated project under `artifacts/present-unity`, checks the build log and exports to `assets/shaders/windows` and `assets/shaders/linux`. Rebuild the plugin after changing the bundles.

### 2. Plugin (dotnet)

The project references local copies of `lib/HOOKS-Assembly-CSharp.dll` and `lib/PUBLIC-Assembly-CSharp.dll`. Use hook and publicized assemblies matching the installed game. The entire `lib/` directory is ignored by Git. Input Display and Helping Hand compatibility uses runtime discovery and does not require their DLLs to compile.

1. Restore NuGet packages.
2. Close the game (the DLL may be locked while it runs), then `dotnet build -c Release`.

For a **local-only** trial build, use `dotnet build -c Release -p:DeployToGame=false`. The default build mirrors `assets/**` plus the compiled DLL into two deployable mod folders:

- **`F:\Steam\steamapps\common\Rain World\RainWorld_Data\StreamingAssets\mods\ResolutionTweak\`**
  — the live game install. No manual copying needed; just launch the game.
- `artifacts/bin/ResolutionTweak/release_win-x86/mod/ResolutionTweak/`
  — a local copy for packaging / Workshop uploads.

The game path is the `RainWorldModsDir` property in `ResolutionTweak.csproj`.
Override it per build with `dotnet build -p:RainWorldModsDir="<your mods dir>"`;
if that directory does not exist, the game deployment is skipped and only the
local copy is produced. `dotnet clean` only removes the local copy, never the
game install.

## License

This project is licensed under the MIT License. See the [LICENSE](LICENSE) file for details.

## Credits

- **Author**: WasteTuanzi
- Special thanks to the Rain World modding community.
