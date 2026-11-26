# O5Dev Agent Guidelines

- Linux x64 test host for Overlayer/O5Kit development. Do not add game-specific ADOFAI behavior to the empty host.
- Unity version is pinned in `ProjectSettings/ProjectVersion.txt` (`companyName: modlist.org`, `bundleVersion: 1.0.0`, Unity Splash Screen disabled). Both Mono and IL2CPP players build with `BuildOptions.None` (fast startup, no Development watermark), and IL2CPP uses `Il2CppCompilerConfiguration.Release` (`-O2`). `tools/O5DevIl2CppPlugin` (staged into `Builds/IL2CPP/Plugins/O5DevIl2CppPlugin.dll` by `./o5dev loader il2cpp`) resolves `Il2CppInterop`'s 6 Linux Unity 6 targets from `GameAssembly.so` or `O5Dev_BackUpThisFolder_ButDontShipItWithYourGame/GameAssembly.debug` `.symtab`.
- `Assets/TextMesh Pro/` contains TMP Essential Resources, `ProjectSettings/GraphicsSettings.asset` keeps TMP shaders in `m_AlwaysIncludedShaders`, and `Assets/link.xml` preserves Unity/UI/TMP APIs for IL2CPP `Il2CppAssemblies` generation.
- Build players: `./o5dev game all`
- Install MelonLoader (+ Mono `UserLibs` / IL2CPP `O5DevIl2CppPlugin` / local `.NET 6.0.36`): `./o5dev loader all`
- Install local `.NET 6` runtime only: `./o5dev runtime`
- Build/deploy Overlayer: `./o5dev mod mono` or `./o5dev mod il2cpp`
- Refresh Overlayer CI reference assemblies (Mono + IL2CPP): `./o5dev refs`
- Package local Overlayer release zips (Mono + IL2CPP, no publish): `./o5dev dist`
- Check Mono Overlayer + O5Kit binary compatibility against an older Unity game: `./o5dev compat <game-dir>`
- Run host: `./o5dev run mono` / `./o5dev run il2cpp`
- Run full in-engine verification suite (Mono + IL2CPP): `./o5dev verify [mono|il2cpp|all]` (`--gui`/`--headless`)
- Verify CLI helpers: `python3 -m unittest discover -s tools -p 'test_*.py'`
- Verify Overlayer: `./o5dev test`
- Sibling projects (`Overlayer`, `O5Kit`, `Overlayer.Module.KeyViewer`, `Overlayer.Module.ADOFAI` `UnityPath`, `O5KitTest`) reference `O5Dev/Builds/{Mono,IL2CPP}` via `Directory.Build.props` / `.csproj`.
- Keep `Builds/`, `Library/`, `Logs/`, `.dotnet/`, and local runtimes out of source control.
