# O5Dev Agent Guidelines

- Linux x64 test host for Overlayer/O5Kit development. Do not add game-specific ADOFAI behavior to the empty host.
- Unity version is pinned in `ProjectSettings/ProjectVersion.txt` (`companyName: modlist.org`, `bundleVersion: 1.0.0`, Unity Splash Screen disabled). Both players use the same scene: Mono builds with `BuildOptions.None` (fast startup, no Development watermark), while IL2CPP uses `BuildOptions.Development` + `Il2CppCompilerConfiguration.Debug` so `Il2CppAssemblyGenerator` produces `Builds/IL2CPP/MelonLoader/Il2CppAssemblies/` cleanly without hitting `Pass16ScanMethodRefs` crashes on stripped Linux `GameAssembly.so`.
- `Assets/TextMesh Pro/` contains TMP Essential Resources, `ProjectSettings/GraphicsSettings.asset` keeps TMP shaders in `m_AlwaysIncludedShaders`, and `Assets/link.xml` preserves Unity/UI/TMP APIs for IL2CPP `Il2CppAssemblies` generation.
- Build players: `./o5dev game all`
- Install MelonLoader (+ Mono `UserLibs` / local `.NET 6.0.36`): `./o5dev loader all`
- Install local `.NET 6` runtime only: `./o5dev runtime`
- Build/deploy Overlayer: `./o5dev mod mono` or `./o5dev mod il2cpp`
- Run host: `./o5dev run mono` / `./o5dev run il2cpp`
- Verify CLI helpers: `python3 -m unittest discover -s tools -p 'test_*.py'`
- Verify Overlayer: `./o5dev test`
- Sibling projects (`Overlayer`, `O5Kit`, `Overlayer.Module.KeyViewer`, `Overlayer.Module.ADOFAI` `UnityPath`, `O5KitTest`) reference `O5Dev/Builds/{Mono,IL2CPP}` via `Directory.Build.props` / `.csproj`.
- Keep `Builds/`, `Library/`, `Logs/`, `.dotnet/`, and local runtimes out of source control.
