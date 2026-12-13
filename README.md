# ResolutionTweak

[![Steam Workshop](https://img.shields.io/badge/Steam-Workshop-blue?logo=steam)](https://steamcommunity.com/sharedfiles/filedetails/?id=3770049925)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

A Rain World mod that adds custom resolution support and flexible scaling options.

## Features

- **Custom Resolution** – Set any resolution you want: 1080p, 2K, 4K, or any custom width/height.
- **Better Scaling** – Uses a pixel-art-friendly scaling technique that eliminates distortion from non-integer scaling.
- **Four Scaling Modes** – Nearest Neighbor (no shader), Pixel Perfect Smooth (sharpness-adjustable hybrid), Pixel Edge Prediction (one RotSprite Scale2x pass + point sampling), or 5-Tap (Hyllian-style cross reconstruction, cheap and stable).
- **Sharpness Control** – Adjust sharpness to your preference, from smooth to razor-sharp (Pixel Perfect Smooth mode only).
- **In-Game Configuration** – All scaling settings are available in the Options menu.
- **Any Aspect Ratio** – Works correctly at any aspect ratio, not just 16:9.

## Installation

### Steam Workshop (Recommended)

Subscribe to the mod on the Steam Workshop. It will automatically download and install.

### Manual Installation

1. Download the latest release from the [Releases](https://github.com/WasteTuanzi/ResolutionTweak/releases) page.
2. Extract the contents into your Rain World `mods` folder.
3. Enable the mod in the game's mod menu, then **restart the game**.

### Linux / SteamOS / Steam Deck / Steam Machine

Rain World is a Windows game, so on these systems it runs through Proton. By
default Proton blocks the `winhttp.dll` proxy that BepInEx uses to start. If
BepInEx never starts, **no code mod loads at all**: the REMIX page will say this
mod has no configuration and OPTIONS will show only the vanilla resolutions.
Enabling the mod's files in the REMIX list is separate from the BepInEx plugin
actually running. That is not a bug in this mod.

To allow BepInEx to load, set this Steam launch option for the game:

```
WINEDLLOVERRIDES="winhttp=n,b" %command%
```

Right-click Rain World in Steam → Properties → Launch Options. This is the
setup used and tested on Linux (including Hyprland); Steam Deck and Steam
Machine are not separately tested. See the
[BepInEx Proton/Wine guide](https://docs.bepinex.dev/articles/advanced/proton_wine.html)
for the equivalent `winecfg` method.

To confirm that mods are actually loading, check whether this file exists:

```
~/.local/share/Steam/steamapps/common/Rain World/BepInEx/LogOutput.log
```

No log file means BepInEx did not start. If you still have problems, attach
that log when opening an issue.

## Configuration

All settings are available in the **Options** menu after installation:

| Setting | Description |
|---------|-------------|
| `Target Width` | Desired width **in windowed mode only**. In fullscreen the largest display mode matching the game's aspect ratio is picked automatically; the control is greyed out and the auto value is shown instead. |
| `Target Height` | Desired screen height (auto-matched) |
| `Scaling Mode` | `Nearest`, `Smooth`, `EdgePred` or `FiveTap` (dropdown labels; full names in the Scaling Modes table below). The dropdown shows at most 4 rows and scrolls with the mouse wheel once the list grows past that. |
| `Sharpness` | Adjust sharpness (1 = smooth, higher = sharper). **Smooth mode only** — greyed out in the other modes |

### Scaling Modes

| Mode (dropdown label) | Technique | Look | Cost |
|------|-----------|------|------|
| `Nearest` (Nearest Neighbor) | No scaling shader: `PixelPerfectSmooth` with `_TexelsPerPixel = 0` samples exactly at pixel centres (equivalent to point sampling) | Original pixel grid, no blending of any kind | 1 sample / pixel |
| `Smooth` (Pixel Perfect Smooth) | Single-pass blend between nearest-neighbour and bilinear, transition band compressed by `_TexelsPerPixel` | Smooth, slight aliasing on hard edges | 1 sample / pixel |
| `EdgePred` (Pixel Edge Prediction) | RotSprite (Aseprite algorithm) truncated after **one** Scale2x: transparent-pixel fixup → Scale2x → 2× image, then handed to the game with `FilterMode.Point` so the RawImage does the final nearest-neighbour stretch | Crispest, pixel grain fully preserved, no blur; higher cost than `Smooth` and may make UI text jitter slightly — recommended for pixel-art enthusiasts only | ~6.25 samples / pixel |
| `FiveTap` (5-Tap (Hyllian)) | Single 5-Tap pass into a **2× intermediate image**, then point-sampled by the RawImage like `EdgePred`: one centre sample + four point samples at ±1/3 source texel, corner weights derived from centre/neighbour colour differences, weighted reconstruction with a `0.001` floor term | Softer than `Nearest` on diagonal/curved edges but never blurs the whole image, and unlike RotSprite it does not alter glyph shapes (no UI text jitter) | 5 samples / pixel |

All modes are bit-compatible with the reference CPU implementation, except
`FiveTap`, which is a GPU reconstruction filter with a 1-ulp tolerance in the
normalisation (see `5-Tap.shader`).
`EdgePred` and `FiveTap` use normal fragment shaders (any GPU); if the shader is
missing the mod falls back (`EdgePred` → `Smooth`, `FiveTap` → `Nearest`) and
logs one warning naming the loaded bundle.

`FiveTap` is **not** a free-form post-process upscaler — it needs a 2× intermediate
image, exactly like `EdgePred`:

- The four neighbours sit only ±1/3 source texel away. Blitting straight from the
  source to a screen that is not an integer multiple (e.g. 2304/1366 = 1.686×)
  puts all five samples inside the **same** source texel: `ko` becomes 0, all
  weights become 0, and the output collapses to the centre colour — i.e. exactly
  `Nearest`, with no visible effect.
- So the pass writes to a 2× render texture first (integer scale, weights are
  meaningful), and the RawImage performs the final point-sampled stretch — the
  same 2× pipeline as `EdgePred`, just one pass instead of two.
- It calls for `_MainTex` with `FilterMode.Point` (the mod sets it) and `Clamp` wrap.
- Expect a **gentle** result: it only blends across diagonal/curved edges; a
  perfectly vertical or horizontal edge has symmetric weights and is left
  untouched by design. It will never look as different from `Nearest` as `RotSprite` does.
- It needs the rebuilt shader bundle (see *Building* below) — an old bundle simply
  reports `5-Tap shader unavailable` once at startup and falls back to `Nearest`.

`EdgePred` has no resampling phase at all — one source pixel maps to
exactly one 2×2 block — so it never shimmers when the camera moves by
sub-pixel amounts (parallax layers, smooth-camera mods). The trade-off: the
final nearest-neighbour stretch only looks clean when the screen is close to
2× the game resolution (the mod logs the exact factor on startup, e.g.
`最近邻 ×1.423/×1.422`). Use `EdgePred` on 2K/4K displays or whenever that factor is
close to 1; use `Pixel Perfect Smooth` when you need even grain at any screen
size, or `Nearest Neighbor` for the rawest point-sampled look.

## Startup & Display Notes

- **Fullscreen width is automatic.** The plugin picks the largest display mode matching the game's selected aspect ratio (highest refresh rate wins ties). `Target Width` only applies to windowed mode and is greyed out in fullscreen — both in the Remix config screen and the in-game Options menu. The manual value stays in the config, so switching back to windowed restores it.
- **Cursor visibility — the mod no longer touches the cursor.** A Steam comment reported that the mod removes the desktop mouse, making dev tools unusable. Earlier builds wrote `Cursor.visible` (first every frame, later only on state changes) to hide the system cursor in fullscreen. That whole layer — `SyncCursorVisibility()` and all five call sites (resolution apply, options loaded, config rebuilt, `OptionsMenu.Update`, `SetResolution` hook) — has been removed. The plugin never reads or writes `Cursor.visible` anymore. Vanilla manages the cursor on its own (`OptionsMenu`, `IntroRoll`, `RainWorldGame`, `OnLoadFinished`), so with the mod installed you now get exactly the same cursor behaviour as without it. This also eliminates any chance of the mod fighting vanilla and causing flicker. There is no config option and nothing to undo.
- **Startup display state.** The game's bundled Player Settings request a fullscreen, native-resolution window; Unity creates the window from `HKCU\Software\Videocult\Rain World` (`Screenmanager Fullscreen mode Default`, `Use Native Default`) before any managed code runs, then applies the saved window state. That engine-level window creation happens before BepInEx loads plugins, so no C# hook can prevent the very first frame. The plugin detours all three managed entry points — `Screen.SetResolution(int,int,bool)`, `Screen.set_fullScreen` and `Screen.set_fullScreenMode` — and during startup (`OnModsInit` not yet run) suppresses attempts to switch a **windowed** config to fullscreen. A fullscreen config is detected from `Screen.fullScreen` at `Awake` and is deliberately left alone. The HelpingHand per-frame resolution hook, which starts running before `OnModsInit`, is removed as early as `Awake`. If the initial frame still flashes fullscreen on a given machine, use the Steam launch options `-screen-fullscreen 0 -screen-width <w> -screen-height <h>`, or set the registry `Default_*` values to windowed — both act before the engine creates the window.
- **Resolution application on startup.** Options are mounted asynchronously. If they are not loaded yet at `OnModsInit`, the plugin skips the first `ApplyResolution()` entirely and waits for `Options.OnLoadFinished`, so the default `windowed = false` (i.e. `fullScreen = true`) can never be applied by mistake. Skipping that post-load re-application is what caused "always fullscreen regardless of config" in an earlier attempt, so it stays unconditional. A synchronous-load path (`optionsLoaded` already true at `OnModsInit`) applies once immediately instead.

## Performance

`ScalingMode` / `Sharpness` changes go through `Configurable<T>.OnChange`, which resolves a
cached `RenderMode` and runs one `switch` that fixes the blit delegate, material, source
filter mode, shader uniforms and 2× flag. The modes are:

| Mode | Meaning |
|------|---------|
| `Unavailable` | Not initialised yet / unloading — don't take over rendering at all |
| `Passthrough` | **Error short-circuit**: shaders missing or the plan itself threw — plain `Graphics.Blit` with no material, no uniforms, zero shader dependency |
| `Nearest` | Material with `_TexelsPerPixel = 0`, point sampling |
| `Smooth` | Material with sharpness, bilinear sampling |
| `EdgePred` | Two-pass RotSprite ×2 |
| `FiveTap` | One 5-Tap pass into a 2× render texture; point-sampled stretch by the RawImage |

Any exception while rebuilding the plan, or a missing shader, short-circuits to
`Passthrough` instead of leaving the per-frame path half-initialised. Strongly typed
references to materials and render targets are cached when the plan is built / targets are
recreated, so the blit methods need no `!` or null checks. Shader uniforms that only depend
on source size are set when the targets are (re)created instead of every frame. Rendering
math is unchanged, so output stays bit-identical for the original three modes
(`FiveTap` is new and intentionally 1-ulp tolerant in its weight normalisation).

## Compatibility

- **Works with:** Most mods that don't modify resolution or scaling.
- **Conflicts with:** Other resolution mods (e.g., Sharpener, NoMoreScreenBlur). Disable them before using ResolutionTweak.

## Supported Platforms

| Platform | Status |
|----------|--------|
| Windows | ✅ Fully tested |
| Linux | ✅ Tested on Linux/Hyprland with the Proton launch option above; Steam Deck and Steam Machine untested |

## Building from Source

The mod ships the C# plugin and the world-scaler AssetBundle (`PixelPerfectSmooth` + `RotSprite` + `5-Tap`). Prebuilt bundles are included; rebuilding C# does not require the Unity Editor.

### 1. Shader AssetBundle (Unity 2020.3.49f1)

The bundle must be pre-built — it cannot be compiled at runtime.

1. Open the shader project in Unity 2020.3.49f1.
2. Menu: `Assets → Build AssetBundles (Windows)`
   (or `Build AssetBundles (Linux)` for the Linux bundle).
3. The script builds to `ABOutput/`, self-checks the `PixelPerfectSmooth`,
   `RotSprite` and `5-Tap` shader assets (printing every asset name inside the
   bundle if one is missing), and **automatically exports** the bundle
   to this repo's `assets/shaders/windows` (or `linux`).

> The export path is hardcoded in `Assets/Editor/BuildAssetBundles.cs`
> (`ModProjectDir`). If you move this repo, update that constant.

### 2. Plugin (dotnet)

This repository does **not** ship Rain World's game assemblies. The two references
the project needs must be generated from your own game install:

- `lib/HOOKS-Assembly-CSharp.dll`
- `lib/PUBLIC-Assembly-CSharp.dll`

Both are produced from `RainWorld_Data/Managed/` with a publicizer (for example
[BepInEx.AssemblyPublicizer](https://github.com/BepInEx/BepInEx.AssemblyPublicizer)),
which makes the game's internal members accessible to the compiler. Place the two
resulting files in `lib/` before building. `lib/RWInputDisplay.dll` is already
included and needs no extra step.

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
