# Linux (Steam Proton and Steam Deck)

Blind Soldier is a Windows mod. Under Steam's Proton it runs inside Wine. This page records how speech behaves there and what is still missing. Nothing here changes Windows.

## Speech

Prism picks the first backend that starts. Under Wine that is UIA or Wine's SAPI: both accept text, report success, and no Linux screen reader hears them. Prism also has Linux bridges for Orca, Speech Dispatcher and Spiel. Each bridge is a Linux library (`prism_*_bridge.dll.so`) that Wine finds through `WINEDLLPATH`.

Both speakers now check whether they run under Wine (`ntdll` exports `wine_get_version`; Windows never does):

- `Ff7.Accessibility.Reloaded/PrismNativeSpeaker.cs` (shared by the x86 and the Steam 2026 x64 runtime)
- `launcher/Ff7.Launcher.Accessible/FF7_Launcher/PrismNativeSpeaker.cs` (the accessible Steam 2026 launcher)

On Windows they call `prism_registry_create_best` exactly as before. Under Wine they ask Prism for the Orca bridge, then Speech Dispatcher, then Spiel, take the first that is supported at runtime and initializes, and never fall back to the best choice. If none is available the existing "no backend" path runs. The log says which:

- `Prism 0.18.0 (x64) initialized. Wine detected: speech uses Prism's Linux bridge Orca.`
- `Wine detected, but none of Prism's Linux bridges (Orca, Speech Dispatcher, Spiel) is available. Registered backends, ...`

Prism 0.18.0, which Blind Soldier ships, has the Orca and Speech Dispatcher bridges but not Spiel.

## What still blocks Linux players

- **x86 code has no Linux bridges.** Prism publishes its Linux bridges for x64 only (`prism-linux-x64.zip`). The 2013 x86 runtime and the accessible launcher (`FFVII_LAUNCHER.exe`, .NET Framework 4.8, x86) will therefore log that no bridge is available. Before this change they chose UIA or SAPI and were silent anyway.
- **Steam starts `FFVII_LAUNCHER.exe`.** For the Steam 2026 edition Steam's launch entry is `FFVII_LAUNCHER.exe`, and the x64 game only gets Blind Soldier through the launcher's Play action. Under Proton the launcher needs .NET Framework 4.8 (Wine Mono) and cannot speak (see above), so a Linux player cannot use it by ear. A Linux launch path would have to start `Blind-Soldier/Bootstrap/x64/Blind-Soldier-Bootstrap-x64.exe --launch --root <game> --game <game>\FFVII.exe --launch-id <GUID>` directly. That has not been written or tested.
- **The x64 bridges must match Prism 0.18.0.** The official `prism-linux-x64.zip` for v0.18.0 has `prism_orca_bridge.dll.so` and `prism_speech_dispatcher_bridge.dll.so`. Whether Prism 0.18.0 finds them with only `WINEDLLPATH` (0.18.3 also needs a placeholder DLL beside `prism.dll`) has not been tested.

## Accessibility Mod Manager on Linux

Checked against the manager's source (`ProtonWindowsPackageAdapter`, read only) and the 1.0.8 `ffviinew` package. The manager would refuse to adapt it, for these reasons:

1. The package's `postInstall` (`Remove-AmethystRegistryEntries-Automatic.cmd`) is a lifecycle script without a Proton equivalent.
2. Both `prism.dll` files differ from the one Prism build the manager has bridges for (official 0.18.3 x64). The x64 copy is official Prism 0.18.0; the x86 copy is a separate build. Moving to 0.18.3 also changes `PrismConfig` (version 4 adds `availability_baseline_callback`), so it is a code change, not a file swap.
3. Even after adaptation, the manager's launch wrapper looks for the catalog's `FFVII.exe` in Steam's command, which names `FFVII_LAUNCHER.exe`.

The 2013 entry (`ffviiold`) is an x86 game: the manager supplies Prism bridges and the .NET runtime only for x64 games, and its `postInstall` is a PowerShell script.

## Not tested yet

- Nothing has been run in the game under Proton.
- The selection code is covered by `PrismLinuxBridgeSelectionTests` and the launcher test `WineTakesOnlyALinuxBridge`, with fake Prism calls. The Wine branch of `RunningUnderWine` has not been executed.
