# <div align="center">O5Dev</div>

<div align="center">

### ⟡ Make out of nothing. ⟡

</div>

<div align="center">

Self-build Linux x64 Unity 6000.3 development target and reference assemblies for the Overlayer v5 ecosystem!

</div>

# 🛠️ Setup

## 📦 From source

> [!IMPORTANT]
> `Builds/`, `Library/`, `Logs/`, and `.dotnet/` are excluded from source control. Build the players locally once before opening or compiling sibling repositories against `O5Dev`.

### Requirements
- **Unity `6000.3.21f1`** with **Linux Build Support** and **Linux IL2CPP Build Support** (pinned in [`ProjectSettings/ProjectVersion.txt`](ProjectSettings/ProjectVersion.txt))
- **[Unity CLI](https://unity.com/install.sh)** (`unity`), **Python 3**, and **.NET SDK**
- Sibling repositories cloned next to `O5Dev` (`Overlayer`, `O5Kit`, and optionally `Overlayer.Module.KeyViewer`, `Overlayer.Module.ADOFAI`, `O5KitTest`)

> [!NOTE]
> Running the IL2CPP target requires a **.NET 6.0** runtime (`x64`). If your system only has newer .NET versions installed, `./o5dev loader il2cpp` (or `./o5dev runtime`) automatically downloads and isolates `.NET 6.0.36` under `.dotnet/`.

### Quick start
1. Build both empty players (`Builds/Mono`, `Builds/IL2CPP`), install MelonLoader `v0.7.3`, stage Mono `UserLibs` (ClearScript V8 `net461` facades), and install `.NET 6.0.36` into `.dotnet/`:
   ```bash
   ./o5dev setup
   ```
2. Run the IL2CPP host once headlessly to generate `Builds/IL2CPP/MelonLoader/Il2CppAssemblies/` (`Il2Cppmscorlib.dll`, `UnityEngine.CoreModule.dll`, `Unity.TextMeshPro.dll`, etc.):
   ```bash
   ./o5dev run il2cpp --headless --quit-after 5
   ```
3. Build and deploy O5Kit + Overlayer to both backends (or just Mono with `./o5dev mod mono`):
   ```bash
   ./o5dev mod all
   ```
4. Launch Overlayer inside the Mono host:
   ```bash
   ./o5dev run mono
   ```

# ⌨️ Usage

### Controls
* **Open/Close Settings Window:** Press <kbd>Ctrl</kbd> + <kbd>`</kbd> on Linux (<kbd>Alt</kbd> + <kbd>`</kbd> on Windows) to toggle Overlayer's UI. Hold for **over 0.4 seconds** to reset the window layout.
* **Toggle Fullscreen:** Press <kbd>Alt</kbd> + <kbd>Enter</kbd> to switch between borderless fullscreen and windowed mode.
* **Hide/Show Diagnostic HUD:** Press <kbd>F12</kbd> inside `O5Dev` to toggle the host overlay (`O5DEV` backend status HUD) so you can inspect Overlayer cleanly.

### CLI Commands
```bash
./o5dev setup                         # build mono + il2cpp players, install MelonLoader & runtimes
./o5dev game [mono|il2cpp|all]        # rebuild empty Unity player(s)
./o5dev loader [mono|il2cpp|all]      # install MelonLoader v0.7.3 (--version latest supported)
./o5dev runtime                       # install local .NET 6.0.36 runtime into .dotnet/
./o5dev mod [mono|il2cpp|all]         # build & deploy O5Kit + Overlayer (--debug for Debug_ML*)
./o5dev run [mono|il2cpp]             # launch player with MelonLoader (--no-loader, --headless, --quit-after N)
./o5dev verify [mono|il2cpp|all]      # run automated in-engine 14-step verification suite (--gui/--headless)
./o5dev doctor                        # check Unity, .NET, players, loaders, interop, Overlayer & .NET 6
./o5dev test                          # run Overlayer unit tests (./test.sh)
python3 -m unittest discover -s tools -p 'test_*.py'   # run o5dev CLI tests
```

In the Unity Editor, use **`O5Dev > Build > Mono`** and **`O5Dev > Build > IL2CPP`**. Both players build the empty [`Assets/Scenes/SampleScene.unity`](Assets/Scenes/SampleScene.unity) scene as `modlist.org` / `O5Dev` `1.0.0` with Legacy + New Input, .NET 4.x API compatibility, Unity Splash Screen disabled, and managed/engine stripping disabled (`stripEngineCode = false`) + [`Assets/link.xml`](Assets/link.xml). Both Mono and IL2CPP build with `BuildOptions.None` (fast startup, no `Development Build` watermark; IL2CPP uses `Il2CppCompilerConfiguration.Release` `-O2`). `./o5dev run` also passes `--melonloader.disablestartscreen` for fast startup.

# 🧩 Project References

All sibling repositories wire their `Directory.Build.example.props` / `Directory.Build.props` or `.csproj` defaults to `../O5Dev/Builds/{Mono,IL2CPP}`:

| Project | Target | Reference Target |
|---------|--------|------------------|
| [Overlayer](https://github.com/modlist-org/Overlayer) | `Release_ML` / `Release_ML_IL2CPP` | `../O5Dev/Builds/Mono` & `../O5Dev/Builds/IL2CPP` |
| [O5Kit](https://github.com/modlist-org/O5Kit) | `Release_Mono` / `Release_IL2CPP` / `O5Kit.Tests` | `../O5Dev/Builds/Mono` & `../O5Dev/Builds/IL2CPP` |
| Overlayer.Module.KeyViewer | `Release` | `../O5Dev/Builds/Mono` + Overlayer-built `O5Kit.{major}.{minor}.dll` |
| [Overlayer.Module.ADOFAI](https://github.com/modlist-org/Overlayer.Module.ADOFAI) | `Release` | `UnityPath` -> `../../O5Dev/Builds/Mono/O5Dev_Data/Managed` |
| O5KitTest | `Release_Mono` / `Release_IL2CPP` | `../O5Dev/Builds/Mono` & `../O5Dev/Builds/IL2CPP` |

> [!NOTE]
> `Overlayer.Module.ADOFAI` depends on ADOFAI-specific assemblies (`SkyHook.Unity.dll`, `Assembly-CSharp.dll`), so keep your real ADOFAI install in its `GamePath` and do not deploy the ADOFAI module into the empty `O5Dev` host.

# 🛠️ What's Included & Notes

- [`Assets/Scenes/SampleScene.unity`](Assets/Scenes/SampleScene.unity) + [`Assets/Scripts/DevHost.cs`](Assets/Scripts/DevHost.cs): Empty scene with a runtime readiness/TMP/tuple check (`O5DEV_READY ...`) and `F12` HUD toggle.
- [`Assets/TextMesh Pro/`](Assets/TextMesh%20Pro): Bundled TMP Essential Resources (`TMP Settings.asset`, `LiberationSans SDF.asset`, `Default Style Sheet.asset`, `EmojiOne`, `Shaders/`).
- [`ProjectSettings/GraphicsSettings.asset`](ProjectSettings/GraphicsSettings.asset): Keeps `TextMeshPro/Mobile/Distance Field`, `TextMeshPro/Distance Field`, `TextMeshPro/Sprite`, and `TextMeshPro/Mobile/Bitmap` in `m_AlwaysIncludedShaders`.
- [`Assets/link.xml`](Assets/link.xml): Preserves `UnityEngine.*` modules and `Unity.TextMeshPro` (`preserve="all"`) so `UnityLinker` keeps full constructors/APIs in IL2CPP `Il2CppAssemblies`.
- [`Assets/Editor/O5DevBuild.cs`](Assets/Editor/O5DevBuild.cs) & [`tools/o5dev.py`](tools/o5dev.py): Batch build scripts, loader/runtime setup, Mono `UserLibs` staging, IL2CPP plugin staging, and diagnostics.
- [`tools/O5DevIl2CppPlugin/`](tools/O5DevIl2CppPlugin): MelonLoader plugin staged into `Builds/IL2CPP/Plugins/O5DevIl2CppPlugin.dll` by `./o5dev loader il2cpp`. Resolves `Il2CppInterop`'s 6 Linux Unity 6 (`6000.3.21f1`, Metadata v39) native hook targets (`Class::Init`, `Class::FromIl2CppType`, `Class::FromName`, `Class::GetFieldDefaultValue`, `GlobalMetadata::GetTypeInfoFromTypeDefinitionIndex`, `GenericMethod::GetMethod`) from `GameAssembly.so` or Unity's separate `O5Dev_BackUpThisFolder_ButDontShipItWithYourGame/GameAssembly.debug` ELF `.symtab` so MelonLoader's `Il2Cpp` support module and mods load cleanly at runtime.

> [!NOTE]
> Both **Mono** (`./o5dev run mono`) and **IL2CPP** (`./o5dev run il2cpp`) hosts build with `BuildOptions.None` (no `Development Build` watermark; IL2CPP uses `Il2CppCompilerConfiguration.Release` `-O2`) and load MelonLoader `v0.7.3` + Overlayer/O5Kit at runtime on Linux Unity `6000.3.21f1`. Keep `Builds/IL2CPP/O5Dev_BackUpThisFolder_ButDontShipItWithYourGame/GameAssembly.debug` alongside the IL2CPP build so `O5DevIl2CppPlugin` can read its `.symtab`.

> [!NOTE]
> Logs are written to `Logs/build-*.log` (Unity builds) and `Builds/<backend>/MelonLoader/Latest.log`. Override the .NET 6 runtime directory with `O5DEV_DOTNET_ROOT` if needed (`DOTNET_MULTILEVEL_LOOKUP=0` and IL2CPP `DOTNET_ReadyToRun=0` are applied automatically by `./o5dev run`).

# ⚖️ Licenses

### O5Dev
- O5Dev is licensed under [GPL-3.0-or-later](LICENCE.md).
- SPDX-License-Identifier: `GPL-3.0-or-later`

### Third-Party Assets & Tooling
- **TextMeshPro Essential Resources** ([`Assets/TextMesh Pro`](Assets/TextMesh%20Pro)): Unity `com.unity.ugui` package resources included so Overlayer/O5Kit TMP rendering works out of the box.
- **MelonLoader, ClearScript V8 `net461` NuGet facades, and .NET 6.0.36 Runtime**: Downloaded locally into gitignored directories (`Builds/`, `.dotnet/`) by `./o5dev setup` / `./o5dev loader` / `./o5dev runtime` and not redistributed in source control.
- Unity Engine / UI assemblies generated in `Builds/` are local build outputs and are not redistributed in source control.

---

> [!NOTE]
> O5Dev is currently under active development!
