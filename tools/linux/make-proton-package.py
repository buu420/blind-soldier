#!/usr/bin/env python3
"""Build the Steam 2026 edition's Proton package from a Blind Soldier AMM ZIP. The AMM ZIP is not changed.

  python3 tools/linux/make-proton-package.py AMM.zip PRISM_WINDOWS_ZIP PRISM_LINUX_ZIP STARTER_DIR [OUT.zip]

AMM.zip            the release's ffviinew-v<version>-amm.zip, built from a source that has Linux
                   support (this script refuses older builds).
PRISM_WINDOWS_ZIP  prism-windows-x64.zip from https://github.com/ethindp/prism/releases/tag/v0.18.3
PRISM_LINUX_ZIP    prism-linux-x64.zip from the same release. Both are checked against their SHA-256.
STARTER_DIR        launcher/Ff7.Launcher.Proton/bin/Release/net48 after
                   dotnet build launcher/Ff7.Launcher.Proton -c Release
OUT.zip            default: the AMM ZIP's name with "-amm.zip" replaced by "-proton.zip".

The Proton package is what the Accessibility Mod Manager installs on Linux (manager 2.0.17 and
newer, unchanged). Publish it as the ffviinew release's "linuxPackage" (targetPlatform "proton")
next to the unchanged Windows package. The catalog's ffviinew exeName must be FFVII_LAUNCHER.exe,
the program Steam starts; see docs/linux.md.

What differs from the AMM ZIP, and why:
- FFVII_LAUNCHER.exe stays the stock launcher. The accessible launcher is a rebuild of it, so it
  is game-derived and not shipped here; it also cannot speak under Proton (x86 has no Prism Linux
  bridge). Ff7.Launcher.Proton.exe takes the launcher's place in Steam's command (protonLaunch
  "replaceExecutable") and runs the x64 bootstrap the way the launcher's Play does.
- Only the Steam 2026 x64 path is shipped: no x86 bootstrap, no x86 .NET runtime, no 2013 or
  7th Heaven launcher files (workingdir/version.dll, ff7/, Launcher2013), no launcher_accessibility,
  and no .cmd or PowerShell tools. The manager runs no lifecycle scripts under Proton, and the
  registry cleanup they do has nothing to clean in a Proton prefix. The Reloaded-II folder is
  kept as it is, so the loader and the mod's configuration are exactly the Windows ones, except
  Loader/X86: its bootstrapper imports the x86 Visual C++ runtime, and the manager would install
  that runtime in the prefix for a loader the 64-bit game never uses. (The x64 bootstrapper's
  Visual C++ runtime is installed by the manager, as for any Proton package that needs it.)
- The x64 mod's prism.dll is official Prism 0.18.3 instead of 0.18.0: 0.18.0 registers no Linux
  bridge. Prism's Wine placeholders sit beside it, and its Linux bridges (*.dll.so) are in
  Blind-Soldier/Proton/wine, which the manager's launch wrapper puts on WINEDLLPATH. Prism's
  notices are in LICENSES/Prism-0.18.3. Windows packages keep Prism 0.18.0.
- Reloaded-II/Loader/X64/DelayInjectHooks.json waits for a function that exists under Proton; see
  DELAY_HOOKS.
- Files are copied with copyFolder actions: the mod has about 6,000 files, and one action per
  file would pass the manager's 1 MiB manifest limit.
"""
import hashlib
import json
import pathlib
import struct
import sys
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parent.parent

STEAM_APP_ID = "3837340"
STEAM_NAME = "FINAL FANTASY VII"
STEAM_EXECUTABLE = "FFVII_LAUNCHER.exe"  # what Steam starts; must equal the catalog exeName
GAME_ID = "ffviinew"

PROTON = "Blind-Soldier/Proton/"
STARTER = "Ff7.Launcher.Proton.exe"
STARTER_FILES = (STARTER, STARTER + ".config")
BRIDGES = PROTON + "wine/"
MOD_X64 = "Reloaded-II/Mods/ff7.accessibility.reloaded/x64/"
PRISM_TARGET = MOD_X64 + "prism.dll"
PRISM_NOTICES = "LICENSES/Prism-0.18.3/"

# Official Prism v0.18.3 release assets (GitHub's published digests, checked 2026-12-21).
PRISM_WINDOWS_SHA256 = "13d3c9d1d524b0737cde261c6468845753e36b6c5c2637e7d26bfb8bf4d8783f"
PRISM_LINUX_SHA256 = "2b3050c89eaa4fb6c452377ec155ec7b71f444b424b547e04da238575d98a31c"
PRISM_DLL = "dynamic/release/bin/prism.dll"
PRISM_WINE = "dynamic/release/wine/"
BRIDGE_NAMES = ("prism_orca_bridge", "prism_speech_dispatcher_bridge", "prism_spiel_bridge")

# FFVII.exe has Steam's DRM, so Reloaded II loads mods only once one of these functions is called.
# The Windows list waits for d3d11!D3DKMTWaitForVerticalBlankEvent. Proton's d3d11.dll is DXVK,
# which does not export it, so the mod never loaded. FFVII.exe imports PeekMessageW and calls it in
# its message loop, which runs only after the DRM has unpacked the game. As on Windows, a single
# hook avoids the race in Reloaded II's DelayInjector while it builds a longer list.
DELAY_HOOKS_PATH = "Reloaded-II/Loader/X64/DelayInjectHooks.json"
DELAY_HOOKS = [{"Name": "user32", "Functions": ["PeekMessageW"]}]

# What the x64 bootstrap checks before it starts the game, plus the runtime it uses.
REQUIRED = (
    "Blind-Soldier/Bootstrap/x64/Blind-Soldier-Bootstrap-x64.exe",
    "Blind-Soldier/Runtime/dotnet/x64/host/fxr/9.0.8/hostfxr.dll",
    "Reloaded-II/portable.txt",
    "Reloaded-II/Loader/X64/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll",
    "Reloaded-II/Loader/X64/Reloaded.Mod.Loader.dll",
    DELAY_HOOKS_PATH,
    "Reloaded-II/Mods/ff7.accessibility.reloaded/ModConfig.json",
    MOD_X64 + "Ff7.Accessibility.Steam2026X64.dll",
    PRISM_TARGET,
    "Reloaded-II/Mods/reloaded.sharedlib.hooks/ModConfig.json",
    "Reloaded-II/Mods/reloaded.sharedlib.hooks/x64/Reloaded.Hooks.ReloadedII.dll",
)
# Text only in mod builds that select a Prism Linux bridge and accept Prism's version 4 config.
MARKERS = {
    MOD_X64 + "Ff7.Accessibility.Steam2026X64.dll": (
        "speech uses Prism's Linux bridge ".encode("utf-16-le"),
        "outside the versions this mod declares".encode("utf-16-le"),
    ),
}
# Copied from the AMM ZIP's files/ (folders end in "/"); everything else is left out.
KEPT = ("Blind-Soldier/", "Reloaded-II/", "LICENSES/", "README-Blind-Soldier.md")
LEFT_OUT = (
    "Blind-Soldier/Bootstrap/x86/", "Blind-Soldier/Runtime/dotnet/x86/", "Blind-Soldier/Launcher2013/",
    "Blind-Soldier/Tools/", "Blind-Soldier/Policy/", "Blind-Soldier/Logs/", "Blind-Soldier/Proton/",
    "Reloaded-II/Loader/X86/",
)
# The only programs the package may hold.
PROGRAMS = (
    "Blind-Soldier/Bootstrap/x64/Blind-Soldier-Bootstrap-x64.exe",
    "Blind-Soldier/Runtime/dotnet/x64/dotnet.exe",
    "Blind-Soldier/Runtime/dotnet/x64/shared/Microsoft.NETCore.App/9.0.8/createdump.exe",
    PROTON + STARTER,
)
# Folders the package copies whole; each becomes one copyFolder action.
FOLDERS = ("Blind-Soldier", "Reloaded-II", "LICENSES")
# Spot checks the manager runs after installing (hashEquals).
VERIFIED = (PROTON + STARTER, PRISM_TARGET, DELAY_HOOKS_PATH, "Blind-Soldier/Bootstrap/x64/Blind-Soldier-Bootstrap-x64.exe",
            MOD_X64 + "Ff7.Accessibility.Steam2026X64.dll") + tuple(BRIDGES + n + ".dll.so" for n in BRIDGE_NAMES)


class PackageError(Exception):
    pass


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def pe_machine(data):
    if data[:2] != b"MZ":
        raise PackageError("not a PE file")
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe + 4] != b"PE\0\0":
        raise PackageError("not a PE file")
    return struct.unpack_from("<H", data, pe + 4)[0]


def prism(windows_zip, linux_zip):
    """prism.dll, the placeholders, the Linux bridges and Prism's notices, from the official release."""
    files = {}
    for path, expected in ((windows_zip, PRISM_WINDOWS_SHA256), (linux_zip, PRISM_LINUX_SHA256)):
        if sha256(pathlib.Path(path).read_bytes()) != expected:
            raise PackageError(f"{path} is not the official Prism v0.18.3 asset (SHA-256 differs).")
    with zipfile.ZipFile(windows_zip) as archive:
        files[PRISM_TARGET] = archive.read(PRISM_DLL)
        for name in archive.namelist():
            if not name.endswith("/") and (name == "NOTICE" or name.startswith("LICENSES/")):
                files[PRISM_NOTICES + "windows/" + name] = archive.read(name)
    with zipfile.ZipFile(linux_zip) as archive:
        for bridge in BRIDGE_NAMES:
            files[BRIDGES + bridge + ".dll.so"] = archive.read(PRISM_WINE + bridge + ".dll.so")
            # Prism 0.18.3 finds a bridge only when this Windows stub sits beside prism.dll.
            files[MOD_X64 + bridge + ".dll"] = archive.read(PRISM_WINE + "placeholders/" + bridge + ".dll")
        for name in archive.namelist():
            if not name.endswith("/") and (name == "NOTICE" or name.startswith("LICENSES/")):
                files[PRISM_NOTICES + "linux/" + name] = archive.read(name)
    if pe_machine(files[PRISM_TARGET]) != 0x8664:
        raise PackageError("The Prism ZIP's prism.dll is not x64.")
    return files


def starter_files(folder):
    folder = pathlib.Path(folder)
    files = {}
    for name in STARTER_FILES:
        if not (folder / name).is_file():
            raise PackageError(f"{folder} lacks {name}. Build launcher/Ff7.Launcher.Proton first.")
        files[PROTON + name] = (folder / name).read_bytes()
    starter = files[PROTON + STARTER]
    if pe_machine(starter) != 0x14C:
        raise PackageError(f"{STARTER} is not a 32-bit (x86) program.")
    if "wrote the accessible launcher's defaults".encode("utf-16-le") not in starter:
        raise PackageError(f"{STARTER} is not the Blind Soldier Proton starter.")
    return files


def kept(path):
    return any(path == k or (k.endswith("/") and path.startswith(k)) for k in KEPT) and \
        not any(path.startswith(o) for o in LEFT_OUT)


def add(target, name, data):
    entry = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
    entry.external_attr = (0o100000 | 0o644) << 16
    target.writestr(entry, data, zipfile.ZIP_DEFLATED)


def add_folder(target, name):
    entry = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
    entry.external_attr = (0o040000 | 0o755) << 16 | 0x10
    target.writestr(entry, b"")


def build(amm_zip, prism_windows_zip, prism_linux_zip, starter_dir, out=None):
    amm_zip = pathlib.Path(amm_zip)
    if not amm_zip.name.endswith("-amm.zip"):
        raise PackageError("Give the AMM ZIP (its name ends in -amm.zip).")
    out = pathlib.Path(out or amm_zip.with_name(amm_zip.name[: -len("-amm.zip")] + "-proton.zip"))

    with zipfile.ZipFile(amm_zip) as source:
        spec = json.loads(source.read("manifest.json").decode("utf-8-sig"))
        if spec.get("gameId") != GAME_ID or not spec.get("modVersion"):
            raise PackageError("This is not a Blind Soldier (ffviinew) AMM ZIP.")
        files, folders = {}, set()
        for entry in source.infolist():
            if not entry.filename.startswith("files/"):
                continue
            path = entry.filename[len("files/"):]
            if not kept(path):
                continue
            if entry.is_dir():
                folders.add(path)
            else:
                files[path] = source.read(entry)
    for path in REQUIRED:
        if path not in files:
            raise PackageError(f"The AMM ZIP lacks {path}.")
    for path, markers in MARKERS.items():
        if not all(marker in files[path] for marker in markers):
            raise PackageError(f"{path} in this ZIP predates Linux support. Build the release from a source with tools/linux.")
    if pe_machine(files[REQUIRED[0]]) != 0x8664:
        raise PackageError("The x64 bootstrap is not an x64 program.")

    files.update(prism(prism_windows_zip, prism_linux_zip))
    files.update(starter_files(starter_dir))
    files[DELAY_HOOKS_PATH] = json.dumps(DELAY_HOOKS, indent=2).encode("utf-8") + b"\n"
    files["Blind-Soldier/LINUX.md"] = (REPO / "docs" / "linux.md").read_bytes()

    for path in files:
        lower = path.lower()
        if lower.endswith(".exe") and path not in PROGRAMS:
            raise PackageError(f"Unexpected program in the package: {path}")
        if lower.endswith((".cmd", ".bat", ".ps1", ".psm1", ".lgp", ".sav", ".ff7", ".log")):
            raise PackageError(f"Unexpected file in the package: {path}")
        if "/" not in path and path not in KEPT:
            raise PackageError(f"Unexpected file in the game folder's root: {path}")
    paths = sorted(files, key=str.lower)
    if len({p.lower() for p in paths}) != len(paths):
        raise PackageError("Two package files differ only in letter case.")

    manifest = {
        "gameId": spec["gameId"],
        "pluginId": spec["pluginId"],
        "modVersion": spec["modVersion"],
        "targetPlatform": "proton",
        "protonLaunch": {
            "steamAppId": STEAM_APP_ID,
            "gameDisplayName": STEAM_NAME,
            "gameExecutable": STEAM_EXECUTABLE,
            "launchMode": "replaceExecutable",
            "launcherPath": PROTON + STARTER,
            "bridgeDirectory": BRIDGES.rstrip("/"),
            "wineDllOverrides": [],
        },
        "installActions": [{"type": "copyFolder", "sourceDir": f, "targetDir": f} for f in FOLDERS] +
                          [{"type": "copyFile", "source": p, "target": p} for p in paths if "/" not in p],
        "dependencies": [],
        "verify": [{"type": "hashEquals", "path": p, "sha256": sha256(files[p])} for p in VERIFIED],
    }
    with zipfile.ZipFile(out, "x", zipfile.ZIP_DEFLATED, compresslevel=6) as target:
        add(target, "manifest.json", json.dumps(manifest, indent=2).encode("utf-8"))
        for folder in sorted(folders - {p.rsplit("/", 1)[0] + "/" for p in paths}, key=str.lower):
            add_folder(target, "files/" + folder)  # empty folders the Windows package also creates
        for path in paths:
            add(target, "files/" + path, files[path])

    with zipfile.ZipFile(out) as check:
        if check.testzip() is not None:
            raise PackageError("The written ZIP is damaged.")
        for rule in manifest["verify"]:
            if sha256(check.read("files/" + rule["path"])) != rule["sha256"]:
                raise PackageError("A written file differs: " + rule["path"])
    return out, manifest, len(paths)


def main(argv):
    if len(argv) not in (5, 6):
        sys.exit(__doc__)
    try:
        out, manifest, count = build(*argv[1:])
    except PackageError as error:
        sys.exit(str(error))
    print(f"{out.name}: {count} files, version {manifest['modVersion']}")
    print(f"{out.name} SHA-256 {hashlib.sha256(out.read_bytes()).hexdigest()}")
    print("Catalog: add it to this release as linuxPackage with targetPlatform \"proton\"; "
          "the ffviinew exeName must be FFVII_LAUNCHER.exe. "
          "Change the launcher fileExists probe to FFVII.exe to keep checking both files.")


if __name__ == "__main__":
    main(sys.argv)
