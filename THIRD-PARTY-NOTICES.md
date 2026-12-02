# Third-party notices

SkyWright is licensed under the GNU General Public License, version 3.0 only (GPL-3.0-only); the full text is in `LICENSE`.

## houseCARL

SkyWright's probes, run controller and app were written inside houseCARL and reuse its code, taken from houseCARL at commit `0ddd0592` in the decoupling of 2026-11-30 to 2026-12-02: `src/SkyWright.Core` from its core library (records, load order, assets, writes), `src/SkyWright.Patch` from the server that writes patches, `src/SkyWright.Rulebook` from the generator that makes the record rulebook, and the run-coverage and tool-index rules in `src/SkyWright.Guards` from that same generator. SkyWright no longer carries houseCARL itself: the submodule `external/houseCARL` was removed, and its houseCARL mode starts the houseCARL server the user's own client runs.

- Author: Aaron (Avick3110), who agreed to this reuse on 2026-11-17.
- Source: https://github.com/Avick3110/houseCARL
- License: GPL-3.0-only. Its own notices are `THIRD-PARTY-NOTICES.txt` in houseCARL's repository; the libraries the parts SkyWright took use are in the table below.

## Libraries

| Component | Used by | License | Source |
|---|---|---|---|
| Mutagen (`Mutagen.Bethesda.Skyrim`) | SkyWright.Core, SkyWright.Patch, SkyWright.Rulebook, probes | GPL-3.0-only | https://github.com/Mutagen-Modding/Mutagen |
| SkyRender, SkyRender.Character | viewprobe, the app's 3D view | GPL-3.0 | https://www.nuget.org/packages/SkyRender |
| Nifly 1.1.0-housecarl.4 (a NiflySharp fork build: upstream ousnius/NiflySharp `7b55e88a`, the Nifly 1.1.0 source, plus three commits that bound a malformed mesh's counts and sizes by the bytes left) | SkyWright.Core, SkyWright.Engine and the programs on them, niflyprobe; viewprobe and the app through SkyRender | GPL-3.0-only | https://github.com/Avick3110/NiflySharp commit `55da7071`; the package, its licence and how it was made in `packages/local` (README.md, Nifly-LICENSE.txt) |
| ModelContextProtocol | the app's state tools | as its package states | https://www.nuget.org/packages/ModelContextProtocol.Core |
| SixLabors.ImageSharp, ImageSharp.Drawing | viewprobe | as its package states | https://www.nuget.org/packages/SixLabors.ImageSharp |
| Pfim | contactprobe, proofprobe | as its package states | https://www.nuget.org/packages/Pfim |
| Microsoft.CodeAnalysis.CSharp (Roslyn) 5.9.0 | SkyWright.Guards (the tool-index rule reads each probe's flags) | MIT | https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp |

This table is written by hand for development. Before any release, it is replaced by a generated list of every shipped component with its license text, as houseCARL's `scripts/generate-notices.ps1` does for houseCARL.
