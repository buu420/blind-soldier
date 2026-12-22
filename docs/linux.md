# Linux (Steam Proton and Steam Deck)

Blind Soldier is a Windows mod. Under Steam's Proton it runs inside Wine. This page covers the
Steam 2026 edition (`ffviinew`, Steam app 3837340) on Linux: how it is installed, how it starts,
how it speaks, and what is not supported. Windows packages and Windows behaviour do not change.

## Summary

- The Accessibility Mod Manager (2.0.17 and newer) installs a separate **Proton package** on
  Linux. `tools/linux/make-proton-package.py` builds it from the release's AMM ZIP; publish it as
  the release's `linuxPackage` (`targetPlatform: proton`) in the catalog.
- For `ffviinew`, set `exeName` to `FFVII_LAUNCHER.exe`, the program Steam starts.
  In `probeRules`, change the existing `fileExists` check for `FFVII_LAUNCHER.exe` to
  `FFVII.exe`. Keep the other checks so the manager still requires both executables
  and the game data on Windows and Linux.
- Steam's Play starts the game with Blind Soldier. There is no launcher window to operate.
- Speech goes through Prism 0.18.3's Linux bridge to the player's screen reader: Orca, or Linda
  (which answers on Orca's D-Bus name), then Speech Dispatcher, then Spiel.
- Only the 64-bit Steam 2026 game is supported. The 2013 edition and 7th Heaven are not.

## How the game starts

Steam starts `FFVII_LAUNCHER.exe`. On Windows the package replaces it with the accessible
launcher, whose Play button runs `Blind-Soldier\Bootstrap\x64\Blind-Soldier-Bootstrap-x64.exe`.
The Proton package does not ship that launcher:

- It is an x86 .NET Framework program, and x86 code has no Prism Linux bridge, so it cannot
  speak under Proton. A screen reader cannot read its window there either.
- It is rebuilt from the stock launcher with the stock launcher's own resources, so it carries
  game material that a Linux package should not redistribute.

Instead, the stock `FFVII_LAUNCHER.exe` stays on disk unchanged, and the package adds
`Blind-Soldier/Proton/Ff7.Launcher.Proton.exe` (source: `launcher/Ff7.Launcher.Proton`). The
manager's launch wrapper (`protonLaunch.launchMode: replaceExecutable`) puts it in the
launcher's place in Steam's command and passes the launcher's own path as the first argument.
The starter:

1. checks that this argument is the `FFVII_LAUNCHER.exe` beside it, comparing files by volume
   serial number and file index (the wrapper passes a `Z:` path; Proton runs the game from `S:`).
   Anything else means the launch option belongs to another game, and nothing starts;
2. reads the game language from `%LOCALAPPDATA%\FINAL FANTASY VII Steam Edition\config.txt`.
   When that file does not exist yet, it writes the accessible launcher's first-start defaults
   (current screen size, the interface language if the game has it, otherwise English, full
   volume, screen mode 1, display 0, brightness 50);
3. runs the x64 bootstrap through the same `BlindSoldierGameLauncher` code as Play
   (`--launch --root --game --launch-id`, plus `--game-arguments jp` for Japanese), and waits
   for the game to end.

It writes what it did to `Blind-Soldier/Logs/Blind-Soldier-Proton.log`. A failure is logged
there and in the bootstrap's own log beside it. No dialog is shown: under Proton a Linux screen
reader could not read it, and Steam would wait for it to close.

To change the game language or resolution, edit `config.txt` in the game's Proton prefix
(`steamapps/compatdata/3837340/pfx/drive_c/users/steamuser/AppData/Local/FINAL FANTASY VII Steam Edition/config.txt`).
Each line is a key, tabs, and a value; the language values are `en`, `fr`, `de`, `es` and `jp`.

## Speech

Prism picks the first backend that starts. Under Wine that is UIA or Wine's SAPI: both accept
text and report success, and no Linux screen reader hears them. Both speakers therefore check
whether they run under Wine (`ntdll` exports `wine_get_version`; Windows never does):

- `Ff7.Accessibility.Reloaded/PrismNativeSpeaker.cs` (shared by the x86 and the Steam 2026 x64 runtime)
- `launcher/Ff7.Launcher.Accessible/FF7_Launcher/PrismNativeSpeaker.cs` (the accessible launcher)

On Windows they call `prism_registry_create_best` exactly as before. Under Wine they ask Prism
for the Orca bridge, then Speech Dispatcher, then Spiel, take the first that is supported and
initializes, and never fall back to the best choice. The log says which:

- `Prism 0.18.3 (x64) initialized. Wine detected: speech uses Prism's Linux bridge Orca.`
- `Wine detected, but none of Prism's Linux bridges (Orca, Speech Dispatcher, Spiel) is available. Registered backends, ...`

If the reader starts after the game, Blind Soldier tries the bridges again on the first
line after Prism reports the change. Move to another menu item to trigger a new line.

### Which Prism

**Prism 0.18.0, which the Windows packages ship, registers no Linux bridge at all.** Under Wine
its registry lists NVDA, PCTalker, ZDSR, BoyPCReader, JAWS, ZoomText, SenseReader, SystemAccess,
WindowEyes, OneCore, SAPI and UIA, and nothing else, with or without the bridge libraries.
(This page said otherwise before 2026-12-21; that was wrong.)

The Proton package therefore replaces the x64 mod's `prism.dll` with official **Prism 0.18.3**
(the same build the Accessibility Mod Manager provisions for other Proton games), puts Prism's
Wine placeholders (`prism_*_bridge.dll`) beside it, and ships the Linux bridges
(`prism_*_bridge.dll.so`) in `Blind-Soldier/Proton/wine`. The manager's launch wrapper adds that
folder to `WINEDLLPATH`. No extra launch options or `linda` setup are needed.

Prism 0.18.3 returns `PrismConfig` version 4, which adds `availability_baseline_callback`
after version 3's fields. Both speakers declare version 4 (36 bytes on x86, 56 on x64) and accept
versions 3 and 4, so the Windows packages' Prism 0.18.0 keeps working: it writes and reads only
its own shorter block. Any other version is refused before `prism_init`. Prism 1.0 keeps the
version 4 layout, so moving to it later is a file swap plus a check of these probes.

The Wine order stays Orca first. Asking for NVDA first under Wine would pick up Prism 1.0's NVDA
backend, which reports success under Wine without a working NVDA.

## What the Proton package contains

`tools/linux/make-proton-package.py` documents this in detail. In short, from the AMM ZIP:

- kept: `Blind-Soldier/` (x64 bootstrap and the private x64 .NET 9 runtime), `Reloaded-II/`
  (without `Loader/X86`), `LICENSES/`, `README-Blind-Soldier.md`;
- left out: `FFVII_LAUNCHER.exe` and its `.config` (the accessible launcher), `launcher_accessibility/`,
  `workingdir/` and `ff7/` (2013 and 7th Heaven), the x86 bootstrap and x86 runtime,
  `Blind-Soldier/Launcher2013`, `Tools`, `Policy`, the `.cmd` files, `portable-manifest.json` and
  `README-PORTABLE.txt`;
- changed: the x64 mod's `prism.dll` (0.18.3) and Prism's placeholders beside it, and
  `Reloaded-II/Loader/X64/DelayInjectHooks.json`. `FFVII.exe` has Steam's DRM, so Reloaded II loads
  mods only after a listed function is called. The Windows list waits for
  `d3d11!D3DKMTWaitForVerticalBlankEvent`, which Proton's `d3d11.dll` (DXVK) does not export, so
  the mod would never load; the Proton list waits for `user32!PeekMessageW`, which the game's
  message loop calls;
- added: the starter, the bridges, Prism 0.18.3's notices in `LICENSES/Prism-0.18.3/`, and this
  page as `Blind-Soldier/LINUX.md`.

There is no `postInstall`: the manager runs no lifecycle scripts under Proton, and the
registry entries the Windows script removes never exist in a Proton prefix. The manager installs
Microsoft's x64 Visual C++ runtime in the prefix itself, because the Reloaded II x64 bootstrapper
imports it. Files are copied with `copyFolder` actions; one `copyFile` per file would pass the
manager's 1 MiB manifest limit.

The script refuses AMM ZIPs whose x64 mod predates this Linux support, Prism ZIPs other than the
pinned v0.18.3 release assets, other games' ZIPs, and any program beyond the bootstrap, the
.NET host, `createdump.exe` and the starter.

## Tests

- `launcher/Ff7.Launcher.Proton.Tests`: the starter's checks (11), run on Windows or under Wine
  Mono. They never start a game or the bootstrap.
- `tools/linux/test_proton_packaging.py`: the package script with small stand-in ZIPs
  (`python3 -m unittest discover -s tools/linux -p "test_*.py"`).
- `PrismLinuxBridgeSelectionTests`, `PrismAbiProbeTests` and the launcher's
  `WineTakesOnlyALinuxBridge` cover the selection and the `PrismConfig` layout.

## Not supported

- **The 2013 edition (`ffviiold`) and 7th Heaven.** They are x86 games. Prism publishes Linux
  bridges for x64 only, and the manager provides Prism bridges and a .NET runtime only for x64
  games.
- **The accessible launcher's settings screens.** On Linux, settings are changed in
  `config.txt` (above).
- **Spoken start errors.** If the bootstrap fails, the reason is in the logs only; the starter
  does not speak.
- **Proton Experimental.** Prism's Wine bridges have crashed in-process under Proton Experimental
  (seen with `experimental-11.0-20261203b`) while working under Proton 11.0. Choose Proton 11.0
  (or newer stable) for the game in Steam's Compatibility settings.
