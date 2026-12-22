using Ff7.Accessibility.Reloaded;

/// <summary>
/// Backend selection on Windows and under Wine (Steam Proton on Linux and the Steam Deck).
/// </summary>
/// <remarks>
/// On Windows the mod must keep Prism's own best choice. Under Wine that choice is UIA or Wine's
/// SAPI, which accept text and stay silent on Linux, so the mod may only take one of Prism's
/// Linux bridges, in Prism's order, and must never fall back to create_best. Compiled into both
/// runtimes' test projects. Uses fake Prism calls, so it needs neither prism.dll nor a reader.
/// </remarks>
internal static class PrismLinuxBridgeSelectionTests
{
    private const ulong Orca = 0x10AA1FC05A17F96C;
    private const ulong SpeechDispatcher = 0xE3D6F895D949EBFE;
    private const ulong Spiel = 0x478B44F14AD3D89C;

    public static void Run()
    {
        WindowsKeepsPrismsBestChoice();
        WineTakesTheFirstAvailableBridgeInPrismOrder();
        WineSkipsUnsupportedAndFailedBridgesAndFreesThem();
        WineNeverFallsBackToBestChoice();
        WineDetectionMatchesThisProcess();
        ReaderStartedAfterLaunchRecoversOnNextLine();
    }

    private static void WindowsKeepsPrismsBestChoice()
    {
        var prism = new FakePrism();
        var backend = PrismNativeSpeaker.CreateBackend(1, underWine: false, prism.Factory);
        AssertEqual((nint)100, backend, "Windows backend comes from create_best");
        AssertEqual("best", string.Join(",", prism.Calls), "Windows asks Prism for its best choice only");
    }

    private static void WineTakesTheFirstAvailableBridgeInPrismOrder()
    {
        var prism = new FakePrism();
        prism.Supported.Add(Orca);
        prism.Supported.Add(SpeechDispatcher);
        var backend = PrismNativeSpeaker.CreateBackend(1, underWine: true, prism.Factory);
        AssertEqual(prism.HandleFor(Orca), backend, "Wine takes Orca first");
        AssertEqual($"create:{Orca:X},features,initialize", string.Join(",", prism.Calls),
            "a bridge created by id is checked and initialized, and nothing else is tried");
    }

    private static void WineSkipsUnsupportedAndFailedBridgesAndFreesThem()
    {
        var prism = new FakePrism();
        prism.Supported.Add(SpeechDispatcher);
        prism.Supported.Add(Spiel);
        prism.InitializeResults[SpeechDispatcher] = (PrismError)16; // PRISM_ERROR_BACKEND_NOT_AVAILABLE
        prism.InitializeResults[Spiel] = PrismNativeSpeaker.AlreadyInitialized;
        var backend = PrismNativeSpeaker.CreateBackend(1, underWine: true, prism.Factory);
        AssertEqual(prism.HandleFor(Spiel), backend, "already-initialized Spiel is accepted");
        AssertEqual(
            $"create:{Orca:X},features,free,create:{SpeechDispatcher:X},features,initialize,free," +
            $"create:{Spiel:X},features,initialize",
            string.Join(",", prism.Calls),
            "unsupported and failed bridges are freed before the next is tried");
    }

    private static void WineNeverFallsBackToBestChoice()
    {
        var prism = new FakePrism { RegisteredIds = [Orca, SpeechDispatcher] };
        var backend = PrismNativeSpeaker.CreateBackend(1, underWine: true, prism.Factory);
        AssertEqual((nint)0, backend, "no bridge means no backend under Wine");
        AssertEqual(false, prism.Calls.Contains("best"), "Wine never uses create_best");
    }

    private static void ReaderStartedAfterLaunchRecoversOnNextLine()
    {
        var prism = new FakePrism { RegisteredIds = [Orca] };
        var outputs = 0;
        var shutdowns = 0;
        using (var speaker = new PrismNativeSpeaker(_ => { }, 1, true, prism.Factory,
            (backend, _, _) =>
            {
                AssertEqual(prism.HandleFor(Orca), backend, "late reader receives the line");
                outputs++;
                return PrismError.Ok;
            }, _ => shutdowns++))
        {
            AssertEqual(false, speaker.Speak("Before reader"), "unavailable speech stays retryable");
            var attempts = prism.Calls.Count;
            prism.Supported.Add(Orca);
            speaker.OnAvailabilityChanged(0, Orca, 0, true);
            AssertEqual(attempts, prism.Calls.Count, "the callback does no backend work");
            AssertEqual(true, speaker.Speak("Menu"), "first line after reader starts");
            AssertEqual(true, speaker.Speak("Confirm"), "subsequent line uses the same bridge");
            AssertEqual(2, outputs, "no lost or duplicated lines");
            AssertEqual(1, prism.Calls.Count(c => c == "initialize"), "opens the bridge once");
            AssertEqual(false, prism.Calls.Contains("best"), "no silent Windows fallback");
        }
        AssertEqual(2, prism.Calls.Count(c => c == "free"), "frees failed and active candidates once");
        AssertEqual(1, shutdowns, "closes the context once");
    }

    private static void WineDetectionMatchesThisProcess()
    {
        // The test host itself is either on Windows or under Wine; the answer must match ntdll.
        var expected = System.Runtime.InteropServices.NativeLibrary.TryLoad("ntdll.dll", out var ntdll) &&
            System.Runtime.InteropServices.NativeLibrary.TryGetExport(ntdll, "wine_get_version", out _);
        AssertEqual(expected, PrismNativeSpeaker.RunningUnderWine(), "Wine detection");
    }

    private sealed class FakePrism
    {
        public List<string> Calls { get; } = [];
        public HashSet<ulong> Supported { get; } = [];
        public Dictionary<ulong, PrismError> InitializeResults { get; } = [];
        public ulong[] RegisteredIds { get; init; } = [Orca, SpeechDispatcher, Spiel];
        private readonly Dictionary<nint, ulong> ids = [];

        public nint HandleFor(ulong id) => (nint)(200 + Array.IndexOf(RegisteredIds, id));

        public PrismBackendFactory Factory => new(
            createBest: _ => { Calls.Add("best"); return 100; },
            createById: (_, id) =>
            {
                if (Array.IndexOf(RegisteredIds, id) < 0)
                {
                    return 0;
                }

                Calls.Add($"create:{id:X}");
                var handle = HandleFor(id);
                ids[handle] = id;
                return handle;
            },
            getFeatures: backend =>
            {
                Calls.Add("features");
                return Supported.Contains(ids[backend]) ? PrismNativeSpeaker.BackendIsSupportedAtRuntime : 0;
            },
            initialize: backend =>
            {
                Calls.Add("initialize");
                return InitializeResults.TryGetValue(ids[backend], out var result) ? result : PrismError.Ok;
            },
            free: _ => Calls.Add("free"),
            name: handle => ids[handle].ToString("X"));
    }

    private static void AssertEqual<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{what}: expected {expected}, got {actual}.");
        }
    }
}
