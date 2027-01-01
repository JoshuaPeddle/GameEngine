# Third-Party Notices

GameEngine is distributed under the MIT License (see [`LICENSE`](LICENSE)). It
depends on the following third-party software.

## Embedded UI fonts

`GameEngine.UI.Avalonia` embeds two unmodified typefaces, both under the SIL
Open Font License 1.1. The complete copyright and licence texts ship in the
NuGet package's `licenses/` directory and beside the fonts in this repository.

| Face | Use | Copyright | Source and licence |
|---|---|---|---|
| Oxanium Medium and SemiBold | Display titles, buttons and tabular counters | 2019 The Oxanium Project Authors | [Upstream static fonts](https://github.com/sevmeyer/oxanium/tree/master/fonts/ttf), [OFL](GameEngine.UI.Avalonia/Fonts/Oxanium-OFL.txt) |
| Atkinson Hyperlegible | Body text, labels and descriptions | 2020 Braille Institute of America, Inc. | [Google Fonts source](https://github.com/google/fonts/tree/main/ofl/atkinsonhyperlegible), [OFL](GameEngine.UI.Avalonia/Fonts/AtkinsonHyperlegible-OFL.txt) |

The fonts may be bundled with commercial games under those terms. No font
installation, external font service or runtime download is needed.

## SDL2

No native binary is kept in this repository. Desktop games get SDL2's own library through the
`ppy.SDL2-CS` package, which `GameEngine.Audio.Sdl` depends on, under the zlib license:

> Copyright (C) 1997-2024 Sam Lantinga and contributors
>
> This software is provided 'as-is', without any express or implied warranty. In
> no event will the authors be held liable for any damages arising from the use
> of this software.
>
> Permission is granted to anyone to use this software for any purpose,
> including commercial applications, and to alter it and redistribute it freely,
> subject to the following restrictions:
>
> 1. The origin of this software must not be misrepresented; you must not claim
>    that you wrote the original software. If you use this software in a product,
>    an acknowledgment in the product documentation would be appreciated but is
>    not required.
> 2. Altered source versions must be plainly marked as such, and must not be
>    misrepresented as being the original software.
> 3. This notice may not be removed or altered from any source distribution.

## Package dependencies

| Package | License |
|---|---|
| Avalonia, Avalonia.Android, Avalonia.Browser, Avalonia.Desktop, Avalonia.iOS, Avalonia.Skia, Avalonia.Themes.Fluent | MIT |
| Avalonia.AvaloniaEdit, AvaloniaEdit.TextMate | MIT |
| BenchmarkDotNet | MIT |
| CommunityToolkit.Mvvm | MIT |
| coverlet.collector | MIT |
| NLayer, NVorbis | MIT |
| Microsoft.Build.\*, Microsoft.CodeAnalysis.\*, Microsoft.Extensions.\*, Microsoft.NET.\* | MIT |
| ModelContextProtocol.Core (used by the MCP server and command line only) | Apache-2.0, [licence text](licenses/ModelContextProtocol.txt) |
| NUnit, NUnit.Analyzers, NUnit3TestAdapter | MIT |
| ppy.SDL2-CS | zlib, by its source (SDL2#, Copyright (c) 2013-2024 Ethan Lee); the package itself declares none. It brings SDL2, also zlib |
| ReactiveUI.Avalonia, System.Reactive | MIT |
| Silk.NET.Vulkan.SwiftShader.Native (used by tests only) | Apache-2.0 |
| SkiaSharp and its native asset packages | MIT (wrapping Skia, BSD-3-Clause) |
| System.CodeDom, System.Text.Json | MIT |
| WebGPUSharp (used by `GameEngine.Graphics3D` only) | MIT. It brings Dawn, by The Dawn & Tint Authors, BSD-3-Clause |
| TextMateSharp.Grammars | MIT (grammars carry their own upstream licenses) |
| Tmds.DBus.Protocol | MIT |
| Xamarin.AndroidX.Core.SplashScreen | MIT, with Google's AndroidX library under Apache-2.0 |

All of the above are compatible with redistributing GameEngine under MIT.

## Assets

The editor's icons and mark are drawn in code for this project (`GameEngine.Editor/Theme/Icon.cs`) and
are covered by the same licence as the rest of it.

Demo art and audio under `GameEngine.Demo/assets/` are covered by
[`GameEngine.Demo/assets/LICENSE`](GameEngine.Demo/assets/LICENSE).

The tests of the world check use half a kilometre square of real ground,
[`GameEngine.WorldCheck.Tests/RealGround/`](GameEngine.WorldCheck.Tests/RealGround/SOURCES.txt): lidar heights that contain information
licensed under the Open Government Licence - Canada, and street lines (c) OpenStreetMap contributors under the Open Database License 1.0.
These two files keep their own licences and are in no package.
