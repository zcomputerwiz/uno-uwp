<!--
SPDX-License-Identifier: Apache-2.0
Copyright 2026 WineExplorer contributors
-->
# wex: Windows.UI.Xaml on Uno for WineExplorer

This folder is WineExplorer's addition to this fork of the Uno Platform. It lets UWP applications compiled against
the system XAML (`Windows.UI.Xaml`, C++/CX, C++/WinRT, .NET Native), which were never built against Uno, run on Wine
with Uno doing the XAML work. Licence: Apache-2.0, like the rest of this repository (`../License.md`).

WineExplorer (GPL-2.0-or-later, github.com/zcomputerwiz/WineExplorer) supplies the native side: its
`windows.ui.xaml.dll` (for now the experiment's `xamlproxy.dll`) starts the .NET runtime in the application's process
with `hostfxr` and asks `XamlShim.Activation.GetActivationFactory` for each `Windows.UI.Xaml` class. WineExplorer's
setup shows this component's terms and downloads it; it is never shipped inside WineExplorer.

| Folder | What |
|---|---|
| `WinmdGen/` | Reads `Windows.winmd` from the Windows SDK and writes `XamlShim/Abi.g.cs`: IIDs, one ABI interface per WinRT interface whose methods log "not implemented" unless implemented, vtables of `[UnmanagedCallersOnly]` thunks, callers for native objects, blittable structs, one partial class per runtime class (mirroring the class hierarchy) and per activation factory. Classes: `WinmdGen/classes.txt`. |
| `XamlShim/` | The component: native-callable wrappers with COM aggregation (`Ccw.cs`), activation (`Activation.cs`), the implemented members over Uno (`Wux.cs`), `Application.LoadComponent` for compiled XAML (`XbfLoader.cs`, with XbfKit). |

Build (Windows, .NET 10 SDK, Windows SDK 10.0.26100):

    .\generate.ps1
    cd XamlShim
    dotnet publish -c Release -f net10.0-desktop -r win-x64 --self-contained -o <component directory>

For 32-bit applications publish `-r win-x86` as well and add ICU 77.1 for x86 (`packaging/build-icu.ps1 -OutDir
<component directory>`, needs the Visual Studio 2022 C++ tools): uno.icu-win has only win-x64 and win-arm64 libraries.

The projects build against the released `Uno.Sdk` (`XamlShim/global.json`), with one exception: `Uno.UI.dll` and
`Uno.UI.Composition.dll` are modified. Their changes are in this repository at the pinned commit (`packaging/uno-ui.pin.props`): Uno's release commit for 7.0.65 plus the
changes listed in `WINEEXPLORER-CHANGES.md` there (the focused list item is held instead of recycled, several items
per line, `WrapGridLayout` for the virtualizing GridView panel `XamlShim/WrapGridPanel.cs`,
`InternalsVisibleTo("XamlShim")`).
- **Built once per pin:** `packaging/build-uno-ui.ps1` builds them (AnyCPU, one dll for both architectures) and puts them
  in a cache, `CACHE\COMMIT\NAME`. It refuses a build that lacks a member of the package's library (`check-members.ps1`: the package's
  other libraries use Uno's internals) or whose changed files lack the notice of the change.
- **Pinned:** `packaging/uno-ui.pin.props` holds the commit, the Uno version and the list of the libraries with their SHA-256. The
  project, the scripts and the workflow all read that list; a third library is a decision of its own.
- **Cache location:** `WexUnoUiCache`, else `WEX_UNO_UI_CACHE`, else `D:\WSL\wex-iso\component-cache\uno-ui`, the
  host's frozen component cache.
- **The build:** `XamlShim.csproj` (target `WexUnoUi`) compiles and publishes with the cached libraries in place of the
  package's. It fails if one is missing, if its hash differs from the pin, or if the build resolves a Uno.UI package
  other than the pinned version.
- **CI:** `packaging/publish-uno-ui.ps1` (PowerShell 7) publishes the reviewed, pinned libraries as this fork's release
  `wex-uno-ui-<Uno version>-<first 8 of the commit>`, with Uno's `License.md` and `THIRD-PARTY-NOTICES.md`,
  `WINEEXPLORER-CHANGES.md` from that commit and microsoft-ui-xaml's MIT licence (`WrapGridLayout` ports its rules);
  the notes name the .NET SDK that built it (`build.txt` beside the cached dll). `-DryRun` only prepares the files.
  The workflow downloads it by that tag and checks its SHA-256 against the pin before the build. A new pin needs its
  release before CI can build it.
- **The release asset is the canonical artifact:** CI, releases and other machines take it (download it into the
  cache), not a rebuild; `build-uno-ui.ps1` is for making a new pin.
- **Releases:** the libraries are precompiled there (`WexPrecompile`, ReadyToRun), so the shipped libraries are other files: `build-release.ps1` checks that they were compiled from the pinned ones, and states in each zip's README and in the release
  notes that they are modified, with the commit.
- **A new Uno version:** rebase the changes on that version's release commit into a new branch, build it, and update
  the pin.

Self-test: `XamlShim.exe --selftest FILE` checks shim rules through the native vtables an application calls (on
Windows and under Wine; one line per check, exit code = failures): the mutable-setter rule below, and that the
`Windows.UI.Composition` wrappers are not activatable.

Rules the shim adds over Uno:

* **Composition** (`ElementCompositionPreview.cs`, `Composition.cs`): `Windows.UI.Composition` objects are wrappers
  over Uno's compositor, handed out only by `ElementCompositionPreview` and the objects it returns; their class
  names are never registered or activated by the shim (they keep activating the system's). A composition object of
  another compositor passed to a shim method fails with `E_INVALIDARG`; an interface a wrapper's class lacks fails
  with `E_NOINTERFACE`. Limit: one compositor per application; an application that mixes Uno's visuals with the
  system's is not supported.
* **Mutable setters** (`MutableSetters.cs`), as on Windows (microsoft-ui-xaml, MIT: `CSetter::SetValue`,
  `StyleCustomWriter`): a `Setter` the application connects (`x:ConnectionId`, the target of an `x:Bind`) keeps a
  writable `Value` after its style is sealed, and the new value reaches the elements under that component whose style
  (or a style it is `BasedOn`) holds it. `Value` of any other sealed setter, and `Property` and `Target` of every
  sealed setter, fail with `E_ACCESSDENIED`. Limit: Windows also treats a setter with `x:Name` and no
  `x:ConnectionId` as mutable; the shim does not mark those yet (an application reaches them only through
  `FindName`).

Third-party: XbfKit 0.4.0 (MIT, github.com/0x5bfa/XbfKit), its source with one change (`XbfKit/README.md`); PriFormat (Apache-2.0,
from github.com/chausner/PriTools, `PriFormat/README.md`), copied unchanged; `XamlShim/Themes/UwpGeneric.xaml`, the
UWP system styles from microsoft-ui-xaml's `generic.xaml` (MIT, `Themes/WinUI-LICENSE.txt`; adapted, see its header);
Selawik 1.01 (OFL-1.1, `XamlShim/Assets/Fonts/Selawik-OFL.txt`), the open metric-compatible stand-in for Segoe UI.
`packaging/` builds a release: `build-release.ps1 -Version X.Y.Z -OutDir DIR` generates, publishes and writes the
release assets (the component zips for win-x64 and win-x86, `TERMS.txt`, `LICENSE.txt`, `NOTICE.txt`, `SHA256SUMS`, `notes.md`), with
`collect_notices.py` (NOTICE.txt from the build's packages plus `packaging/extra-licenses`) and `zipdir.py`;
`adapt_generic.py` regenerates `UwpGeneric.xaml` from upstream's `generic.xaml`.

Releases are made by `.github/workflows/wex-xamlshim-release.yml`, and a release is the files that were tested, not a
second build. Run the workflow by hand with the version: it builds with the pinned .NET SDK, runtime and generated ABI
(`packaging/tools.pin.props`), self-tests both components and keeps the files as the artifact `xamlshim-<version>`; its
summary gives the run id. Download that artifact, check its files against its `SHA256SUMS`, test its archives, and
note the SHA-256 of that downloaded `SHA256SUMS`: compute it from the files that were tested, never copy it from the
run, because a re-run of the build replaces the artifact under the same run id and only this value shows it. Then run
the workflow again within 30 days (the artifact's lifetime) with the same version, `promote_run` = that run id and
`sha256sums` = that SHA-256: it checks the files against both
and, with "publish", creates the release from exactly them at the commit that was built (without "publish" it only
checks). A tag `wex-xamlshim-vX.Y.Z` pushed before at that commit is used and its annotation opens the description;
pushing a tag builds nothing. A published version is never replaced, since WineExplorer setup pins the hashes of its
assets.

The pins do not move by themselves. The component ships the .NET runtime, so a runtime security update reaches users
only when someone moves `global.json` and `packaging/tools.pin.props` (SDK and the runtime it bundles) to the new
patch and a release is cut: whoever cuts a release checks for a newer .NET 10 SDK patch first, and a runtime security
update is a reason for a release of its own. The build fails until both files name the same SDK. The ABI pin moves
with `generate.ps1 -UpdatePin`, in the commit that changes the generator, `WinmdGen/classes.txt` or the metadata.

Status (2026-11-14): an unmodified compiled C++/CX XAML test application (WineExplorer `tests/uwp/xaml/cx-probe`)
runs on Wine x64 through this component: start-up through `CoreApplication.Run` with the real launch arguments,
compiled pages from `resources.pri`, navigation, layout at the CoreWindow's size, `Loaded`, `Click` wiring,
`DispatcherTimer`, `Suspending` and `Resuming`, `Exit`; with the UWP system styles and Selawik its button measures as
on Windows (76x32) and its title within a pixel. Not done: registering the system styles as default styles (Uno
side; the ContentPresenter one is left out meanwhile), `ActualWidth` with a margin at `Loaded` (Uno reports the
desired size), object lifetimes beyond "the framework holds what the application created", most members (each
logs "not implemented" when called). Since 2026-12-06 the Win32 build of the same probe runs through the win-x86
component on WoW64 Wine, registered in the 32-bit registry view.

## Diagnostic switches

Environment variables the shim reads at start; unset, none changes anything. They are user opt-ins and work on
release builds too. Everything they produce goes only to the local log, `%TEMP%\xamlshim.txt` (lab runs copy it as
`shim.txt`); nothing is sent anywhere.

* `XAMLSHIM_TRACE=1`: routine lines (focus at start, draw checks) besides the failures, which are always logged.
* `XAMLSHIM_CALLS=1`: every call into a generated interface, by name.
* `XAMLSHIM_FIRSTCHANCE=1`: every managed exception where it is thrown, with its stack.
* `XAMLSHIM_UNOLOG=Category,Category`: Uno's own log messages of these categories (type names, such as
  `Microsoft.UI.Xaml.Controls.ScrollViewer`), at every level; `XAMLSHIM_UNOLOG_STACK=1` adds the managed stack to each.
  A packaged application started by activation does not see the environment of the script that prepared the run:
  for it, a `unolog.txt` beside `XamlShim.dll` says the same (the categories on its first line, `stack` on the
  second). That file is for lab copies only: `packaging/zipdir.py` refuses to package it, so the release build stops.
* `XAMLSHIM_RENDER=software|opengl|vulkan`: forces Uno's rendering backend.
* `XAMLSHIM_CHECKS=N`: how many draw checks `XAMLSHIM_TRACE` runs (8).
* `XAMLSHIM_HITTEST="x,y;x,y"`, `XAMLSHIM_THEMEKEYS="Key,Key"`, `XAMLSHIM_WATCH="Name,Name"`, `XAMLSHIM_DUMP="Name,Name"`,
  `XAMLSHIM_LATE_TREE=seconds`: what the hit test finds at these points, where these theme resources are defined, the
  visibility of these named elements, a dump of these named elements, the element tree once more that late.
* `XAMLSHIM_PROBE_MEMBERS=Member,Member` (with `XAMLSHIM_PROBE_TYPE` for .NET Native): these members of an
  application object, read through its XAML metadata.
* `XAMLSHIM_SBSDUMP=path`: the pixels a `SoftwareBitmapSource` shows, as a BMP.
* `XAMLSHIM_MANAGEDREFS=1` (x64): reference counting in managed code instead of the native thunks.
