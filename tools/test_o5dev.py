import importlib.util
import io
from pathlib import Path
import tarfile
import tempfile
import unittest
from zipfile import ZipFile

SPEC = importlib.util.spec_from_file_location("o5dev", Path(__file__).with_name("o5dev.py"))
o5dev = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(o5dev)


class O5DevTests(unittest.TestCase):
    def test_backend_paths(self):
        self.assertEqual(o5dev.game_dir("mono"), o5dev.BUILDS / "Mono")
        self.assertEqual(o5dev.game_dir("il2cpp"), o5dev.BUILDS / "IL2CPP")
        self.assertEqual(o5dev.selected_backends("all"), ("mono", "il2cpp"))

    def test_il2cpp_loader_uses_il2cpp_game_path(self):
        props = o5dev.mod_properties("il2cpp")
        self.assertIn(f"-p:GamePath={o5dev.game_dir('il2cpp')}", props)
        self.assertIn(f"-p:Il2CppData={o5dev.interop_dir()}", props)

    def test_mono_mod_properties_uses_compat_managed(self):
        props = o5dev.mod_properties("mono")
        self.assertIn(f"-p:ManagedRefPath={o5dev.compat_managed_dir()}", props)

    def test_find_game_managed_supports_root_data_and_managed(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            managed = root / "Sample_Data" / "Managed"
            managed.mkdir(parents=True)
            (managed / "UnityEngine.CoreModule.dll").write_bytes(b"dll")
            self.assertEqual(o5dev.find_game_managed(root), managed)
            self.assertEqual(o5dev.find_game_managed(root / "Sample_Data"), managed)
            self.assertEqual(o5dev.find_game_managed(managed), managed)
            il2 = root / "il2game" / "MelonLoader" / "Il2CppAssemblies"
            il2.mkdir(parents=True)
            (il2 / "UnityEngine.CoreModule.dll").write_bytes(b"dll")
            self.assertEqual(o5dev.find_game_managed(root / "il2game"), il2)

    def test_run_options_follow_backend(self):
        args = o5dev.make_parser().parse_args(["run", "mono", "--no-loader", "--headless"])
        self.assertTrue(args.no_loader)
        self.assertTrue(args.headless)

    def test_extract_rejects_parent_traversal(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "bad.zip"
            with ZipFile(archive, "w") as zipped:
                zipped.writestr("../outside", "bad")
            with self.assertRaises(o5dev.O5DevError):
                o5dev.safe_extract(archive, Path(temp) / "game")

    def test_extract_preserves_executable_mode(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "good.zip"
            with ZipFile(archive, "w") as zipped:
                from zipfile import ZipInfo
                info = ZipInfo("tool")
                info.external_attr = 0o755 << 16
                zipped.writestr(info, "ok")
            destination = Path(temp) / "game"
            o5dev.safe_extract(archive, destination)
            self.assertEqual((destination / "tool").stat().st_mode & 0o777, 0o755)

    def test_copy_nuget_lib_prefers_net461_and_local_cache(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            nuget_root = root / "nuget"
            for tfm, marker in (("netstandard2.0", b"ns20"), ("net461", b"net461")):
                dll = nuget_root / "microsoft.bcl.asyncinterfaces" / "6.0.0" / "lib" / tfm / "Microsoft.Bcl.AsyncInterfaces.dll"
                dll.parent.mkdir(parents=True, exist_ok=True)
                dll.write_bytes(marker)
            dest = root / "UserLibs"
            copied = o5dev.copy_nuget_lib(
                "microsoft.bcl.asyncinterfaces", "6.0.0", "Microsoft.Bcl.AsyncInterfaces.dll", dest, nuget_root=nuget_root
            )
            self.assertEqual(copied.read_bytes(), b"net461")

    def test_copy_nuget_lib_falls_back_to_cached_nupkg_in_tfm_order(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            old_builds = o5dev.BUILDS
            o5dev.BUILDS = root / "Builds"
            try:
                nupkg = o5dev.BUILDS / ".packages" / "sample.pkg" / "1.0.0.nupkg"
                nupkg.parent.mkdir(parents=True, exist_ok=True)
                with ZipFile(nupkg, "w") as zipped:
                    zipped.writestr("lib/netstandard2.0/Sample.dll", b"ns20")
                    zipped.writestr("lib/net461/Sample.dll", b"net461")
                dest = root / "UserLibs"
                copied = o5dev.copy_nuget_lib("Sample.Pkg", "1.0.0", "Sample.dll", dest, nuget_root=root / "empty-nuget")
                self.assertEqual(copied.read_bytes(), b"net461")
            finally:
                o5dev.BUILDS = old_builds

    def test_has_dotnet6_checks_shared_runtime_dir(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            self.assertFalse(o5dev.has_dotnet6(root))
            (root / "shared" / "Microsoft.NETCore.App" / "6.0.36").mkdir(parents=True)
            self.assertTrue(o5dev.has_dotnet6(root))

    def test_il2cpp_plugin_project_exists(self):
        plugin_proj = o5dev.ROOT / "tools" / "O5DevIl2CppPlugin" / "O5DevIl2CppPlugin.csproj"
        self.assertTrue(plugin_proj.is_file())

    def test_verify_mod_project_exists(self):
        verify_proj = o5dev.ROOT / "tools" / "O5DevVerifyMod" / "O5DevVerifyMod.csproj"
        self.assertTrue(verify_proj.is_file())

    def test_analyze_verify_log_passes_clean_log(self):
        log = "[00:00:01] O5DEV_VERIFY_PASS backend=IL2CPP\n"
        self.assertEqual(o5dev.analyze_verify_log(log, 0, "il2cpp"), [])

    def test_analyze_verify_log_catches_errors_and_missing_pass(self):
        log = "[00:00:01] [ERROR] [Overlayer] Tick failed: NullReferenceException\n"
        problems = o5dev.analyze_verify_log(log, 0, "il2cpp")
        self.assertTrue(any("missing" in p for p in problems))
        self.assertTrue(any("[ERROR]" in p for p in problems))

    def test_refs_and_dist_cli_parsing(self):
        parser = o5dev.make_parser()
        refs_args = parser.parse_args(["refs"])
        self.assertEqual(refs_args.command, "refs")
        dist_args = parser.parse_args(["dist", "all", "--out", "/tmp/zips"])
        self.assertEqual(dist_args.command, "dist")
        self.assertEqual(dist_args.backend, "all")
        self.assertEqual(dist_args.out, "/tmp/zips")

    def test_safe_extract_tar_rejects_parent_traversal(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            archive = root / "bad.tar.gz"
            with tarfile.open(archive, "w:gz") as tar:
                info = tarfile.TarInfo("../outside")
                data = b"bad"
                info.size = len(data)
                tar.addfile(info, io.BytesIO(data))
            with self.assertRaises(o5dev.O5DevError):
                o5dev.safe_extract_tar(archive, root / "dotnet")


if __name__ == "__main__":
    unittest.main()
