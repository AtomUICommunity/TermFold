# Third-party components

TermFold itself is licensed under the GNU Lesser General Public License, version 3 or later (`LGPL-3.0-or-later`); see `LICENSE` and `COPYING`. The components below keep their own licenses and notices.

TermFold references the official AtomUI 6.3.5 NuGet packages (`AtomUI.Desktop.Controls` and `AtomUI.Desktop.Controls.Themes.AntDesign`). AtomUI is restored as published binaries, not built from `third_party/AtomUI`.

| Component | Version / source | License |
| --- | --- | --- |
| AtomUI | Official NuGet packages 6.3.5, https://www.nuget.org/packages/AtomUI.Desktop.Controls/6.3.5 and https://www.nuget.org/packages/AtomUI.Desktop.Controls.Themes.AntDesign/6.3.5; upstream https://github.com/AtomUI/AtomUI/tree/v6.3.5 | LGPL-3.0; see package LICENSE |
| Avalonia | 12.2.1, https://github.com/AvaloniaUI/Avalonia | MIT |
| Iciclecreek.Avalonia.Terminal | 4.2.1, https://github.com/tomlm/Iciclecreek.Avalonia.Terminal | MIT |
| Terminal reference checkout | `18304fe6b1fe286e632fafd78d1fb84367e3d07f` | MIT |
| Porta.Pty | 2.2.4, https://github.com/tomlm/Porta.Pty | See NuGet package license |
| XTerm.NET | 3.0.3 | See NuGet package license |
| Microsoft.Data.Sqlite | 10.0.0 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| Symbols Nerd Font Mono | Nerd Fonts 3.x `NerdFontsSymbolsOnly.zip`, https://github.com/ryanoasis/nerd-fonts; bundled as `Assets/Fonts/SymbolsNerdFontMono-Regular.ttf` | MIT; see `Assets/Fonts/SymbolsNerdFont-LICENSE.txt` |
| Serilog.Sinks.File | 7.0.0 | Apache-2.0 |

Other transitive packages retain their own licenses and notices. The authoritative dependency list is the restored NuGet project assets file. AtomUI is dynamically linked as separate assemblies; do not remove its copyright/license notices. Redistribution should include its matching source or a compliant source offer, the source/build instructions, and a way to relink a modified AtomUI. The matching published release source is available at https://github.com/AtomUI/AtomUI/tree/3d1a78e4d2fe5c42464c1c2799c50146ed158cce (tag `v6.3.5`). The retained `third_party/AtomUI` reference checkout matches that commit, as recorded in the official 6.3.5 NuGet package repository metadata (`<repository commit>` in both packages' `.nuspec`); it is not a project build dependency. See `scripts/publish.ps1` for packaging; this development preview is not a signed installer.

The terminal checkout under `third_party/TerminalReference` is reference source, not a second product build. The app links the pinned NuGet package.
