using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FF7_Launcher.Proton;

/// <summary>
/// The Steam edition's config.txt, which the launcher and the game share. The Proton starter
/// only needs the language from it, and writes the accessible launcher's defaults when the
/// file does not exist yet, as the launcher does on its first start.
/// </summary>
internal sealed class GameSettingsFile
{
    internal const string SteamSettingsFolder = "FINAL FANTASY VII Steam Edition";
    internal const string FileName = "config.txt";

    /// <summary>The launcher's value when config.txt has no language line.</summary>
    internal const string LauncherDefaultLanguage = "jp";

    private static readonly string[] Languages = { "jp", "en", "fr", "de", "es" };

    private readonly Func<Size> screenSize;
    private readonly Func<CultureInfo> culture;

    internal GameSettingsFile(string path, Func<Size> screenSize, Func<CultureInfo> culture)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
        this.screenSize = screenSize ?? throw new ArgumentNullException(nameof(screenSize));
        this.culture = culture ?? throw new ArgumentNullException(nameof(culture));
    }

    internal string Path { get; }

    internal static string SteamPath(string localAppData) =>
        System.IO.Path.Combine(localAppData, SteamSettingsFolder, FileName);

    internal struct Size
    {
        internal int Width;
        internal int Height;
    }

    internal struct Result
    {
        internal string Language;
        internal bool Created;
    }

    internal Result EnsureAndReadLanguage()
    {
        bool created = false;
        if (!File.Exists(Path))
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
            File.WriteAllLines(Path, DefaultLines(screenSize(), culture()), new UTF8Encoding(false));
            created = true;
        }

        return new Result { Language = ReadLanguage(File.ReadAllLines(Path, Encoding.UTF8)), Created = created };
    }

    /// <summary>
    /// The language as the launcher reads it: a line of exactly two tab-separated fields,
    /// "language" and its value. The launcher keeps "jp" when there is no such line.
    /// </summary>
    internal static string ReadLanguage(IEnumerable<string> lines)
    {
        string language = LauncherDefaultLanguage;
        foreach (string line in lines)
        {
            string[] fields = line.Split(new[] { '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 2 && fields[0] == "language")
            {
                language = fields[1];
            }
        }

        return language.ToLowerInvariant();
    }

    /// <summary>
    /// The same eight lines the accessible launcher writes on its first start: the screen's
    /// size, the user's interface language when the game has it (English otherwise), full
    /// volume, screen mode 1, display 0 and brightness 50. The launcher takes the largest
    /// display mode; under Proton the current one is what the game will get.
    /// </summary>
    internal static string[] DefaultLines(Size screen, CultureInfo culture)
    {
        string language = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        if (language == "ja")
        {
            language = "jp";
        }
        if (Array.IndexOf(Languages, language) < 0)
        {
            language = "en";
        }

        return new[]
        {
            "width\t\t\t" + screen.Width.ToString(CultureInfo.InvariantCulture),
            "height\t\t\t" + screen.Height.ToString(CultureInfo.InvariantCulture),
            "language\t\t" + language,
            "mastervol\t\t100",
            "bgmvol\t\t\t100",
            "screenmode\t\t1",
            "display\t\t\t0",
            "brightness\t\t50"
        };
    }

    internal static Size PrimaryScreenSize()
    {
        int width = GetSystemMetrics(SystemMetricScreenWidth);
        int height = GetSystemMetrics(SystemMetricScreenHeight);
        return width > 0 && height > 0
            ? new Size { Width = width, Height = height }
            : new Size { Width = 1280, Height = 720 };
    }

    private const int SystemMetricScreenWidth = 0;
    private const int SystemMetricScreenHeight = 1;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
