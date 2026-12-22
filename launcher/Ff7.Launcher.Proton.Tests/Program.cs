using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using FF7_Launcher;
using FF7_Launcher.Proton;

/// <summary>
/// Checks for the Proton starter. They run on Windows and under Wine Mono; nothing here starts
/// a game or the bootstrap.
/// </summary>
internal static class Program
{
    private static int failures;

    private static int Main()
    {
        Run("a launch option for another game starts nothing", AnotherGameStartsNothing);
        Run("Steam's FFVII_LAUNCHER.exe starts the bootstrap with the game's language", SteamsLauncherStartsTheBootstrap);
        Run("a start without Steam's argument still starts the bootstrap", StartWithoutArgumentStillStarts);
        Run("a first start writes the accessible launcher's defaults", FirstStartWritesLauncherDefaults);
        Run("an existing config.txt is never rewritten", ExistingSettingsAreKept);
        Run("the language is read the way the launcher reads it", LanguageIsReadLikeTheLauncher);
        Run("unreadable settings fall back to the launcher's default language", UnreadableSettingsFallBack);
        Run("a failed bootstrap is logged and reported in the exit code", FailedBootstrapIsLogged);
        Run("Play's own launcher builds the bootstrap command", PlaysLauncherBuildsTheBootstrapCommand);
        Run("Japanese adds the game's jp argument", JapaneseAddsTheGameArgument);
        Run("file identity: the same file under two names matches, another file does not", FileIdentity);

        Console.WriteLine(failures == 0 ? "All Proton starter tests passed." : failures + " Proton starter test(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    private static void AnotherGameStartsNothing()
    {
        using (var game = new GameFolder())
        {
            var launches = new List<string>();
            var log = new List<string>();
            var start = game.Start((a, b) => false, launches, log, launchSucceeds: true);
            AssertEqual(ProtonStart.ExitNotThisGame, start.Run(game.Root, new[] { @"Z:\elsewhere\FFVIII_LAUNCHER.exe" }));
            AssertEqual(0, launches.Count);
            AssertFalse(File.Exists(game.Settings), "settings must not be touched for another game");
            AssertTrue(log.Any(line => line.Contains("Nothing was started")));
        }
    }

    private static void SteamsLauncherStartsTheBootstrap()
    {
        using (var game = new GameFolder())
        {
            game.WriteSettings("width\t\t\t1920", "language\t\tfr");
            var launches = new List<string>();
            string compared = null;
            var start = game.Start((a, b) => { compared = a + "|" + b; return true; }, launches, new List<string>(), true);
            AssertEqual(ProtonStart.ExitStarted, start.Run(game.Root, new[] { @"Z:\steam\FFVII_LAUNCHER.exe" }));
            AssertEqual(@"Z:\steam\FFVII_LAUNCHER.exe|" + Path.Combine(game.Root, "FFVII_LAUNCHER.exe"), compared);
            AssertEqual(game.Root + "|fr", launches.Single());
        }
    }

    private static void StartWithoutArgumentStillStarts()
    {
        using (var game = new GameFolder())
        {
            game.WriteSettings("language\t\ten");
            var launches = new List<string>();
            var start = game.Start((a, b) => throw new InvalidOperationException("no comparison without an argument"),
                launches, new List<string>(), true);
            AssertEqual(ProtonStart.ExitStarted, start.Run(game.Root, new string[0]));
            AssertEqual(game.Root + "|en", launches.Single());
        }
    }

    private static void FirstStartWritesLauncherDefaults()
    {
        using (var game = new GameFolder())
        {
            var launches = new List<string>();
            var log = new List<string>();
            var start = game.Start((a, b) => true, launches, log, true, new CultureInfo("de-DE"));
            AssertEqual(ProtonStart.ExitStarted, start.Run(game.Root, new[] { "launcher" }));
            AssertEqual(string.Join("\n", new[]
            {
                "width\t\t\t1280", "height\t\t\t800", "language\t\tde", "mastervol\t\t100",
                "bgmvol\t\t\t100", "screenmode\t\t1", "display\t\t\t0", "brightness\t\t50"
            }), string.Join("\n", File.ReadAllLines(game.Settings)));
            // No byte order mark: the launcher writes plain UTF-8.
            AssertEqual((byte)'w', File.ReadAllBytes(game.Settings)[0]);
            AssertEqual(game.Root + "|de", launches.Single());
            AssertTrue(log.Any(line => line.Contains("wrote the accessible launcher's defaults")));

            AssertEqual("language\t\tjp", GameSettingsFile.DefaultLines(new GameSettingsFile.Size(), new CultureInfo("ja-JP"))[2]);
            AssertEqual("language\t\ten", GameSettingsFile.DefaultLines(new GameSettingsFile.Size(), new CultureInfo("it-IT"))[2]);
            AssertEqual("language\t\tes", GameSettingsFile.DefaultLines(new GameSettingsFile.Size(), new CultureInfo("es-MX"))[2]);
        }
    }

    private static void ExistingSettingsAreKept()
    {
        using (var game = new GameFolder())
        {
            game.WriteSettings("width\t\t\t640", "language\t\tes", "brightness\t\t10");
            byte[] before = File.ReadAllBytes(game.Settings);
            var log = new List<string>();
            game.Start((a, b) => true, new List<string>(), log, true).Run(game.Root, new string[0]);
            AssertTrue(before.SequenceEqual(File.ReadAllBytes(game.Settings)), "config.txt unchanged");
            AssertFalse(log.Any(line => line.Contains("defaults")), "no defaults written");
        }
    }

    private static void LanguageIsReadLikeTheLauncher()
    {
        AssertEqual("jp", GameSettingsFile.ReadLanguage(new[] { "width\t\t\t800" }));
        AssertEqual("en", GameSettingsFile.ReadLanguage(new[] { "language\t\tEN" }));
        AssertEqual("fr", GameSettingsFile.ReadLanguage(new[] { "language\t\ten", "language\t\tfr" }));
        AssertEqual("jp", GameSettingsFile.ReadLanguage(new[] { "language en", "language\t\ten\textra" }));
    }

    private static void UnreadableSettingsFallBack()
    {
        using (var game = new GameFolder())
        {
            // A folder where config.txt should be: reading and writing both fail.
            Directory.CreateDirectory(game.Settings);
            var launches = new List<string>();
            var log = new List<string>();
            AssertEqual(ProtonStart.ExitStarted, game.Start((a, b) => true, launches, log, true).Run(game.Root, new string[0]));
            AssertEqual(game.Root + "|jp", launches.Single());
            AssertTrue(log.Any(line => line.Contains("Could not read or write")));
        }
    }

    private static void FailedBootstrapIsLogged()
    {
        using (var game = new GameFolder())
        {
            game.WriteSettings("language\t\ten");
            var log = new List<string>();
            AssertEqual(ProtonStart.ExitLaunchFailed,
                game.Start((a, b) => true, new List<string>(), log, launchSucceeds: false).Run(game.Root, new string[0]));
            AssertEqual("bootstrap failed for the test", log.Last());
        }
    }

    private static void PlaysLauncherBuildsTheBootstrapCommand()
    {
        using (var game = new GameFolder())
        {
            game.CreateGameFiles();
            game.WriteSettings("language\t\ten");
            var runner = new RecordingRunner(0);
            var launcher = new BlindSoldierGameLauncher(runner, () => new Guid("11111111-2222-3333-4444-555555555555"));
            var start = new ProtonStart((a, b) => true, game.SettingsFile(), launcher.TryLaunch, delegate { });
            AssertEqual(ProtonStart.ExitStarted, start.Run(game.Root, new[] { "launcher" }));
            ProcessStartInfo info = runner.Started.Single();
            AssertEqual(Path.Combine(game.Root, @"Blind-Soldier\Bootstrap\x64\Blind-Soldier-Bootstrap-x64.exe"), info.FileName);
            AssertEqual("--launch --root \"" + game.Root + "\" --game \"" + Path.Combine(game.Root, "FFVII.exe") +
                "\" --launch-id 11111111-2222-3333-4444-555555555555", info.Arguments);
            AssertEqual(game.Root, info.WorkingDirectory);
        }
    }

    private static void JapaneseAddsTheGameArgument()
    {
        using (var game = new GameFolder())
        {
            game.CreateGameFiles();
            game.WriteSettings("language\t\tjp");
            var runner = new RecordingRunner(0);
            var launcher = new BlindSoldierGameLauncher(runner, Guid.NewGuid);
            new ProtonStart((a, b) => true, game.SettingsFile(), launcher.TryLaunch, delegate { }).Run(game.Root, new string[0]);
            AssertTrue(runner.Started.Single().Arguments.EndsWith(" --game-arguments jp"), "jp argument");
        }
    }

    private static void FileIdentity()
    {
        using (var game = new GameFolder())
        {
            string first = Path.Combine(game.Root, "FFVII_LAUNCHER.exe");
            string other = Path.Combine(game.Root, "other.exe");
            string link = Path.Combine(game.Root, "link.exe");
            File.WriteAllText(first, "launcher");
            File.WriteAllText(other, "launcher");
            AssertTrue(SameFile.Check(first, first.ToUpperInvariant()), "same path in other case");
            AssertFalse(SameFile.Check(first, other), "another file with the same content");
            AssertFalse(SameFile.Check(first, Path.Combine(game.Root, "missing.exe")), "a missing file");
            AssertFalse(SameFile.Check(Path.Combine(game.Root, "missing.exe"), Path.Combine(game.Root, "MISSING.exe")), "the same missing file");
            // A hard link is one file under two names, as Z:\... and S:\... are under Proton.
            AssertTrue(CreateHardLinkW(link, first, IntPtr.Zero), "hard link created");
            AssertTrue(SameFile.Check(link, first), "two names for one file");
        }
    }

    private sealed class GameFolder : IDisposable
    {
        internal GameFolder()
        {
            Root = Path.Combine(Path.GetTempPath(), "BlindSoldier-ProtonStart-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Settings = GameSettingsFile.SteamPath(Path.Combine(Root, "AppData-Local"));
        }

        internal string Root { get; }

        internal string Settings { get; }

        internal void WriteSettings(params string[] lines)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Settings));
            File.WriteAllLines(Settings, lines);
        }

        internal void CreateGameFiles()
        {
            File.WriteAllText(Path.Combine(Root, "FFVII.exe"), "stand-in");
            string bootstrap = Path.Combine(Root, @"Blind-Soldier\Bootstrap\x64\Blind-Soldier-Bootstrap-x64.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(bootstrap));
            File.WriteAllText(bootstrap, "stand-in");
        }

        internal GameSettingsFile SettingsFile(CultureInfo culture = null) =>
            new GameSettingsFile(Settings, () => new GameSettingsFile.Size { Width = 1280, Height = 800 },
                () => culture ?? new CultureInfo("en-US"));

        internal ProtonStart Start(Func<string, string, bool> sameFile, List<string> launches, List<string> log,
            bool launchSucceeds, CultureInfo culture = null)
        {
            ProtonStart.LaunchGame launch = (string root, string language, out string error) =>
            {
                launches.Add(root + "|" + language);
                error = launchSucceeds ? string.Empty : "bootstrap failed for the test";
                return launchSucceeds;
            };
            return new ProtonStart(sameFile, SettingsFile(culture), launch, log.Add);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class RecordingRunner : IGameProcessRunner
    {
        private readonly int exitCode;

        internal RecordingRunner(int exitCode)
        {
            this.exitCode = exitCode;
        }

        internal List<ProcessStartInfo> Started { get; } = new List<ProcessStartInfo>();

        public int Run(ProcessStartInfo startInfo)
        {
            Started.Add(startInfo);
            return exitCode;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr securityAttributes);

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine("PASS: " + name);
        }
        catch (Exception error)
        {
            failures++;
            Console.WriteLine("FAIL: " + name);
            Console.WriteLine(error);
        }
    }

    private static void AssertEqual<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException("Expected '" + expected + "' but was '" + actual + "'.");
        }
    }

    private static void AssertTrue(bool value, string what = "condition")
    {
        if (!value)
        {
            throw new InvalidOperationException("Expected true: " + what);
        }
    }

    private static void AssertFalse(bool value, string what = "condition")
    {
        if (value)
        {
            throw new InvalidOperationException("Expected false: " + what);
        }
    }
}
