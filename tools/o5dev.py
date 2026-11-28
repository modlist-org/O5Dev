#!/usr/bin/env python3
"""O5Dev Unity/Overlayer development helper. Standard library only."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import shlex
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parent.parent
BUILDS = ROOT / "Builds"
OVERLAYER = ROOT.parent / "Overlayer"
O5KIT = ROOT.parent / "O5Kit"
GAME_DATA = "O5Dev_Data"
DEFAULT_MELONLOADER = "v0.7.3"
DOTNET6_VERSION = "6.0.36"
DOTNET6_URL = "https://builds.dotnet.microsoft.com/dotnet/Runtime/6.0.36/dotnet-runtime-6.0.36-linux-x64.tar.gz"
DOTNET6_SHA512 = "afb6018fcabec468ccd7ae2f1131d8c9de7f4de7645b8f0c223efbbdbfdc515fb0642a399ebfe372c02044416c4cae463c9c802cd156b9da4181efff0e33ee94"


class O5DevError(RuntimeError):
    pass


def backend_name(backend: str) -> str:
    return "Mono" if backend == "mono" else "IL2CPP"


def game_dir(backend: str) -> Path:
    return BUILDS / backend_name(backend)


def game_exe(backend: str) -> Path:
    return game_dir(backend) / "O5Dev.x86_64"


def interop_dir() -> Path:
    return game_dir("il2cpp") / "MelonLoader" / "Il2CppAssemblies"


def compat_managed_dir() -> Path:
    return game_dir("mono") / "CompatManaged"


def ensure_mono_compat_managed() -> Path:
    src = game_dir("mono") / GAME_DATA / "Managed"
    dst = compat_managed_dir()
    src_core = src / "UnityEngine.CoreModule.dll"
    dst_core = dst / "UnityEngine.CoreModule.dll"
    require_file(src_core, "Run ./o5dev game mono first")
    if dst_core.is_file() and dst_core.stat().st_mtime >= src_core.stat().st_mtime:
        return dst
    genrefs = OVERLAYER / "tool" / "GenRefs" / "GenRefs.csproj"
    require_file(genrefs, "Overlayer must be a sibling directory")
    run_command(["dotnet", "build", str(genrefs), "-c", "Release", "--nologo", "-v", "q"])
    run_command(["dotnet", "run", "--project", str(genrefs), "--no-build", "-c", "Release", "--",
                 "retarget-dir", str(src), str(dst)])
    return dst


def selected_backends(value: str) -> tuple[str, ...]:
    return ("mono", "il2cpp") if value == "all" else (value,)


def require_file(path: Path, hint: str) -> None:
    if not path.is_file():
        raise O5DevError(f"Missing: {path}\n{hint}")


def run_command(args: list[str], **kwargs) -> subprocess.CompletedProcess:
    print("+", shlex.join(str(arg) for arg in args), flush=True)
    return subprocess.run([str(arg) for arg in args], check=True, **kwargs)


def unity_version() -> str:
    version_file = ROOT / "ProjectSettings" / "ProjectVersion.txt"
    require_file(version_file, "Open this directory as a Unity project first")
    for line in version_file.read_text().splitlines():
        if line.startswith("m_EditorVersion:"):
            return line.split(":", 1)[1].strip()
    raise O5DevError("Unity version is missing from ProjectVersion.txt")


def build_game(backend: str) -> None:
    if not shutil.which("unity"):
        raise O5DevError("Unity CLI is required: https://unity.com/install.sh")

    method = "BuildMono" if backend == "mono" else "BuildIL2CPP"
    output = game_exe(backend)
    output.parent.mkdir(parents=True, exist_ok=True)
    log = ROOT / "Logs" / f"build-{backend}.log"
    log.parent.mkdir(exist_ok=True)
    run_command([
        "unity", "build", str(ROOT),
        "--editor-version", unity_version(),
        "--target", "StandaloneLinux64",
        "--execute-method", f"O5Dev.Editor.O5DevBuild.{method}",
        "--output-path", str(output),
        "--log-file", str(log),
        "--allow-dirty-build", "--no-tail", "--non-interactive",
    ])
    require_file(output, f"Unity build did not produce the player; see {log}")


def melonloader_release(version: str) -> tuple[dict, dict]:
    endpoint = "latest" if version == "latest" else f"tags/{version}"
    request = urllib.request.Request(
        f"https://api.github.com/repos/LavaGang/MelonLoader/releases/{endpoint}",
        headers={"Accept": "application/vnd.github+json", "User-Agent": "O5Dev"},
    )
    with urllib.request.urlopen(request) as response:
        release = json.load(response)
    asset = next((item for item in release.get("assets", [])
                  if item.get("name") == "MelonLoader.Linux.x64.zip"), None)
    if asset is None:
        raise O5DevError(f"MelonLoader {version} has no Linux x64 archive")
    return release, asset


def safe_extract(archive: Path, destination: Path) -> None:
    destination = destination.resolve()
    with ZipFile(archive) as zipped:
        for member in zipped.infolist():
            target = (destination / member.filename).resolve()
            if target != destination and destination not in target.parents:
                raise O5DevError(f"Unsafe archive path: {member.filename}")
            mode = member.external_attr >> 16
            if stat.S_ISLNK(mode):
                raise O5DevError(f"Archive links are not accepted: {member.filename}")

        zipped.extractall(destination)
        for member in zipped.infolist():
            mode = member.external_attr >> 16
            target = destination / member.filename
            if member.is_dir() or not mode:
                continue
            target.chmod(mode & 0o777)


def safe_extract_tar(archive: Path, destination: Path) -> None:
    destination = destination.resolve()
    destination.mkdir(parents=True, exist_ok=True)
    with tarfile.open(archive, "r:gz") as tar:
        members = tar.getmembers()
        for member in members:
            if Path(member.name).is_absolute():
                raise O5DevError(f"Unsafe archive path: {member.name}")
            target = (destination / member.name).resolve()
            if target != destination and destination not in target.parents:
                raise O5DevError(f"Unsafe archive path: {member.name}")
            if member.issym() or member.islnk():
                if Path(member.linkname).is_absolute():
                    raise O5DevError(f"Unsafe archive link: {member.name} -> {member.linkname}")
                base = target.parent if member.issym() else destination
                link_target = (base / member.linkname).resolve()
                if link_target != destination and destination not in link_target.parents:
                    raise O5DevError(f"Unsafe archive link: {member.name} -> {member.linkname}")
            elif not (member.isdir() or member.isreg()):
                raise O5DevError(f"Unsupported archive entry: {member.name}")
        if hasattr(tarfile, "data_filter"):
            tar.extractall(destination, filter="data")
        else:
            tar.extractall(destination)


def has_dotnet6(root: Path | None = None) -> bool:
    if root is not None:
        app_dir = root / "shared" / "Microsoft.NETCore.App"
        return app_dir.is_dir() and any(p.is_dir() and p.name.startswith("6.") for p in app_dir.iterdir())

    env_root = os.environ.get("O5DEV_DOTNET_ROOT")
    if env_root and has_dotnet6(Path(env_root)):
        return True
    if has_dotnet6(ROOT / ".dotnet"):
        return True
    if shutil.which("dotnet"):
        result = subprocess.run(["dotnet", "--list-runtimes"], capture_output=True, text=True)
        return any(line.startswith("Microsoft.NETCore.App 6.") for line in result.stdout.splitlines())
    return False


def install_dotnet6(destination: Path | None = None) -> Path:
    target = destination if destination is not None else ROOT / ".dotnet"
    if has_dotnet6(target) and (target / "dotnet").is_file():
        return target

    target.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="o5dev-dotnet-", dir=target.parent) as temp:
        archive = Path(temp) / f"dotnet-runtime-{DOTNET6_VERSION}-linux-x64.tar.gz"
        print(f"Downloading .NET {DOTNET6_VERSION} runtime")
        hasher = hashlib.sha512()
        with urllib.request.urlopen(DOTNET6_URL) as response, archive.open("wb") as output:
            while chunk := response.read(1024 * 64):
                hasher.update(chunk)
                output.write(chunk)
        if hasher.hexdigest() != DOTNET6_SHA512:
            raise O5DevError(".NET 6 runtime archive checksum mismatch")
        safe_extract_tar(archive, target)
    print(f"Installed .NET {DOTNET6_VERSION} runtime -> {target}")
    return target


def install_loader(backends: tuple[str, ...], version: str) -> None:
    release, asset = melonloader_release(version)
    BUILDS.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="o5dev-", dir=BUILDS) as temp:
        archive = Path(temp) / asset["name"]
        print(f"Downloading MelonLoader {release['tag_name']}")
        with urllib.request.urlopen(asset["browser_download_url"]) as response, archive.open("wb") as output:
            shutil.copyfileobj(response, output)

        digest = asset.get("digest", "")
        if digest.startswith("sha256:"):
            actual = hashlib.sha256(archive.read_bytes()).hexdigest()
            if actual != digest[7:]:
                raise O5DevError("MelonLoader archive checksum mismatch")

        for backend in backends:
            require_file(game_exe(backend), f"Run ./o5dev game {backend} first")
            safe_extract(archive, game_dir(backend))
            if backend == "mono":
                stage_mono_userlibs(game_dir(backend))
            else:
                stage_il2cpp_plugin(game_dir(backend))
            print(f"Installed MelonLoader {release['tag_name']} -> {game_dir(backend)}")
    if "il2cpp" in backends and not has_dotnet6():
        install_dotnet6()


def mod_properties(backend: str) -> list[str]:
    # Both projects currently read IL2CPP loader references from GamePath.
    game = game_dir(backend)
    props = [
        f"-p:GamePath={game}",
        f"-p:GameData={GAME_DATA}",
        f"-p:Il2CppPath={game_dir('il2cpp')}",
        f"-p:Il2CppData={interop_dir()}",
    ]
    if backend == "mono":
        props.append(f"-p:ManagedRefPath={compat_managed_dir()}")
    return props


NUGET_MONO_TFMS = ("net461", "net462", "netstandard2.0", "net45")


def default_nuget_root() -> Path:
    configured = os.environ.get("NUGET_PACKAGES")
    return Path(configured) if configured else Path.home() / ".nuget" / "packages"


def copy_nuget_lib(package: str, version: str, dll: str, destination: Path,
                   nuget_root: Path | None = None) -> Path:
    destination.mkdir(parents=True, exist_ok=True)
    target = destination / dll
    cache_root = nuget_root if nuget_root is not None else default_nuget_root()
    package_id = package.lower()
    for tfm in NUGET_MONO_TFMS:
        local = cache_root / package_id / version / "lib" / tfm / dll
        if local.is_file():
            shutil.copy2(local, target)
            return target

    cache = BUILDS / ".packages" / package_id / f"{version}.nupkg"
    if not cache.is_file():
        cache.parent.mkdir(parents=True, exist_ok=True)
        url = f"https://api.nuget.org/v3-flatcontainer/{package_id}/{version}/{package_id}.{version}.nupkg"
        print(f"Downloading {package} {version}")
        with urllib.request.urlopen(url) as response, cache.open("wb") as output:
            shutil.copyfileobj(response, output)

    with ZipFile(cache) as package_zip:
        names = [f"lib/{tfm}/{dll}" for tfm in NUGET_MONO_TFMS]
        source = next((name for name in names if name in package_zip.namelist()), None)
        if source is None:
            raise O5DevError(f"{package} {version} has no compatible {dll}")
        with package_zip.open(source) as input_stream, target.open("wb") as output:
            shutil.copyfileobj(input_stream, output)
    return target


def stage_mono_userlibs(game: Path) -> None:
    user_libs = game / "UserLibs"
    # ClearScript.V8 (net471) requires net461/netstandard2.0 facade binaries on Mono;
    # MelonLoader/net6 ships netstandard2.1 Microsoft.Bcl.AsyncInterfaces which breaks VTable setup.
    copy_nuget_lib("microsoft.bcl.asyncinterfaces", "6.0.0", "Microsoft.Bcl.AsyncInterfaces.dll", user_libs)
    copy_nuget_lib("system.threading.tasks.extensions", "4.5.4", "System.Threading.Tasks.Extensions.dll", user_libs)
    if not (game / GAME_DATA / "Managed" / "System.ValueTuple.dll").is_file():
        # Unity 6 mscorlib already owns ValueTuple; a facade copy creates a second type identity.
        (user_libs / "System.ValueTuple.dll").unlink(missing_ok=True)


def stage_il2cpp_plugin(game: Path) -> None:
    plugin_proj = ROOT / "tools" / "O5DevIl2CppPlugin" / "O5DevIl2CppPlugin.csproj"
    if not plugin_proj.is_file():
        return
    melon_net6 = game / "MelonLoader" / "net6"
    require_file(melon_net6 / "MelonLoader.dll", "Run ./o5dev loader il2cpp first")
    run_command([
        "dotnet", "build", str(plugin_proj),
        "-c", "Release",
        f"-p:MelonNet6={melon_net6}",
        "--nologo", "-v", "q",
    ])
    built = plugin_proj.parent / "bin" / "Release" / "net6.0" / "O5DevIl2CppPlugin.dll"
    require_file(built, f"Expected built plugin at {built}")
    plugins_dir = game / "Plugins"
    plugins_dir.mkdir(parents=True, exist_ok=True)
    shutil.copy2(built, plugins_dir / "O5DevIl2CppPlugin.dll")


def build_mod(backend: str, debug: bool) -> None:
    project = OVERLAYER / "Overlayer" / "Overlayer.csproj"
    require_file(project, "Keep O5Dev, Overlayer and O5Kit as sibling directories")
    require_file(O5KIT / "src" / "O5Kit" / "O5Kit.csproj",
                 "Keep O5Dev, Overlayer and O5Kit as sibling directories")

    if backend == "mono":
        require_file(game_dir(backend) / GAME_DATA / "Managed" / "UnityEngine.CoreModule.dll",
                     "Run ./o5dev game mono first")
        require_file(game_dir(backend) / "MelonLoader" / "net35" / "MelonLoader.dll",
                     "Run ./o5dev loader mono first")
        ensure_mono_compat_managed()
        config = "Debug_ML" if debug else "Release_ML"
    else:
        require_file(interop_dir() / "Il2Cppmscorlib.dll",
                     "Run ./o5dev run il2cpp --headless --quit-after 180 once to generate interop assemblies")
        require_file(game_dir(backend) / "MelonLoader" / "net6" / "MelonLoader.dll",
                     "Run ./o5dev loader il2cpp first")
        config = "Debug_ML_IL2CPP" if debug else "Release_ML_IL2CPP"

    run_command(["dotnet", "build", str(project), "-c", config, *mod_properties(backend)])
    if backend == "mono":
        stage_mono_userlibs(game_dir(backend))
    print(f"Deployed Overlayer -> {game_dir(backend) / 'Mods' / 'Overlayer.dll'}")


def find_game_managed(target: Path) -> Path:
    if (target / "UnityEngine.CoreModule.dll").is_file():
        return target
    if (target / "Managed" / "UnityEngine.CoreModule.dll").is_file():
        return target / "Managed"
    if (target / "MelonLoader" / "Il2CppAssemblies" / "UnityEngine.CoreModule.dll").is_file():
        return target / "MelonLoader" / "Il2CppAssemblies"
    for child in sorted(target.iterdir()) if target.is_dir() else ():
        managed = child / "Managed"
        if child.is_dir() and child.name.endswith("_Data") and (managed / "UnityEngine.CoreModule.dll").is_file():
            return managed
    raise O5DevError(f"Could not find *_Data/Managed or MelonLoader/Il2CppAssemblies under: {target}")


def dotnet6_shared_dir() -> Path | None:
    for root in filter(None, (os.environ.get("O5DEV_DOTNET_ROOT"), str(ROOT / ".dotnet"))):
        base = Path(root) / "shared" / "Microsoft.NETCore.App"
        if base.is_dir():
            versions = sorted((p for p in base.iterdir() if p.is_dir() and p.name.startswith("6.")), reverse=True)
            if versions:
                return versions[0]
    return None


def check_compat(target: Path) -> None:
    managed = find_game_managed(target)
    is_il2cpp = managed.name == "Il2CppAssemblies" or (managed / "Il2Cppmscorlib.dll").is_file()
    game_root = managed.parent.parent
    config = "Release_ML_IL2CPP" if is_il2cpp else "Release_ML"
    build_root = OVERLAYER / ".build" / config / "Overlayer"
    overlayer_dll = build_root / "Mods" / "Overlayer.dll"
    hint_backend = "il2cpp" if is_il2cpp else "mono"
    # O5Kit's file name follows its version (O5Kit.{major}.{minor}.dll).
    o5kit_dlls = sorted((build_root / "UserLibs").glob("O5Kit.*.dll"))
    if len(o5kit_dlls) != 1:
        raise O5DevError(f"Expected one UserLibs/O5Kit.*.dll in {build_root}, found {len(o5kit_dlls)}. Run ./o5dev mod {hint_backend} first")
    o5kit_dll = o5kit_dlls[0]
    require_file(o5kit_dll, f"Run ./o5dev mod {hint_backend} first")
    require_file(overlayer_dll, f"Run ./o5dev mod {hint_backend} first")

    genrefs = OVERLAYER / "tool" / "GenRefs" / "GenRefs.csproj"
    require_file(genrefs, "Overlayer must be a sibling directory")
    run_command(["dotnet", "build", str(genrefs), "-c", "Release", "--nologo", "-v", "q"])

    loader_sub = "net6" if is_il2cpp else "net35"
    search_dirs = [managed]
    ml_dir = game_root / "MelonLoader" / loader_sub
    if ml_dir.is_dir():
        search_dirs.append(ml_dir)
    elif (game_dir(hint_backend) / "MelonLoader" / loader_sub).is_dir():
        search_dirs.append(game_dir(hint_backend) / "MelonLoader" / loader_sub)
    search_dirs.append(build_root / "UserLibs")
    if is_il2cpp:
        net6_dir = dotnet6_shared_dir()
        if net6_dir is not None:
            search_dirs.append(net6_dir)

    for dll in (o5kit_dll, overlayer_dll):
        run_command([
            "dotnet", "run", "--project", str(genrefs), "--no-build", "-c", "Release", "--",
            "check", str(dll), *(str(d) for d in search_dirs),
        ])


def pack_refs() -> None:
    script = OVERLAYER / "tool" / "pack_refs.sh"
    require_file(script, "Overlayer must be a sibling directory")
    require_file(game_dir("mono") / GAME_DATA / "Managed" / "UnityEngine.CoreModule.dll",
                 "Run ./o5dev game mono first")
    require_file(game_dir("mono") / "MelonLoader" / "net35" / "MelonLoader.dll",
                 "Run ./o5dev loader mono first")
    require_file(interop_dir() / "Il2Cppmscorlib.dll",
                 "Run ./o5dev run il2cpp --headless --quit-after 180 once to generate interop assemblies")
    require_file(game_dir("il2cpp") / "MelonLoader" / "net6" / "MelonLoader.dll",
                 "Run ./o5dev loader il2cpp first")
    env = os.environ.copy()
    env["O5DEV_DIR"] = str(ROOT)
    run_command(["bash", str(script)], cwd=OVERLAYER, env=env)


def pack_dist(backend: str, out_dir: str | None) -> None:
    script = OVERLAYER / "tool" / "make_zips.sh"
    require_file(script, "Overlayer must be a sibling directory")
    for target in selected_backends(backend):
        build_mod(target, debug=False)
    flag = f"--{backend}"
    cmd = ["bash", str(script), flag]
    if out_dir:
        cmd.append(str(Path(out_dir).resolve()))
    run_command(cmd, cwd=OVERLAYER)


def run_game(backend: str, no_loader: bool, headless: bool, quit_after: float | None,
             extra: list[str]) -> int:
    executable = game_exe(backend)
    require_file(executable, f"Run ./o5dev game {backend} first")
    game = game_dir(backend)
    env = os.environ.copy()

    dotnet_root: str | None = None
    if env.get("O5DEV_DOTNET_ROOT"):
        dotnet_root = env["O5DEV_DOTNET_ROOT"]
    elif (ROOT / ".dotnet" / "dotnet").is_file():
        dotnet_root = str(ROOT / ".dotnet")

    if dotnet_root:
        env["DOTNET_ROOT"] = dotnet_root
        env["DOTNET_MULTILEVEL_LOOKUP"] = "0"

    if not no_loader:
        require_file(game / "MelonLoader.Bootstrap.so", f"Run ./o5dev loader {backend} first")
        env["LD_LIBRARY_PATH"] = os.pathsep.join(filter(None, [str(game), env.get("LD_LIBRARY_PATH", "")]))
        env["LD_PRELOAD"] = ":".join(filter(None, ["MelonLoader.Bootstrap.so", env.get("LD_PRELOAD", "")]))
        if backend == "il2cpp":
            env.setdefault("DOTNET_ReadyToRun", "0")
            if not has_dotnet6(Path(dotnet_root) if dotnet_root else None):
                env.setdefault("DOTNET_ROLL_FORWARD", "LatestMajor")

    args = [str(executable)]
    if not no_loader and "--melonloader.disablestartscreen" not in extra:
        args.append("--melonloader.disablestartscreen")
    if headless:
        args.extend(["-batchmode", "-nographics"])
    if quit_after is not None:
        args.append(f"--o5dev-quit-after={quit_after:g}")
    args.extend(extra)
    print("+", shlex.join(args), flush=True)
    return subprocess.run(args, cwd=game, env=env).returncode


VERIFY_ERROR_PATTERNS = (
    "[ERROR]",
    "NullReferenceException",
    "InvalidCastException",
    "BadImageFormatException",
    "MethodAccessException",
    "SIGSEGV",
    "SIGABRT",
)


def analyze_verify_log(log_text: str, returncode: int, backend: str) -> list[str]:
    problems: list[str] = []
    if returncode != 0:
        problems.append(f"{backend}: process exited with code {returncode}")
    expected_pass = f"O5DEV_VERIFY_PASS backend={backend_name(backend)}"
    if expected_pass not in log_text:
        problems.append(f"{backend}: missing '{expected_pass}' marker")
    if "O5DEV_VERIFY_FAIL" in log_text:
        problems.append(f"{backend}: reported O5DEV_VERIFY_FAIL")
    for line in log_text.splitlines():
        if any(pat in line for pat in VERIFY_ERROR_PATTERNS):
            problems.append(f"{backend} log: {line.strip()}")
    return problems


def build_verify_mod(backend: str) -> Path:
    proj = ROOT / "tools" / "O5DevVerifyMod" / "O5DevVerifyMod.csproj"
    require_file(proj, "Missing tools/O5DevVerifyMod/O5DevVerifyMod.csproj")
    if backend == "mono":
        ensure_mono_compat_managed()
    config = "Release_IL2CPP" if backend == "il2cpp" else "Release_Mono"
    tfm = "net6.0" if backend == "il2cpp" else "netstandard2.0"
    run_command([
        "dotnet", "build", str(proj),
        "-c", config,
        f"-p:MonoGame={game_dir('mono')}",
        f"-p:Il2CppGame={game_dir('il2cpp')}",
        "--nologo", "-v", "q",
    ], cwd=ROOT)
    built = proj.parent / "bin" / config / tfm / "O5DevVerifyMod.dll"
    require_file(built, f"Expected verify mod at {built}")
    return built


def verify_backend(backend: str, gui: bool | None = None, timeout_sec: int = 90) -> list[str]:
    executable = game_exe(backend)
    require_file(executable, f"Run ./o5dev game {backend} first")
    game = game_dir(backend)
    require_file(game / "MelonLoader.Bootstrap.so", f"Run ./o5dev loader {backend} first")
    require_file(game / "Mods" / "Overlayer.dll", f"Run ./o5dev mod {backend} first")

    built_mod = build_verify_mod(backend)
    staged_mod = game / "Mods" / "O5DevVerifyMod.dll"
    shutil.copy2(built_mod, staged_mod)

    env = os.environ.copy()
    env["O5DEV_VERIFY"] = "1"
    dotnet_root: str | None = None
    if env.get("O5DEV_DOTNET_ROOT"):
        dotnet_root = env["O5DEV_DOTNET_ROOT"]
    elif (ROOT / ".dotnet" / "dotnet").is_file():
        dotnet_root = str(ROOT / ".dotnet")
    if dotnet_root:
        env["DOTNET_ROOT"] = dotnet_root
        env["DOTNET_MULTILEVEL_LOOKUP"] = "0"
    env["LD_LIBRARY_PATH"] = os.pathsep.join(filter(None, [str(game), env.get("LD_LIBRARY_PATH", "")]))
    env["LD_PRELOAD"] = ":".join(filter(None, ["MelonLoader.Bootstrap.so", env.get("LD_PRELOAD", "")]))
    if backend == "il2cpp":
        env.setdefault("DOTNET_ReadyToRun", "0")
        if not has_dotnet6(Path(dotnet_root) if dotnet_root else None):
            env.setdefault("DOTNET_ROLL_FORWARD", "LatestMajor")

    use_gui = gui if gui is not None else bool(os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY"))
    args = [str(executable), "--melonloader.disablestartscreen"]
    if not use_gui:
        args.extend(["-batchmode", "-nographics"])
    args.append(f"--o5dev-quit-after={timeout_sec - 5}")

    log_path = game / "MelonLoader" / "Latest.log"
    try:
        print(f"=== VERIFY {backend_name(backend)} ===", flush=True)
        print("+", shlex.join(args), flush=True)
        try:
            proc = subprocess.run(args, cwd=game, env=env, timeout=timeout_sec)
            rc = proc.returncode
        except subprocess.TimeoutExpired:
            return [f"{backend}: timed out after {timeout_sec}s"]
    finally:
        if staged_mod.exists():
            staged_mod.unlink()

    log_text = log_path.read_text(encoding="utf-8", errors="replace") if log_path.is_file() else ""
    for line in log_text.splitlines():
        if "O5DEV_VERIFY_" in line or "[VERIFY]" in line:
            print(line)
    return analyze_verify_log(log_text, rc, backend)


def doctor() -> None:
    print(f"Project: {ROOT}")
    print(f"Unity: {unity_version()} ({'CLI OK' if shutil.which('unity') else 'CLI missing'})")
    print(f".NET SDK: {shutil.which('dotnet') or 'missing'}")
    for source in (O5KIT, OVERLAYER, ROOT.parent / "Overlayer.Module.ADOFAI"):
        print(f"Source: {source.name}: {'OK' if source.is_dir() else 'missing'}")
    for backend in ("mono", "il2cpp"):
        game = game_dir(backend)
        print(f"{backend_name(backend)} player: {'OK' if game_exe(backend).is_file() else 'missing'}")
        loader = "net35" if backend == "mono" else "net6"
        print(f"{backend_name(backend)} loader: {'OK' if (game / 'MelonLoader' / loader / 'MelonLoader.dll').is_file() else 'missing'}")
        deployed = game / "Mods" / "Overlayer.dll"
        print(f"{backend_name(backend)} Overlayer: {'OK' if deployed.is_file() else 'not deployed'}")
    print(f"IL2CPP interop: {'OK' if (interop_dir() / 'Il2Cppmscorlib.dll').is_file() else 'run IL2CPP once to generate'}")
    il2_plugin = game_dir("il2cpp") / "Plugins" / "O5DevIl2CppPlugin.dll"
    print(f"IL2CPP hook plugin: {'OK' if il2_plugin.is_file() else 'missing (run ./o5dev loader il2cpp)'}")

    env_root = os.environ.get("O5DEV_DOTNET_ROOT")
    if env_root and has_dotnet6(Path(env_root)):
        print(".NET 6 runtime: OK (O5DEV_DOTNET_ROOT)")
    elif has_dotnet6(ROOT / ".dotnet"):
        print(".NET 6 runtime: OK (local .dotnet)")
    elif has_dotnet6():
        print(".NET 6 runtime: OK (system)")
    else:
        print(".NET 6 runtime: missing; run ./o5dev runtime or ./o5dev loader il2cpp")


def make_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="o5dev", description="Overlayer Unity 6 test host")
    commands = parser.add_subparsers(dest="command", required=True)

    game = commands.add_parser("game", help="Build empty Unity players")
    game.add_argument("backend", choices=("mono", "il2cpp", "all"), nargs="?", default="all")

    loader = commands.add_parser("loader", help="Install MelonLoader into built players")
    loader.add_argument("backend", choices=("mono", "il2cpp", "all"), nargs="?", default="all")
    loader.add_argument("--version", default=DEFAULT_MELONLOADER, help="Release tag or 'latest'")

    commands.add_parser("runtime", help="Install local .NET 6 runtime into .dotnet")

    mod = commands.add_parser("mod", help="Build and deploy O5Kit + Overlayer")
    mod.add_argument("backend", choices=("mono", "il2cpp", "all"), nargs="?", default="mono")
    mod.add_argument("--debug", action="store_true")

    run = commands.add_parser("run", help="Run a player with MelonLoader")
    run.add_argument("backend", choices=("mono", "il2cpp"), default="mono", nargs="?")
    run.add_argument("--no-loader", action="store_true")
    run.add_argument("--headless", action="store_true")
    run.add_argument("--quit-after", type=float, metavar="SECONDS")

    setup = commands.add_parser("setup", help="Build both players and install MelonLoader")
    setup.add_argument("--version", default=DEFAULT_MELONLOADER)
    commands.add_parser("doctor", help="Check development environment")
    commands.add_parser("test", help="Run Overlayer unit tests")
    commands.add_parser("refs", help="Refresh Overlayer CI reference assemblies (Mono + IL2CPP) from O5Dev")

    dist = commands.add_parser("dist", help="Build Release Overlayer (Mono + IL2CPP) and package local release zips")
    dist.add_argument("backend", choices=("mono", "il2cpp", "all"), nargs="?", default="all")
    dist.add_argument("--out", help="Output directory for zips (default: Overlayer/dist)")

    compat = commands.add_parser("compat", help="Check Mono Overlayer + O5Kit binary compatibility against another Unity game")
    compat.add_argument("target", help="Game root directory or *_Data/Managed directory")

    verify = commands.add_parser("verify", help="Run in-engine Mono/IL2CPP integration verification suite")
    verify.add_argument("backend", choices=("mono", "il2cpp", "all"), nargs="?", default="all")
    verify_mode = verify.add_mutually_exclusive_group()
    verify_mode.add_argument("--gui", dest="gui", action="store_true", default=None, help="Run with visible window (default when DISPLAY/WAYLAND_DISPLAY is set)")
    verify_mode.add_argument("--headless", dest="gui", action="store_false", help="Force -batchmode -nographics")
    return parser


def main(argv: list[str] | None = None) -> int:
    argv = list(sys.argv[1:] if argv is None else argv)
    extra: list[str] = []
    if argv and argv[0] == "run" and "--" in argv:
        separator = argv.index("--")
        extra = argv[separator + 1:]
        argv = argv[:separator]
    args = make_parser().parse_args(argv)
    try:
        if args.command == "game":
            for backend in selected_backends(args.backend):
                build_game(backend)
        elif args.command == "loader":
            install_loader(selected_backends(args.backend), args.version)
        elif args.command == "runtime":
            install_dotnet6()
        elif args.command == "mod":
            for backend in selected_backends(args.backend):
                build_mod(backend, args.debug)
        elif args.command == "run":
            return run_game(args.backend, args.no_loader, args.headless, args.quit_after, extra)
        elif args.command == "setup":
            for backend in ("mono", "il2cpp"):
                build_game(backend)
            install_loader(("mono", "il2cpp"), args.version)
            doctor()
            print("\nNext: ./o5dev run il2cpp --headless --quit-after 180")
        elif args.command == "doctor":
            doctor()
        elif args.command == "test":
            require_file(OVERLAYER / "test.sh", "Overlayer must be a sibling directory")
            run_command([str(OVERLAYER / "test.sh")], cwd=OVERLAYER)
        elif args.command == "refs":
            pack_refs()
        elif args.command == "dist":
            pack_dist(args.backend, args.out)
        elif args.command == "compat":
            check_compat(Path(args.target))
        elif args.command == "verify":
            all_problems: list[str] = []
            for backend in selected_backends(args.backend):
                all_problems.extend(verify_backend(backend, gui=args.gui))
            if all_problems:
                print("\n=== VERIFY FAILURES ===", file=sys.stderr)
                for p in all_problems[:50]:
                    print(" -", p, file=sys.stderr)
                return 1
            print("\nALL IN-ENGINE VERIFY SUITES PASSED.")
            return 0
        return 0
    except O5DevError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    except subprocess.CalledProcessError as error:
        return error.returncode or 1
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    raise SystemExit(main())
