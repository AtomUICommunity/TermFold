# Third-party components

TermFold itself is licensed under the GNU Lesser General Public License, version 3 or later (`LGPL-3.0-or-later`); see `LICENSE` and `COPYING`. The components below keep their own licenses and notices.

TermFold references the official AtomUI 6.4.2 NuGet packages (`AtomUI.Desktop.Controls` and `AtomUI.Desktop.Controls.Themes.AntDesign`). The build uses the published binaries. The `third_party/AtomUI` checkout is an older reference copy.

| Component | Version / source | License |
| --- | --- | --- |
| AtomUI | Official NuGet packages 6.4.2, https://www.nuget.org/packages/AtomUI.Desktop.Controls/6.4.2 and https://www.nuget.org/packages/AtomUI.Desktop.Controls.Themes.AntDesign/6.4.2. Matching source at https://github.com/AtomUI/AtomUI/tree/ea031c36aa534ea18670f9126e9d5ef948a82550 | LGPL-3.0. See package LICENSE |
| Avalonia | 12.2.2, https://github.com/AvaloniaUI/Avalonia/tree/544998eebf83ef4682b3201b40118a5554f9a69d | MIT |
| Iciclecreek.Avalonia.Terminal | 4.2.1, https://github.com/tomlm/Iciclecreek.Avalonia.Terminal | MIT |
| Terminal reference checkout | `18304fe6b1fe286e632fafd78d1fb84367e3d07f` | MIT |
| Porta.Pty | 2.2.4, https://github.com/tomlm/Porta.Pty | See NuGet package license |
| XTerm.NET | 3.0.3 | See NuGet package license |
| Microsoft.Data.Sqlite | 10.0.0 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| Symbols Nerd Font Mono | Nerd Fonts 3.x `NerdFontsSymbolsOnly.zip`, https://github.com/ryanoasis/nerd-fonts; bundled as `Assets/Fonts/SymbolsNerdFontMono-Regular.ttf` | MIT; see `Assets/Fonts/SymbolsNerdFont-LICENSE.txt` |
| Serilog.Sinks.File | 7.0.0 | Apache-2.0 |

Other transitive packages retain their own licenses and notices. The authoritative dependency list is the restored NuGet project assets file. AtomUI is dynamically linked as separate assemblies; do not remove its copyright/license notices. Redistribution should include its matching source or a compliant source offer, the source/build instructions, and a way to relink a modified AtomUI. The AtomUI source link above uses the repository commit recorded in both packages' `.nuspec` files. See `scripts/publish.ps1` for packaging; this development preview is not a signed installer.

The terminal checkout under `third_party/TerminalReference` is reference source, not a second product build. The app links the pinned NuGet package.
