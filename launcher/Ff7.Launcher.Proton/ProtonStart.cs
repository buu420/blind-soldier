using System;
using System.IO;

namespace FF7_Launcher.Proton;

/// <summary>What the Proton starter does, with its file system and process work injected.</summary>
internal sealed class ProtonStart
{
    internal const string SteamLauncherName = "FFVII_LAUNCHER.exe";

    internal const int ExitStarted = 0;
    internal const int ExitLaunchFailed = 1;
    internal const int ExitNotThisGame = 2;

    /// <summary>The accessible launcher's Play: BlindSoldierGameLauncher.TryLaunch.</summary>
    internal delegate bool LaunchGame(string root, string language, out string accessibleError);

    private readonly Func<string, string, bool> sameFile;
    private readonly GameSettingsFile settings;
    private readonly LaunchGame launch;
    private readonly Action<string> log;

    internal ProtonStart(Func<string, string, bool> sameFile, GameSettingsFile settings, LaunchGame launch, Action<string> log)
    {
        this.sameFile = sameFile ?? throw new ArgumentNullException(nameof(sameFile));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.launch = launch ?? throw new ArgumentNullException(nameof(launch));
        this.log = log ?? delegate { };
    }

    internal int Run(string root, string[] arguments)
    {
        // The wrapper passes the program Steam started, through drive Z:. Proton runs this
        // program through its own drive for the Steam library (S:), so compare files, not text.
        // Anything else means the launch option belongs to another game: start nothing.
        string steamLauncher = Path.Combine(root, SteamLauncherName);
        if (arguments.Length > 0 && !sameFile(arguments[0], steamLauncher))
        {
            log("Steam started " + arguments[0] + ", which is not " + steamLauncher + ". Nothing was started.");
            return ExitNotThisGame;
        }

        string language;
        try
        {
            GameSettingsFile.Result result = settings.EnsureAndReadLanguage();
            if (result.Created)
            {
                log("No game settings yet; wrote the accessible launcher's defaults to " + settings.Path + ".");
            }
            language = result.Language;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            // The game reads its own settings; only the Japanese argument depends on them here.
            log("Could not read or write " + settings.Path + ": " + error.Message +
                " Starting with the launcher's default language handling.");
            language = GameSettingsFile.LauncherDefaultLanguage;
        }

        log("Starting Final Fantasy VII through the Blind Soldier x64 bootstrap (game language " + language + ").");
        if (launch(root, language, out string accessibleError))
        {
            log("The Blind Soldier bootstrap ended normally.");
            return ExitStarted;
        }

        // There is no window to show this in that a screen reader could reach under Proton,
        // so the log is where it goes. The bootstrap writes its own log beside this one.
        log(accessibleError);
        return ExitLaunchFailed;
    }
}
