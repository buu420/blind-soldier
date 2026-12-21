"""Checks for make-proton-package.py with small stand-in ZIPs (no game, mod or Prism files needed).

  python3 -m unittest discover -s tools/linux -p "test_*.py"
"""
import hashlib
import importlib.util
import json
import pathlib
import struct
import tempfile
import unittest
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("make_proton_package", HERE / "make-proton-package.py")
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)

X86, X64 = 0x14C, 0x8664


def pe(machine, text=b""):
    """The smallest file pe_machine accepts: an MZ header pointing at a PE signature."""
    data = bytearray(b"MZ" + b"\0" * 0x3A + struct.pack("<I", 0x40) + b"PE\0\0" + struct.pack("<HH", machine, 0))
    return bytes(data) + text


MOD_DLL = pe(X64, "Wine detected: speech uses Prism's Linux bridge ".encode("utf-16-le") +
             "outside the versions this mod declares".encode("utf-16-le"))
STARTER = pe(X86, "wrote the accessible launcher's defaults".encode("utf-16-le"))


def amm_files(mod_dll=MOD_DLL):
    files = {path: b"payload" for path in tool.REQUIRED}
    files.update({
        "Blind-Soldier/Bootstrap/x64/Blind-Soldier-Bootstrap-x64.exe": pe(X64),
        tool.MOD_X64 + "Ff7.Accessibility.Steam2026X64.dll": mod_dll,
        tool.PRISM_TARGET: pe(X64, b"prism 0.18.0"),
        "Blind-Soldier/Runtime/dotnet/x64/dotnet.exe": pe(X64),
        "Blind-Soldier/Bootstrap/x86/Blind-Soldier-Bootstrap-x86.exe": pe(X86),
        "Blind-Soldier/Runtime/dotnet/x86/dotnet.exe": pe(X86),
        "Blind-Soldier/Launcher2013/bundle/FF7_Launcher.exe": pe(X86),
        "Blind-Soldier/Tools/Remove-AmethystRegistryEntries-Automatic.cmd": b"@echo off",
        "Blind-Soldier/Policy/BlindSoldier.ExternalOwnership.psm1": b"# policy",
        "Reloaded-II/Mods/ff7.accessibility.reloaded/x86/prism.dll": pe(X86, b"x86 prism"),
        "Reloaded-II/Loader/X86/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll": pe(X86),
        "FFVII_LAUNCHER.exe": pe(X86, b"accessible launcher"),
        "FFVII_LAUNCHER.exe.config": b"<configuration/>",
        "launcher_accessibility/native/prism.dll": pe(X86),
        "workingdir/version.dll": pe(X86),
        "ff7/workingdir/version.dll": pe(X86),
        "Install-2013-Accessible-Launcher.cmd": b"@echo off",
        "portable-manifest.json": b"{}",
        "README-PORTABLE.txt": b"portable",
        "README-Blind-Soldier.md": b"# Blind Soldier",
        "LICENSES/THIRD-PARTY-NOTICES.md": b"notices",
    })
    return files


class Fixture:
    def __init__(self, folder, files=None, game_id="ffviinew"):
        self.folder = pathlib.Path(folder)
        self.amm = self.folder / "ffviinew-v9.9.9-amm.zip"
        with zipfile.ZipFile(self.amm, "w") as archive:
            manifest = {"gameId": game_id, "pluginId": "buu420", "modVersion": "9.9.9", "targetPlatform": "windows",
                        "postInstall": {"executable": "files/Blind-Soldier/Tools/Remove-AmethystRegistryEntries-Automatic.cmd"}}
            archive.writestr("manifest.json", json.dumps(manifest))
            archive.writestr("files/Reloaded-II/Apps/", b"")
            for path, data in (files or amm_files()).items():
                archive.writestr("files/" + path, data)

        self.prism_windows = self.folder / "prism-windows-x64.zip"
        with zipfile.ZipFile(self.prism_windows, "w") as archive:
            archive.writestr(tool.PRISM_DLL, pe(X64, b"prism 0.18.3"))
            archive.writestr("dynamic/release/bin/tolk.dll", pe(X64, b"not shipped"))
            archive.writestr("NOTICE", b"Prism notice")
            archive.writestr("LICENSES/prism/mpl-2.0.txt", b"MPL-2.0")
        self.prism_linux = self.folder / "prism-linux-x64.zip"
        with zipfile.ZipFile(self.prism_linux, "w") as archive:
            for bridge in tool.BRIDGE_NAMES:
                archive.writestr(tool.PRISM_WINE + bridge + ".dll.so", b"\x7fELF " + bridge.encode())
                archive.writestr(tool.PRISM_WINE + "placeholders/" + bridge + ".dll", pe(X64, bridge.encode()))
            archive.writestr("NOTICE", b"Prism notice")
            archive.writestr("LICENSES/prism/mpl-2.0.txt", b"MPL-2.0")
        tool.PRISM_WINDOWS_SHA256 = hashlib.sha256(self.prism_windows.read_bytes()).hexdigest()
        tool.PRISM_LINUX_SHA256 = hashlib.sha256(self.prism_linux.read_bytes()).hexdigest()

        self.starter = self.folder / "starter"
        self.starter.mkdir()
        (self.starter / tool.STARTER).write_bytes(STARTER)
        (self.starter / (tool.STARTER + ".config")).write_bytes(b"<configuration/>")

    def build(self):
        return tool.build(self.amm, self.prism_windows, self.prism_linux, self.starter)


class ProtonPackageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.saved = (tool.PRISM_WINDOWS_SHA256, tool.PRISM_LINUX_SHA256)

    def tearDown(self):
        tool.PRISM_WINDOWS_SHA256, tool.PRISM_LINUX_SHA256 = self.saved
        self.temp.cleanup()

    def built(self, fixture=None):
        fixture = fixture or Fixture(self.temp.name)
        out, manifest, _ = fixture.build()
        with zipfile.ZipFile(out) as archive:
            names = set(archive.namelist())
            stored = json.loads(archive.read("manifest.json"))
            contents = {name: archive.read(name) for name in names if not name.endswith("/")}
        return out, manifest, stored, names, contents

    def test_manifest_is_a_proton_package_for_the_unchanged_manager(self):
        out, manifest, stored, _, _ = self.built()
        self.assertEqual(manifest, stored)
        self.assertEqual("ffviinew-v9.9.9-proton.zip", out.name)
        self.assertEqual("proton", stored["targetPlatform"])
        self.assertEqual({
            "steamAppId": "3837340", "gameDisplayName": "FINAL FANTASY VII",
            "gameExecutable": "FFVII_LAUNCHER.exe", "launchMode": "replaceExecutable",
            "launcherPath": "Blind-Soldier/Proton/Ff7.Launcher.Proton.exe",
            "bridgeDirectory": "Blind-Soldier/Proton/wine", "wineDllOverrides": [],
        }, stored["protonLaunch"])
        # The manager refuses lifecycle scripts in Proton packages.
        for key in ("preInstall", "postInstall", "preUninstall", "postUninstall"):
            self.assertNotIn(key, stored)
        self.assertLess(len(json.dumps(stored).encode()), 1024 * 1024)

    def test_actions_copy_whole_folders_and_root_files(self):
        _, _, stored, names, _ = self.built()
        actions = stored["installActions"]
        self.assertEqual({"copyFolder", "copyFile"}, {a["type"] for a in actions})
        for action in actions:
            if action["type"] == "copyFolder":
                self.assertEqual(action["sourceDir"], action["targetDir"])
                self.assertTrue(any(n.startswith("files/" + action["sourceDir"] + "/") for n in names))
            else:
                self.assertIn("files/" + action["source"], names)
        self.assertEqual(["README-Blind-Soldier.md"], [a["target"] for a in actions if a["type"] == "copyFile"])

    def test_windows_only_and_game_derived_files_are_left_out(self):
        _, _, _, names, _ = self.built()
        for path in ("FFVII_LAUNCHER.exe", "FFVII_LAUNCHER.exe.config", "launcher_accessibility/native/prism.dll",
                     "workingdir/version.dll", "ff7/workingdir/version.dll", "Install-2013-Accessible-Launcher.cmd",
                     "portable-manifest.json", "README-PORTABLE.txt",
                     "Blind-Soldier/Bootstrap/x86/Blind-Soldier-Bootstrap-x86.exe",
                     "Blind-Soldier/Runtime/dotnet/x86/dotnet.exe", "Blind-Soldier/Launcher2013/bundle/FF7_Launcher.exe",
                     "Blind-Soldier/Tools/Remove-AmethystRegistryEntries-Automatic.cmd",
                     "Blind-Soldier/Policy/BlindSoldier.ExternalOwnership.psm1",
                     "Reloaded-II/Loader/X86/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll"):
            self.assertNotIn("files/" + path, names, path)
        self.assertFalse(any("tolk" in n.lower() for n in names))
        self.assertIn("files/Reloaded-II/Apps/", names)

    def test_x64_prism_is_0_18_3_with_placeholders_bridges_and_notices(self):
        _, _, _, names, contents = self.built()
        self.assertTrue(contents["files/" + tool.PRISM_TARGET].endswith(b"prism 0.18.3"))
        for bridge in tool.BRIDGE_NAMES:
            self.assertIn("files/" + tool.MOD_X64 + bridge + ".dll", names)
            self.assertIn("files/Blind-Soldier/Proton/wine/" + bridge + ".dll.so", names)
        for side in ("windows", "linux"):
            self.assertIn(f"files/LICENSES/Prism-0.18.3/{side}/NOTICE", names)
            self.assertIn(f"files/LICENSES/Prism-0.18.3/{side}/LICENSES/prism/mpl-2.0.txt", names)
        # The x86 copy is not loaded by the 2026 game and stays as shipped.
        self.assertTrue(contents["files/Reloaded-II/Mods/ff7.accessibility.reloaded/x86/prism.dll"].endswith(b"x86 prism"))

    def test_starter_and_linux_notes_are_added_and_verified(self):
        _, manifest, _, names, contents = self.built()
        self.assertEqual(STARTER, contents["files/Blind-Soldier/Proton/Ff7.Launcher.Proton.exe"])
        self.assertIn("files/Blind-Soldier/LINUX.md", names)
        verified = {rule["path"]: rule["sha256"] for rule in manifest["verify"]}
        self.assertEqual(hashlib.sha256(STARTER).hexdigest(), verified["Blind-Soldier/Proton/Ff7.Launcher.Proton.exe"])
        self.assertIn(tool.PRISM_TARGET, verified)

    def test_old_mod_builds_are_refused(self):
        files = amm_files(pe(X64, "speech uses Prism's Linux bridge ".encode("utf-16-le")))
        with self.assertRaisesRegex(tool.PackageError, "predates Linux support"):
            Fixture(self.temp.name, files).build()

    def test_the_loader_waits_for_a_function_proton_has(self):
        fixture = Fixture(self.temp.name)
        out, _, _ = fixture.build()
        with zipfile.ZipFile(out) as archive:
            hooks = json.loads(archive.read("files/" + tool.DELAY_HOOKS_PATH))
        self.assertEqual([{"Name": "user32", "Functions": ["PeekMessageW"]}], hooks)
        with zipfile.ZipFile(fixture.amm) as archive:  # the Windows package is not changed
            self.assertEqual(b"payload", archive.read("files/" + tool.DELAY_HOOKS_PATH))

    def test_other_games_are_refused(self):
        with self.assertRaisesRegex(tool.PackageError, "not a Blind Soldier"):
            Fixture(self.temp.name, game_id="ffviiold").build()

    def test_a_missing_bootstrap_file_is_refused(self):
        files = amm_files()
        del files["Reloaded-II/Loader/X64/Reloaded.Mod.Loader.dll"]
        with self.assertRaisesRegex(tool.PackageError, "lacks Reloaded-II/Loader/X64/Reloaded.Mod.Loader.dll"):
            Fixture(self.temp.name, files).build()

    def test_an_unexpected_program_is_refused(self):
        files = amm_files()
        files["Reloaded-II/Tools/helper.exe"] = pe(X64)
        with self.assertRaisesRegex(tool.PackageError, "Unexpected program"):
            Fixture(self.temp.name, files).build()

    def test_prism_other_than_the_pinned_release_is_refused(self):
        fixture = Fixture(self.temp.name)
        tool.PRISM_LINUX_SHA256 = "0" * 64
        with self.assertRaisesRegex(tool.PackageError, "not the official Prism v0.18.3"):
            fixture.build()

    def test_a_starter_that_is_not_ours_is_refused(self):
        fixture = Fixture(self.temp.name)
        (fixture.starter / tool.STARTER).write_bytes(pe(X86, b"something else"))
        with self.assertRaisesRegex(tool.PackageError, "not the Blind Soldier Proton starter"):
            fixture.build()

    def test_the_real_pins_match_the_v0_18_3_release(self):
        self.assertEqual("13d3c9d1d524b0737cde261c6468845753e36b6c5c2637e7d26bfb8bf4d8783f", self.saved[0])
        self.assertEqual("2b3050c89eaa4fb6c452377ec155ec7b71f444b424b547e04da238575d98a31c", self.saved[1])


if __name__ == "__main__":
    unittest.main()
