# ResolutionTweak

[![Steam Workshop](https://img.shields.io/badge/Steam-Workshop-blue?logo=steam)](https://steamcommunity.com/sharedfiles/filedetails/?id=3770049925)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

A Rain World mod that adds custom resolution support and flexible scaling options.

## Features

- **Custom Resolution** – Set any resolution you want: 1080p, 2K, 4K, or any custom width/height.
- **Better Scaling** – Uses a pixel-art-friendly scaling technique that eliminates distortion from non-integer scaling.
- **Sharpness Control** – Adjust sharpness to your preference, from smooth to razor-sharp.
- **Shader Scaling** – Optional GPU shader scaling with anti-aliasing for smoother visuals.
- **In-Game Configuration** – All settings available in the Options menu.
- **Any Aspect Ratio** – Works correctly at any aspect ratio, not just 16:9.

## Installation

### Steam Workshop (Recommended)

Subscribe to the mod on the Steam Workshop. It will automatically download and install.

### Manual Installation

1. Download the latest release from the [Releases](https://github.com/yourusername/ResolutionTweak/releases) page.
2. Extract the contents into your Rain World `mods` folder.
3. Enable the mod in the game's mod menu.

## Configuration

All settings are available in the **Options** menu after installation:

| Setting | Description |
|---------|-------------|
| `Target Width` | Desired screen width |
| `Target Height` | Desired screen height (auto-matched) |
| `Enable Shader Scaling` | Toggle GPU shader scaling on/off |
| `Sharpness` | Adjust sharpness (1 = smooth, higher = sharper) |

## Compatibility

- **Works with:** Most mods that don't modify resolution or scaling.
- **Conflicts with:** Other resolution mods (e.g., Sharpener, NoMoreScreenBlur). Disable them before using ResolutionTweak.

## Supported Platforms

| Platform | Status |
|----------|--------|
| Windows | ✅ Fully tested |
| Linux | ⚠️ Should work, untested |

## Building from Source

1. Clone the repository.
2. Open the project in your IDE (Visual Studio / Rider).
3. Restore NuGet packages.
4. Build the project.

The built mod will be output to `mod/ResolutionTweak/`.

## License

This project is licensed under the MIT License. See the [LICENSE](LICENSE) file for details.

## Credits

- **Author**: WasteTuanzi
- Special thanks to the Rain World modding community.

## Links

- [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=)
- [Rain World Modding](https://rainworldmodding.com/)