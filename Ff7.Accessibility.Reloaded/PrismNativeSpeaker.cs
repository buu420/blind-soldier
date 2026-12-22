using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Ff7.Accessibility.Reloaded;

internal sealed class PrismNativeSpeaker : IDisposable
{
    private readonly Action<string> log;
    private readonly Func<nint, nint, bool, PrismError> output;
    private readonly PrismBackendIsSpeaking isSpeaking;
    private readonly Action<nint> shutdown;
    private readonly object backendSync = new();
    private nint context;
    private nint backend;
    private bool available;

    // Set for contexts that create and own their backends, including while the first
    // reader is still starting. A borrowed test handle has no factory and is never freed.
    private PrismBackendFactory? ownedFactory;

    /// <summary>
    /// Held for as long as the Prism context lives. Prism keeps a raw function pointer to this
    /// delegate, which does not count as a reference, so dropping it would leave the poll thread
    /// calling into collected memory.
    /// </summary>
    private PrismAvailabilityCallback? availabilityCallback;

    /// <summary>
    /// Set from Prism's poll thread when a screen reader starts or stops, and cleared on the next
    /// line spoken. The player is the one who knows they switched readers; the mod only has to
    /// stop insisting on the reader that was running at launch.
    /// </summary>
    private volatile bool screenReadersChanged;

    /// <summary>What changed, for the log line written when the selection is revisited.</summary>
    private volatile string? lastAvailabilityChange;

    /// <summary>
    /// True when the game runs under Wine, which is how Steam's Proton runs it on Linux and the
    /// Steam Deck. Decided once: the process cannot move between Windows and Wine.
    /// </summary>
    private readonly bool runningUnderWine;

    public PrismNativeSpeaker(Action<string> log)
    {
        this.log = log;
        output = Prism.prism_backend_output;
        isSpeaking = Prism.prism_backend_is_speaking;
        shutdown = Prism.prism_shutdown;
        runningUnderWine = RunningUnderWine();
        TryInitialize();
    }

    /// <summary>
    /// Prism's backend ids for its Linux bridges, in Prism's own priority order. Under Wine,
    /// Prism's best choice is UIA or Wine's SAPI: both accept text and report success, and no
    /// Linux screen reader hears either. Only these bridges reach Orca, Speech Dispatcher or
    /// Spiel on the Linux desktop. The values are PRISM_BACKEND_ORCA,
    /// PRISM_BACKEND_SPEECH_DISPATCHER and PRISM_BACKEND_SPIEL from prism.h, unchanged since
    /// 0.17.
    /// </summary>
    internal static readonly ulong[] LinuxBridgeIds =
    [
        0x10AA1FC05A17F96C, // Orca
        0xE3D6F895D949EBFE, // Speech Dispatcher
        0x478B44F14AD3D89C  // Spiel
    ];

    private const string LinuxBridgeNames = "Orca, Speech Dispatcher, Spiel";

    /// <summary>PRISM_BACKEND_IS_SUPPORTED_AT_RUNTIME from prism_backend_get_features.</summary>
    internal const ulong BackendIsSupportedAtRuntime = 1;

    /// <summary>PRISM_ERROR_ALREADY_INITIALIZED, which also means the backend is ready.</summary>
    internal const PrismError AlreadyInitialized = (PrismError)15;

    /// <summary>
    /// Wine and Proton export wine_get_version from ntdll; Windows never has. So on Windows
    /// this is always false and backend selection is exactly what it was before.
    /// </summary>
    internal static bool RunningUnderWine()
    {
        try
        {
            return NativeLibrary.TryLoad("ntdll.dll", out var ntdll) &&
                NativeLibrary.TryGetExport(ntdll, "wine_get_version", out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates the backend the mod speaks through. On Windows this is Prism's best choice, as
    /// it always was. Under Wine it is the first of Prism's Linux bridges that is supported at
    /// runtime and initializes, or none: settling for UIA or SAPI there would report success
    /// and stay silent, which is worse than the logged "no backend" path.
    /// </summary>
    internal static nint CreateBackend(nint context, bool underWine, PrismBackendFactory prism)
    {
        if (!underWine)
        {
            return prism.CreateBest(context);
        }

        foreach (var id in LinuxBridgeIds)
        {
            var candidate = prism.CreateById(context, id);
            if (candidate == 0)
            {
                // Not registered in this Prism build (0.18.0 has no Spiel), or not creatable.
                continue;
            }

            // Unlike create_best, a backend created by id is not initialized yet.
            if ((prism.GetFeatures(candidate) & BackendIsSupportedAtRuntime) != 0)
            {
                var opened = prism.Initialize(candidate);
                if (opened == PrismError.Ok || opened == AlreadyInitialized)
                {
                    return candidate;
                }
            }

            prism.Free(candidate);
        }

        return 0;
    }

    internal PrismNativeSpeaker(
        Action<string> log,
        nint context,
        nint backend,
        Func<nint, nint, bool, PrismError> output,
        Action<nint> shutdown)
        : this(
            log,
            context,
            backend,
            output,
            static (nint _, out bool speaking) =>
            {
                speaking = false;
                return (PrismError)(-1);
            },
            shutdown)
    {
    }

    internal PrismNativeSpeaker(
        Action<string> log,
        nint context,
        nint backend,
        Func<nint, nint, bool, PrismError> output,
        PrismBackendIsSpeaking isSpeaking,
        Action<nint> shutdown)
    {
        this.log = log;
        this.context = context;
        this.backend = backend;
        this.output = output;
        this.isSpeaking = isSpeaking;
        this.shutdown = shutdown;
        available = backend != 0;
    }

    internal PrismNativeSpeaker(Action<string> log, nint context, bool underWine,
        PrismBackendFactory factory, Func<nint, nint, bool, PrismError> output, Action<nint> shutdown)
        : this(log, context, 0, output, shutdown)
    {
        runningUnderWine = underWine;
        SelectInitialBackend(factory);
    }

    private void SelectInitialBackend(PrismBackendFactory factory)
    {
        // Keep the factory even if no reader is available yet. A later availability
        // notification must let the next Speak try again on the calling thread.
        ownedFactory = factory;
        backend = CreateBackend(context, runningUnderWine, factory);
        available = backend != 0;
    }

    /// <summary>
    /// The PRISM_CONFIG_VERSION that <see cref="PrismConfig"/> is declared for.
    /// </summary>
    /// <remarks>
    /// Prism's header undertakes to increment this whenever a field is added to or removed from
    /// the struct, and it has: 1, then 2 when the struct was cut back to the version byte alone,
    /// then 3 when the registry and availability fields arrived, then 4 when Prism 0.18.3 appended
    /// availability_baseline_callback (Prism 1.0 keeps version 4). Whoever brings the DLL forward
    /// moves this and the struct together. The launcher carries the same constant beside its own
    /// copy of the struct, and PrismAbiContract.psm1 holds both copies to one layout.
    ///
    /// <para>An older Prism is still accepted: version 3 (Prism 0.18.0, which the Windows packages
    /// ship) writes its shorter block into the start of this one and reads only that much back.
    /// The Linux (Proton) package ships Prism 0.18.3, because 0.18.0 registers no Linux bridge at
    /// all. A version above this one is refused before prism_init.</para>
    /// </remarks>
    internal const byte SupportedPrismConfigVersion = 4;

    /// <summary>The oldest PRISM_CONFIG_VERSION whose fields <see cref="PrismConfig"/> starts with.</summary>
    internal const byte OldestPrismConfigVersion = 3;

    /// <summary>True when this declaration can carry the config block Prism reported.</summary>
    internal static bool AcceptsPrismConfigVersion(byte version) =>
        version >= OldestPrismConfigVersion && version <= SupportedPrismConfigVersion;

    /// <summary>
    /// Round-trips <see cref="PrismConfig"/> through prism.dll using the same DllImport
    /// declarations <see cref="TryInitialize"/> speaks through, and stops before backend
    /// selection.
    /// </summary>
    /// <remarks>
    /// A test seam; nothing in the mod's startup path calls it. Unlike <see cref="TryInitialize"/>
    /// it leaves the availability callback null, so prism_init starts no poll thread, and it never
    /// reaches prism_registry_create_best, where Prism loads screen readers and audio. That keeps
    /// it honest on a build machine with neither. What it proves is the one thing the static
    /// layout guard cannot: that this declaration matches the binary this runtime actually ships.
    /// </remarks>
    internal static PrismAbiProbeResult ProbeAbi()
    {
        var result = new PrismAbiProbeResult
        {
            PointerSize = nint.Size,
            ConfigSize = Marshal.SizeOf<PrismConfig>()
        };

        var config = Prism.prism_config_init();
        result.ConfigVersion = config.Version;

        var context = Prism.prism_init(ref config);
        result.ContextCreated = context != 0;
        if (context != 0)
        {
            Prism.prism_shutdown(context);
            result.ShutdownCompleted = true;
        }

        result.Library = DescribeLibrary();

        // Which file answered. The declaration has to be proved against the DLL this runtime
        // ships, not whichever prism.dll was first on the search path.
        using var current = Process.GetCurrentProcess();
        foreach (ProcessModule module in current.Modules)
        {
            if (string.Equals(module.ModuleName, "prism.dll", StringComparison.OrdinalIgnoreCase))
            {
                result.ModulePath = module.FileName;
                break;
            }
        }

        return result;
    }

    public bool Speak(string text, bool interrupt = true)
    {
        lock (backendSync)
        {
            ReselectIfScreenReadersChanged();

            if (!available || backend == 0)
            {
                return false;
            }

            // Keep native text and page identities untouched. Echo-S's speaker
            // decoration is removed only from the bytes delivered to the reader.
            var bytes = Encoding.UTF8.GetBytes(WithoutSpeakerDecoration(text) + "\0");
            unsafe
            {
                fixed (byte* pText = bytes)
                {
                    var result = output(backend, (nint)pText, interrupt);
                    if (result != PrismError.Ok)
                    {
                        log($"Prism output failed: {PrismErrorToString(result)}");
                        return false;
                    }

                    return true;
                }
            }
        }
    }

    public bool TryIsSpeaking(out bool speaking)
    {
        speaking = false;
        lock (backendSync)
        {
            if (!available || backend == 0)
            {
                return false;
            }

            try
            {
                return isSpeaking(backend, out speaking) == PrismError.Ok;
            }
            catch (EntryPointNotFoundException)
            {
                speaking = false;
                return false;
            }
        }
    }

    private static string WithoutSpeakerDecoration(string text)
    {
        if (text.Length < 3 || text[0] != '≠' || !char.IsLetter(text[1])) return text;
        var quote = text.IndexOfAny(['“', '「', '『', '"', '„', '«']);
        if (quote < 2) return text;
        var name = text[1..quote].TrimEnd();
        return name.Length is > 0 and <= 40 && name.All(ch => char.IsLetterOrDigit(ch) ||
            char.IsWhiteSpace(ch) || ch is '\'' or '-' or '.' or '_' or '!' or '?' or ':')
            ? text[1..] : text;
    }

    public void Dispose()
    {
        lock (backendSync)
        {
            available = false;
            if (backend != 0)
            {
                ownedFactory?.Free(backend);
            }
            ownedFactory = null;

            if (context != 0)
            {
                // Shutting the context down joins the poll thread, so no further callback can be
                // in flight once this returns. Only then is it safe to drop the delegate.
                shutdown(context);
                context = 0;
            }

            availabilityCallback = null;
            backend = 0;
        }
    }

    private void TryInitialize()
    {
        try
        {
            var config = Prism.prism_config_init();
            if (!AcceptsPrismConfigVersion(config.Version))
            {
                log($"Prism initialization refused: the library's config version {config.Version} is " +
                    $"outside the versions this mod declares ({OldestPrismConfigVersion} to {SupportedPrismConfigVersion}).");
                return;
            }

            // Ask Prism to watch which screen readers are running. Without this the mod picks a
            // backend at launch and keeps it forever, so a player who starts the game before
            // their reader, or switches readers mid-session, gets silence until they restart.
            // Zero means Prism's own default for each of these: a one second base interval and
            // two agreeing samples before a change is believed. The backoff lets a long quiet
            // stretch stop waking the machine, and collapses back to the base interval the
            // moment anything moves.
            availabilityCallback = OnAvailabilityChanged;
            config.AvailabilityCallback = Marshal.GetFunctionPointerForDelegate(availabilityCallback);
            config.AvailabilityPollIntervalMs = 0;
            config.AvailabilityDebounceSamples = 0;
            config.AvailabilityBackoffMaxMs = 8000;
            config.AvailabilityAutoPowerManage = true;

            context = Prism.prism_init(ref config);
            if (context == 0)
            {
                availabilityCallback = null;
                log("Prism initialization returned null.");
                return;
            }

            // Prism walks its registry in descending priority order and returns the first
            // backend that initializes, so a reader that is not running is skipped rather than
            // selected. Whichever screen reader the player actually has is the one that answers.
            // Under Wine (Steam Proton on Linux) only Prism's Linux bridges are asked for; see
            // CreateBackend.
            SelectInitialBackend(PrismBackendFactory.Native);
            if (backend == 0)
            {
                log(runningUnderWine
                    ? $"Wine detected, but none of Prism's Linux bridges ({LinuxBridgeNames}) is available. {DescribeRegistry()}"
                    : $"Prism did not find a usable backend. {DescribeRegistry()}");
                return;
            }

            var name = PrismBackendFactory.Native.Name(backend) ?? "<unknown>";

            // Which Prism, and which architecture. The last time a player reported silence it
            // took a disassembler to establish which build they were running, because the DLL
            // carries no version resource and the two runtimes ship different copies.
            log(runningUnderWine
                ? $"Prism {DescribeLibrary()} initialized. Wine detected: speech uses Prism's Linux bridge {name}."
                : $"Prism {DescribeLibrary()} initialized. Backend: {name}");
        }
        catch (Exception ex)
        {
            log($"Prism initialization failed: {ex}");
        }
    }

    /// <summary>
    /// Prism's version and this process's architecture, for the startup log line.
    /// </summary>
    private static string DescribeLibrary()
    {
        var architecture = nint.Size == 4 ? "x86" : "x64";
        try
        {
            var version = Marshal.PtrToStringUTF8(Prism.prism_version_string());
            return string.IsNullOrWhiteSpace(version) ? architecture : $"{version} ({architecture})";
        }
        catch (EntryPointNotFoundException)
        {
            // Builds before 0.18 do not export a version. Saying so is itself useful.
            return $"pre-0.18 ({architecture})";
        }
    }

    /// <summary>
    /// Runs on Prism's poll thread. It records what happened and returns: the thread cannot scan
    /// again until this returns, and it is not allowed to shut the context down, so the actual
    /// reselection happens on the next line the mod speaks.
    /// </summary>
    internal void OnAvailabilityChanged(nint userdata, ulong backendId, nint namePtr, bool isAvailable)
    {
        try
        {
            var name = Marshal.PtrToStringUTF8(namePtr) ?? "a backend";
            lastAvailabilityChange = isAvailable ? $"{name} started" : $"{name} stopped";
            screenReadersChanged = true;
        }
        catch
        {
            // A callback that throws would cross a native frame, which is undefined. Losing one
            // notification only delays reselection to the next transition.
            screenReadersChanged = true;
        }
    }

    /// <summary>
    /// Re-runs the selection when a screen reader has started or stopped since the last line.
    /// Called with <see cref="backendSync"/> held.
    /// </summary>
    private void ReselectIfScreenReadersChanged()
    {
        if (!screenReadersChanged || context == 0 || ownedFactory is not { } factory)
        {
            return;
        }

        screenReadersChanged = false;
        var change = lastAvailabilityChange ?? "a screen reader changed";

        nint replacement;
        try
        {
            replacement = CreateBackend(context, runningUnderWine, factory);
        }
        catch (Exception ex)
        {
            log($"Prism reselection failed after {change}: {ex.Message}");
            return;
        }

        if (replacement == 0)
        {
            // Nothing usable right now. Keep whatever is already held rather than going silent on
            // the strength of one scan; the next transition will bring us back here.
            log($"Prism found no usable backend after {change}. Keeping the current one.");
            return;
        }

        var replacementName = factory.Name(replacement) ?? "<unknown>";
        var currentName = backend == 0
            ? null
            : factory.Name(backend);

        if (backend != 0 && string.Equals(replacementName, currentName, StringComparison.Ordinal))
        {
            // Still the same reader. create_best always builds a fresh instance, so discard it.
            factory.Free(replacement);
            return;
        }

        if (backend != 0)
        {
            factory.Free(backend);
        }

        backend = replacement;
        available = true;
        log($"Prism switched to {replacementName} after {change}.");
    }

    /// <summary>
    /// Names the backends Prism knows about, for the log line that reports finding none usable.
    /// Silence is the hardest fault to report, so the failure path says what was on offer rather
    /// than only that nothing worked.
    /// </summary>
    private string DescribeRegistry()
    {
        try
        {
            var count = (int)Prism.prism_registry_count(context);
            if (count <= 0)
            {
                return "Its registry is empty.";
            }

            var names = new List<string>(count);
            for (var index = 0; index < count; index++)
            {
                var id = Prism.prism_registry_id_at(context, (nuint)index);
                var name = Marshal.PtrToStringUTF8(Prism.prism_registry_name(context, id)) ?? "<unknown>";
                names.Add($"{name} ({Prism.prism_registry_priority(context, id)})");
            }

            return $"Registered backends, highest priority first: {string.Join(", ", names)}.";
        }
        catch (Exception ex)
        {
            return $"Its registry could not be listed: {ex.Message}";
        }
    }

    private static string PrismErrorToString(PrismError error)
    {
        try
        {
            return Marshal.PtrToStringUTF8(Prism.prism_error_string(error)) ?? error.ToString();
        }
        catch
        {
            return error.ToString();
        }
    }
}

internal delegate PrismError PrismBackendIsSpeaking(
    nint backend,
    [MarshalAs(UnmanagedType.I1)] out bool speaking);

/// <summary>
/// Prism calls this from its own poll thread when a backend's runtime availability changes.
/// Cdecl to match the library; the default managed convention would corrupt the stack on x86.
/// </summary>
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void PrismAvailabilityCallback(
    nint userdata,
    ulong backend,
    nint name,
    [MarshalAs(UnmanagedType.I1)] bool available);

internal enum PrismError
{
    Ok = 0
}

/// <summary>
/// The Prism calls <see cref="PrismNativeSpeaker.CreateBackend"/> makes, as delegates so the
/// selection order can be tested without prism.dll or a screen reader.
/// </summary>
internal sealed class PrismBackendFactory(
    Func<nint, nint> createBest,
    Func<nint, ulong, nint> createById,
    Func<nint, ulong> getFeatures,
    Func<nint, PrismError> initialize,
    Action<nint> free,
    Func<nint, string?> name)
{
    public static PrismBackendFactory Native { get; } = new(
        Prism.prism_registry_create_best,
        Prism.prism_registry_create,
        Prism.prism_backend_get_features,
        Prism.prism_backend_initialize,
        Prism.prism_backend_free,
        backend => Marshal.PtrToStringUTF8(Prism.prism_backend_name(backend)));

    public nint CreateBest(nint context) => createBest(context);
    public nint CreateById(nint context, ulong id) => createById(context, id);
    public ulong GetFeatures(nint backend) => getFeatures(backend);
    public PrismError Initialize(nint backend) => initialize(backend);
    public void Free(nint backend) => free(backend);
    public string? Name(nint backend) => name(backend);
}

/// <summary>What <see cref="PrismNativeSpeaker.ProbeAbi"/> observed from the shipped library.</summary>
internal sealed class PrismAbiProbeResult
{
    public int PointerSize;
    public int ConfigSize;
    public byte ConfigVersion;
    public bool ContextCreated;
    public bool ShutdownCompleted;
    public string Library = "";
    public string ModulePath = "";
}

/// <summary>
/// Mirrors Prism's own PrismConfig field for field. The layout is part of the ABI, not a
/// convenience: prism_config_init returns this by value and prism_init reads it back, so a
/// declaration shorter than the real structure hands Prism whatever happens to follow it in
/// memory. Prism 0.18.0 reports version 3; 0.18.3 and 1.0 report version 4, which appends
/// <see cref="AvailabilityBaselineCallback"/>. Declaring the longer block keeps both safe: an older
/// Prism writes and reads only its own prefix of it.
///
/// <para>The availability members are left exactly as prism_config_init sets them, which
/// leaves the background poll thread switched off. Turning it on would let the mod follow a
/// screen reader that starts or stops mid-session; that is worth doing and is not done here.</para>
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PrismConfig
{
    public byte Version;
    public nint Registry;
    public nint AvailabilityCallback;
    public nint AvailabilityUserdata;
    public uint AvailabilityPollIntervalMs;
    public uint AvailabilityDebounceSamples;
    public uint AvailabilityBackoffMaxMs;
    [MarshalAs(UnmanagedType.I1)] public bool AvailabilityAutoPowerManage;
    public nint AvailabilityBaselineCallback;
}

internal static partial class Prism
{
    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern PrismConfig prism_config_init();

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint prism_init(ref PrismConfig cfg);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void prism_shutdown(nint ctx);

    // create_best, not acquire_best. Prism's documentation says twice that a program without a
    // specific reason to share backend state with other callers should create rather than
    // acquire, and acquire_best's cache path can hand back a live instance belonging to someone
    // else without re-initializing it. Nothing here wants shared voice or rate settings.
    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint prism_registry_create_best(nint ctx);

    // The next three are used only under Wine, to take one of Prism's Linux bridges by id.
    // create, not acquire, for the same ownership reason as create_best above.
    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint prism_registry_create(nint ctx, ulong id);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong prism_backend_get_features(nint backend);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern PrismError prism_backend_initialize(nint backend);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint prism_backend_name(nint backend);

    // Used only when no backend could be created, to say what was on offer. A player reporting
    // silence should not need a debugger attached for us to know which readers Prism saw.
    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nuint prism_registry_count(nint ctx);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong prism_registry_id_at(nint ctx, nuint index);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint prism_registry_name(nint ctx, ulong id);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int prism_registry_priority(nint ctx, ulong id);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern PrismError prism_backend_output(nint backend, nint text, [MarshalAs(UnmanagedType.I1)] bool interrupt);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern PrismError prism_backend_is_speaking(
        nint backend,
        [MarshalAs(UnmanagedType.I1)] out bool speaking);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void prism_backend_free(nint backend);

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint prism_version_string();

    [DllImport("prism.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint prism_error_string(PrismError error);
}
