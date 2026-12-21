using System;
using System.IO;

namespace FF7_Launcher.Proton;

/// <summary>
/// Starts Final Fantasy VII (Steam 2026 edition) with Blind Soldier under Steam's Proton.
/// </summary>
/// <remarks>
/// On Windows the package replaces FFVII_LAUNCHER.exe with the accessible launcher, and its
/// Play button runs Blind-Soldier-Bootstrap-x64.exe. Under Proton the Accessibility Mod
/// Manager installs a separate package that leaves the stock FFVII_LAUNCHER.exe in place.
/// Its launch wrapper replaces FFVII_LAUNCHER.exe in Steam's command with this program and
/// passes the launcher's path as the first argument. This program then does what Play does:
/// it reads the game's language from config.txt (writing the launcher's defaults on a first
/// start), runs the x64 bootstrap with --launch --root --game --launch-id, and waits for the
/// game to end. There is no window to operate: pressing Play in Steam starts the game, and
/// Blind Soldier speaks from inside it. It lives in Blind-Soldier\Proton, two folders below
/// the game folder.
/// </remarks>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", ".."));
        var log = new StartLog(Path.Combine(root, "Blind-Soldier", "Logs", "Blind-Soldier-Proton.log"));
        try
        {
            // Steam starts the launcher in the game folder; the bootstrap is given absolute paths.
            Environment.CurrentDirectory = root;
            var settings = new GameSettingsFile(
                GameSettingsFile.SteamPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                GameSettingsFile.PrimaryScreenSize,
                () => System.Globalization.CultureInfo.CurrentUICulture);
            var launcher = new BlindSoldierGameLauncher();
            var start = new ProtonStart(SameFile.Check, settings, launcher.TryLaunch, log.Write);
            return start.Run(root, args);
        }
        catch (Exception error)
        {
            log.Write("Blind Soldier could not start Final Fantasy VII. " + error);
            return ProtonStart.ExitLaunchFailed;
        }
    }
}
