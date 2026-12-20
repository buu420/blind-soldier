using Ff7.Accessibility.LegacyLayout;
using Ff7.Accessibility.Reloaded;
using Ff7.Accessibility.Steam2026X64.Runtime;
using Ff7.Accessibility.Steam2026X64.Runtime.Field;
using Ff7.Accessibility.Steam2026X64.Runtime.Menus;
using Ff7.Accessibility.Steam2026X64.Runtime.NameEntry;

/// <summary>
/// The recorded voice for scene descriptions, driven through the actual x64 runtime
/// adapter rather than through <c>CutsceneVoicePlayer</c> on its own.
///
/// <para>Everything here is about which sentence owns the one audio device and for
/// how long. Three ways of getting that wrong lose content or describe the wrong
/// scene, and none of them is visible from the player in isolation:</para>
///
/// <list type="number">
/// <item>A second description arriving while the first is still playing must stay in
/// the queue. Reading it out in the other voice instead would double up <em>and</em>
/// spend it, so those words would never be heard as recorded at all.</item>
/// <item>A film starting must take the device from a field description before its own
/// recording opens, not merely refuse to start over one.</item>
/// <item>A clip started from a film's deferred cue schedule has its own life. The
/// film ending, being skipped, becoming unreadable or being replaced has to stop it,
/// or a sentence about that film is still being read over whatever came next.</item>
/// </list>
/// </summary>
internal static class Steam2026CutsceneVoiceAdapterTests
{
    private const int Gldst = 496;
    private const int Nivl = 497;

    /// <summary>boogdemo, a reviewed catalog film the global path describes.</summary>
    private const int CatalogFilm = 42;

    /// <summary>A different reviewed catalog film, for "another film took over".</summary>
    private const int OtherCatalogFilm = 40;

    private const string First = "Barret slams a fist into the wall.";
    private const string Second = "Tifa looks away from the window.";
    private const string CueText = "The plate falls through the smoke.";

    private static readonly DateTime Timestamp = new(2026, 9, 9, 12, 0, 0, DateTimeKind.Utc);

    public static void Run()
    {
        ABusyDeviceKeepsTheCueInsteadOfSpendingItInTheWrongVoice();
        AnUnrecordedCueWaitsBehindAPlayingRecording();
        AFilmStartingTakesTheDeviceFromAFieldDescription();
        ADeferredCueClipDiesWithTheFilmItDescribes();
        ADeferredCueClipSurvivesAFieldChangeUnderTheSameFilm();
        TheHostBoundariesStopAFieldDescriptionAsWellAsAFilm();
        ADialogueBoxLetsTheStartedClipFinishAndWaitsForIt();
        AChoicePausesTheRoomRecordingAndItResumesAtTheSamePosition();
        APausedRoomRecordingEndsWhenTheFieldChanges();
        AHostCancelReleasesTheHeldDialogueImmediately();
        TheHostSuspendsOffForegroundWhenNoFilmIsPlaying();
        TheHostStartsNoDeferredCueOffForegroundAndKeepsIt();
        ABatch6ArrivalWaitsForTheFilmsOwnRecording();
        AStartedDescriptionFinishesAcrossTheScriptedNameEntryScreen();
        LateFieldSnapshotsCannotCancelASpokenAction();
        EveryOtherWayOutOfTheSceneStillEndsAFieldDescription();
        AnActionDescriptionFinishesAcrossAScriptedFieldChange();
        ARoomDescriptionOrAnOverlongClipStillEndsAtAFieldChange();
        TheNameEntryPromptIsKeptWhileItWaits();
    }

    /// <summary>md1_1, the first reactor's security gate.</summary>
    private const int Md1_1 = 117;

    /// <summary>
    /// The field module's request byte (0x00CC0D89) for the name-entry screen. Ghidra,
    /// installed ff7_en.exe: the MENU handler FUN_0061F04A takes the opcode's menu type,
    /// the field driver FUN_0063C17F switches the module to 5 for requests 6, 7, 8, 9,
    /// 0x0E, 0x12 and 0x13, and the menu driver FUN_006CDA83 runs name entry
    /// (FUN_006CBD32, FUN_00719C08) for request 6 alone. The player's own menu key
    /// forces request 9 instead.
    /// </summary>
    private const byte ScriptedNameEntryRequest = 6;

    private const byte PlayerMenuRequest = 9;

    /// <summary>
    /// Issue 57's own case, replayed from the installed field script.
    ///
    /// <para>md1_1 director script 0 plays SOUND 0x34 at byte 85, the anchor of "Jessie
    /// works the controls..." (a 3.4-second recording). Barret's script 4 then opens
    /// dialog 0x29, waits 8 frames and runs MENU 00 06 01: Barret's name entry. The
    /// description was queued behind the gate description before it and behind that
    /// dialog, so it starts as the dialog closes and the module switch arrives a quarter
    /// of a second later. It used to be cut off there with three seconds still to say.</para>
    ///
    /// <para>The name-entry screen is static and waits for its player; the field resumes
    /// under it afterwards. The sentence finishes, and the screen's own words wait for it
    /// on the same device-backed hold the game's dialogue already uses.</para>
    /// </summary>
    private static void AStartedDescriptionFinishesAcrossTheScriptedNameEntryScreen()
    {
        var fixture = SpeakingTheJessieDoorDescription("name entry");
        var opened = Timestamp.AddMilliseconds(270);
        fixture.Memory.Module = NameEntryStateReader.NameEntryModule;
        fixture.Memory.MovieCommand = ScriptedNameEntryRequest;
        fixture.Coordinator.ObserveNativeFilm(opened);
        fixture.Coordinator.ObserveStableField(opened);

        Equal(true, fixture.Clip.IsPlaying,
            "the description keeps going when the script opens the name-entry screen");
        Equal(0, fixture.Clip.Stops, "nothing cut it off");
        Equal(true, fixture.Coordinator.ShouldDeferDialogueDelivery(opened),
            "the name-entry screen's own words wait for it");

        // Every frame of the screen asks again, and none of them stops it.
        for (var tick = 1; tick <= 60; tick++)
        {
            var now = opened.AddMilliseconds(50 * tick);
            fixture.Coordinator.ObserveCreatureLifetime(true, true);
            fixture.Coordinator.ObserveNativeFilm(now);
            fixture.Coordinator.ObserveStableField(now);
        }

        Equal(true, fixture.Clip.IsPlaying, "it is still going three seconds later");
        Equal(0, fixture.Clip.Stops, "and has still not been stopped");

        // The recording reaches its own end.
        fixture.Clip.Finish();
        var finished = opened.AddSeconds(3.2);
        Equal(false, fixture.Coordinator.ShouldDeferDialogueDelivery(finished),
            "the screen's words are released the moment it ends");

        // The name is entered and the field resumes under it.
        fixture.Memory.Module = FieldPositionReader.FieldModule;
        fixture.Memory.MovieCommand = 0;
        fixture.Coordinator.ObserveStableField(finished.AddSeconds(5));
        Equal(0, fixture.Clip.Stops, "the clip was never cut short");
        Equal(1, fixture.Clip.Starts, "and was said exactly once");
    }

    /// <summary>
    /// Everything that is not the script's own name-entry screen still ends the sentence,
    /// including everything that can follow one: the player's menu, a battle, the world
    /// map, the title screen a load goes through, the window losing the foreground, the
    /// session going away, the native state becoming unreadable, and a film taking the
    /// device for its own recording.
    /// </summary>
    private static void EveryOtherWayOutOfTheSceneStillEndsAFieldDescription()
    {
        var later = Timestamp.AddMilliseconds(600);
        var cases = new (string What, Action<FakeAddressSpace, Fixture> Apply)[]
        {
            ("the player opened the menu", (memory, f) =>
                LeaveTheField(memory, f, NameEntryStateReader.NameEntryModule, PlayerMenuRequest, later)),
            ("a battle started", (memory, f) => LeaveTheField(memory, f, 2, 0, later)),
            ("the world map opened", (memory, f) => LeaveTheField(memory, f, 3, 0, later)),
            ("name entry, then the title screen", (memory, f) =>
            {
                OpenNameEntry(memory, f);
                LeaveTheField(memory, f, 20, 0, later);
            }),
            ("name entry, then a battle", (memory, f) =>
            {
                OpenNameEntry(memory, f);
                LeaveTheField(memory, f, 2, 0, later);
            }),
            ("name entry, then the window lost the foreground", (memory, f) =>
            {
                OpenNameEntry(memory, f);
                Steam2026FieldCutsceneHostTick.ObserveOrSuspend(f.Coordinator, false, later, null);
            }),
            ("name entry, then the session was unloaded", (memory, f) =>
            {
                OpenNameEntry(memory, f);
                f.Coordinator.SuspendNativeFilmNarration(FieldMovieNarrationStopReason.Unloaded);
            }),
            ("name entry, then the coordinator was reset", (memory, f) =>
            {
                OpenNameEntry(memory, f);
                f.Coordinator.Reset();
            }),
            ("name entry, then the native state stopped reading", (memory, f) =>
            {
                OpenNameEntry(memory, f);
                memory.FilmStateReadable = false;
                f.Coordinator.ObserveNativeFilm(later);
            }),
            ("name entry, back in the field, then a film started", (memory, f) =>
            {
                OpenNameEntry(memory, f);
                memory.Module = FieldPositionReader.FieldModule;
                memory.MovieCommand = FieldMovieNarrationSample.CommandStartMovie;
                f.Coordinator.ObserveStableField(later);
                memory.SetFilm(CatalogFilm, active: true);
                memory.MovieFrame = 0;
                f.Coordinator.ObserveNativeFilm(later.AddMilliseconds(50));
            }),
        };

        foreach (var (what, apply) in cases)
        {
            var fixture = SpeakingTheJessieDoorDescription(what);
            apply(fixture.Memory, fixture);
            Equal(false, fixture.Clip.IsPlaying, $"{what}: the description stops");
            Equal(1, fixture.Clip.Stops, $"{what}: exactly once");
            Equal(false, fixture.Coordinator.ShouldDeferDialogueDelivery(later.AddSeconds(1)),
                $"{what}: and nothing is left waiting behind it");
        }
    }

    /// <summary>
    /// The x86 runtime never ended a description at a field change; this one did, so a
    /// sentence about the story beat that moved the party on was cut off by the move
    /// itself. An action description now finishes there, and the next field's own
    /// description waits behind it rather than being lost or spoken over it.
    /// </summary>
    private static void AnActionDescriptionFinishesAcrossAScriptedFieldChange()
    {
        var fixture = SpeakingAShortDescription(
            "field change", new FieldCutsceneDescriptionCue(
                Gldst, 7, 3, 10, First, FieldOpcodeAddressResolver.OpcodeRequestIndex), 4d);
        var moved = Timestamp.AddSeconds(1);
        fixture.Memory.FieldId = Nivl;
        fixture.Coordinator.ObserveNativeFilm(moved);
        fixture.Coordinator.ObserveStableField(moved);

        Equal(true, fixture.Clip.IsPlaying, "the action description keeps going into the next field");
        Equal(0, fixture.Clip.Stops, "nothing cut it off");

        var spokenAloud = new List<string>();
        bool Prism(string text) { spokenAloud.Add(text); return true; }
        Equal(true, fixture.Coordinator.Observe(Snapshot(Nivl, 20, 2, moved)), "the next field queues its own cue");
        Equal(false, fixture.Coordinator.TrySpeakPending(true, () => false, Prism, moved, out _),
            "which waits for the sentence to finish");
        Equal(1, fixture.Clip.Starts, "nothing was started over it");

        fixture.Clip.Finish();
        Equal(true,
            fixture.Coordinator.TrySpeakPending(true, () => false, Prism, moved.AddSeconds(3), out var next),
            "and is delivered as soon as it has");
        Equal(Second, next.Text, "it is the next field's cue, unaltered");
        Equal(2, fixture.Clip.Starts, "in its own recorded voice");
        Equal(0, spokenAloud.Count, "never by the screen reader");
    }

    /// <summary>
    /// The controls. A room description is about the room the player has just left, so
    /// leaving still ends it; and a clip with more than the longest recorded description
    /// still to run is not a sentence finishing, so it is not carried anywhere.
    /// </summary>
    private static void ARoomDescriptionOrAnOverlongClipStillEndsAtAFieldChange()
    {
        var room = SpeakingAShortDescription(
            "room", new FieldCutsceneDescriptionCue(
                Gldst, 0, 0, 5, "A quiet room.", FieldOpcodeAddressResolver.OpcodeMapNameIndex), 4d);
        room.Memory.FieldId = Nivl;
        room.Coordinator.ObserveStableField(Timestamp.AddSeconds(1));
        Equal(false, room.Clip.IsPlaying, "a room description ends when the field changes");
        Equal(1, room.Clip.Stops, "exactly once");

        var overlong = SpeakingAShortDescription(
            "overlong", new FieldCutsceneDescriptionCue(
                Gldst, 7, 3, 10, First, FieldOpcodeAddressResolver.OpcodeRequestIndex), 30d);
        overlong.Memory.FieldId = Nivl;
        overlong.Coordinator.ObserveStableField(Timestamp.AddSeconds(1));
        Equal(false, overlong.Clip.IsPlaying, "a clip longer than any description is not carried");
        Equal(1, overlong.Clip.Stops, "and stops exactly once");
    }

    /// <summary>
    /// The host keeps the name-entry prompt's poll back while a description finishes. The
    /// prompt must survive that wait: it is still on screen and is said once the device is
    /// free, not dropped because it became stable while nobody was asking.
    /// </summary>
    private static void TheNameEntryPromptIsKeptWhileItWaits()
    {
        var spoken = new List<string>();
        var coordinator = new Steam2026NameEntryPromptSpeechCoordinator(
            enabled: true,
            stableTime: TimeSpan.FromMilliseconds(100),
            (text, _) => spoken.Add(text),
            _ => { });
        var prompt = new TranslatedMenuTextObservation(
            Steam2026MenuCallbackKind.EncodedTextB, "Please enter a name.", 53, 30, 7, 0x3DCED917);
        coordinator.SetOwnership(true);

        // Three seconds of the prompt being drawn while the description finishes.
        for (var frame = 1; frame <= 90; frame++)
        {
            coordinator.Observe(new TranslatedMenuIngressSnapshot(
                Steam2026MenuCallbackKind.EncodedTextB,
                frame,
                Timestamp.AddMilliseconds(frame * 33),
                null,
                null,
                prompt));
        }

        coordinator.Poll(Timestamp.AddMilliseconds(90 * 33 + 10));
        Equal(1, spoken.Count, "the prompt is said once the hold ends");
        Equal("Please enter a name.", spoken[0], "and it is the prompt on screen");
    }

    private static void LateFieldSnapshotsCannotCancelASpokenAction()
    {
        foreach (var nameEntry in new[] { true, false })
        {
            var memory = new FakeAddressSpace { Module = 1, FieldId = Md1_1 };
            var door = FieldCutsceneDescriptionCatalog.CreateOpeningReactorRegroupDescriptions()
                .Single(cue => cue.FieldId == Md1_1 && cue.ByteIndex == 85);
            var clip = new FakeOutput();
            var voice = new CutsceneVoicePlayer(Manifest((door.Text, 3.4)), _ => clip, _ => { });
            var identity = new LoadedFieldScriptIdentity(Md1_1, EchoSCompatibilityManifest.GetVanillaFingerprint(Md1_1)!);
            var coordinator = new Steam2026FieldCutsceneDescriptionCoordinator(
                memory, [door], cutsceneVoice: voice, useLoadedScriptIdentity: true,
                readIdentity: () => memory.Module == 1 && memory.FieldId == Md1_1 ? identity : null);
            var snapshot = new Steam2026FieldCutsceneIngressSnapshot(1, Timestamp,
                new FieldScriptContext(Md1_1, 0, 0, 85, FieldOpcodeAddressResolver.OpcodeSoundIndex));
            Equal(true, coordinator.Observe(snapshot), "the reviewed door action is queued");
            Equal(true, coordinator.TrySpeakPending(true, () => false, _ => false, Timestamp, out _),
                "the door action starts from the loaded script");

            // The worker drains captured opcodes before polling the new module or field.
            // The script reader can no longer validate an opcode from the previous scene.
            if (nameEntry)
            {
                memory.Module = 5;
                memory.MovieCommand = ScriptedNameEntryRequest;
            }
            else
            {
                memory.FieldId = 118;
            }
            Equal(false, coordinator.Observe(snapshot with { Sequence = 2 }), "late opcode is discarded");
            coordinator.ObserveStableField(Timestamp.AddMilliseconds(270));
            Equal(true, clip.IsPlaying, "a stale opcode cannot cut off an accepted action");
            Equal(true, coordinator.ShouldDeferDialogueDelivery(Timestamp.AddSeconds(1)),
                "the next announcement waits on the actual recording");
            clip.Finish();
            Equal(false, coordinator.ShouldDeferDialogueDelivery(Timestamp.AddSeconds(4)),
                "the next announcement is released at completion");
            Equal(false, coordinator.HasPendingNarration(Md1_1), "nothing from the old scene replays");
        }
    }

    private static void OpenNameEntry(FakeAddressSpace memory, Fixture fixture)
    {
        var opened = Timestamp.AddMilliseconds(270);
        memory.Module = NameEntryStateReader.NameEntryModule;
        memory.MovieCommand = ScriptedNameEntryRequest;
        fixture.Coordinator.ObserveNativeFilm(opened);
        fixture.Coordinator.ObserveStableField(opened);
    }

    private static void LeaveTheField(
        FakeAddressSpace memory, Fixture fixture, byte module, byte request, DateTime nowUtc)
    {
        memory.Module = module;
        memory.MovieCommand = request;
        fixture.Coordinator.ObserveNativeFilm(nowUtc);
        fixture.Coordinator.ObserveStableField(nowUtc);
    }

    /// <summary>
    /// The md1_1 security gate with the real catalog cue and its real recording length,
    /// delivered and playing in field 117.
    /// </summary>
    private static Fixture SpeakingTheJessieDoorDescription(string what)
    {
        var jessie = FieldCutsceneDescriptionCatalog.CreateOpeningReactorRegroupDescriptions()
            .Single(cue => cue.FieldId == Md1_1 && cue.ByteIndex == 85);
        Equal(FieldOpcodeAddressResolver.OpcodeSoundIndex, jessie.Opcode, $"{what}: the door cue is the SOUND anchor");
        var fixture = SpeakingAShortDescription(what, jessie, 3.4d, Md1_1);
        return fixture;
    }

    private static Fixture SpeakingAShortDescription(
        string what, FieldCutsceneDescriptionCue cue, double seconds, int fieldId = Gldst)
    {
        var memory = new FakeAddressSpace { Module = 1, FieldId = (ushort)fieldId };
        var filmOutput = new FakeOutput();
        var clip = new FakeOutput();
        CutsceneVoicePlayer? voice = null;
        var narration = new FieldMovieNarrationTracker(
            _ => filmOutput,
            _ => { },
            FieldPositionReader.FieldModule,
            null,
            (owner, reason) => voice?.StopIfOwnedBy(owner, reason));
        voice = new CutsceneVoicePlayer(
            Manifest((cue.Text, seconds), (Second, 2d)), _ => clip, _ => { }, () => narration.IsPlaying);
        var coordinator = new Steam2026FieldCutsceneDescriptionCoordinator(
            memory, [cue, .. Cues().Where(other => other.Key != cue.Key)], narration, voice);

        Equal(true,
            coordinator.Observe(new Steam2026FieldCutsceneIngressSnapshot(
                1,
                Timestamp,
                new FieldScriptContext(cue.FieldId, cue.EntityId, cue.ScriptId, cue.ByteIndex, cue.Opcode))),
            $"{what}: the cue is queued");
        Equal(true,
            coordinator.TrySpeakPending(true, () => false, _ => true, Timestamp, out var spoken),
            $"{what}: the description is delivered");
        Equal(cue.Text, spoken.Text, $"{what}: it is the queued cue");
        Equal(true, clip.IsPlaying, $"{what}: in the recorded voice, and still going");
        return new Fixture(memory, coordinator, clip, filmOutput);
    }

    /// <summary>
    /// The host's own foreground branch, not the coordinator's.
    ///
    /// <para>The coordinator has done the right thing for a while: ask it to suspend
    /// and it stops every description owner. The host asked it only when
    /// <c>IsNativeFilmNarrationPlaying</c> was true, and that property reports the
    /// film's own track alone. An action description - the common case, and now the
    /// case for all 217 recorded ones - is on a device that property cannot see, so
    /// the host never asked and the description carried on over another window.</para>
    /// </summary>
    private static void TheHostSuspendsOffForegroundWhenNoFilmIsPlaying()
    {
        var fixture = SpeakingAFieldDescription("off-foreground with no film");

        // Precisely the blind spot: something is talking and the old predicate says
        // nothing is.
        Equal(false, fixture.Coordinator.IsNativeFilmNarrationPlaying,
            "no film track is playing, which is what the old host branch asked about");
        Equal(true, fixture.Clip.IsPlaying, "and yet a description is talking");

        Steam2026FieldCutsceneHostTick.ObserveOrSuspend(
            fixture.Coordinator, isHostForeground: false, Timestamp.AddSeconds(1), null);

        Equal(false, fixture.Clip.IsPlaying, "the host takes the device back anyway");
        Equal(1, fixture.Clip.Stops, "exactly once");

        // Asking again on the next unfocused frame is harmless, which is what lets
        // the branch be unconditional.
        Steam2026FieldCutsceneHostTick.ObserveOrSuspend(
            fixture.Coordinator, isHostForeground: false, Timestamp.AddSeconds(2), null);
        Equal(1, fixture.Clip.Stops, "and repeating it changes nothing");

        // The control: with the foreground, the same call is the ordinary per-frame
        // film lifecycle and still starts a film.
        var focused = SpeakingAFieldDescription("the control");
        focused.Memory.SetFilm(CatalogFilm, active: true);
        focused.Memory.MovieFrame = 0;
        Steam2026FieldCutsceneHostTick.ObserveOrSuspend(
            focused.Coordinator, isHostForeground: true, Timestamp.AddSeconds(1), null);
        Equal(true, focused.Coordinator.IsNativeFilmNarrationPlaying,
            "the control - the focused branch still runs the film lifecycle");
    }

    /// <summary>
    /// The other half of the same tick. The deferred cue dispatch was reached
    /// whatever the foreground said, so the frame that had just suspended everything
    /// could open a new clip on the same device immediately afterwards.
    ///
    /// <para>Refusing must not cost the cue: the film's schedule only advances when
    /// the words are actually taken.</para>
    /// </summary>
    private static void TheHostStartsNoDeferredCueOffForegroundAndKeepsIt()
    {
        var fixture = WithADeferredCueDue("off-foreground deferred cue");
        var spoken = new List<string>();

        Equal(false,
            Steam2026FieldCutsceneHostTick.TryDeliverDeferredFilmCue(
                fixture.Coordinator,
                isHostForeground: false,
                Timestamp.AddSeconds(12),
                null,
                text => { spoken.Add(text); return true; },
                out var offForeground,
                out var offForegroundField),
            "no cue is delivered while the window is not in front of the player");
        Equal(string.Empty, offForeground, "and nothing is reported as delivered");
        Equal(-1, offForegroundField, "with no field");
        Equal(0, fixture.Clip.Starts, "no clip is started on the device just suspended");
        Equal(0, spoken.Count, "and nothing is spoken either");

        // The window comes back while the same film is still running, and the cue is
        // still owed. It was held, not lost.
        Equal(true,
            Steam2026FieldCutsceneHostTick.TryDeliverDeferredFilmCue(
                fixture.Coordinator,
                isHostForeground: true,
                Timestamp.AddSeconds(12),
                null,
                text => { spoken.Add(text); return true; },
                out var delivered,
                out _),
            "and the same cue is delivered once the window is back");
        Equal(CueText, delivered, "it is the cue that was held");
        Equal(1, fixture.Clip.Starts, "said once, in the recorded voice");
    }

    /// <summary>
    /// The host's own boundaries - the window losing the foreground, the session
    /// being unloaded, a reset, and the film state becoming unreadable - are not
    /// about which lifetime owns the clip. They stop whatever is talking.
    ///
    /// <para>These went through the film tracker only, so a field description playing
    /// on the same device carried on into whatever the player had alt-tabbed to.</para>
    /// </summary>
    private static void TheHostBoundariesStopAFieldDescriptionAsWellAsAFilm()
    {
        var cases = new (string What, Action<FakeAddressSpace, Fixture> Apply)[]
        {
            ("the window lost the foreground", (_, f) =>
                f.Coordinator.SuspendNativeFilmNarration(FieldMovieNarrationStopReason.Suspended)),
            ("the session was unloaded", (_, f) =>
                f.Coordinator.SuspendNativeFilmNarration(FieldMovieNarrationStopReason.Unloaded)),
            ("the coordinator was reset", (_, f) => f.Coordinator.Reset()),
            ("the film state stopped reading", (memory, f) =>
            {
                memory.FilmStateReadable = false;
                f.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(1));
            }),
        };

        foreach (var (what, apply) in cases)
        {
            var fixture = SpeakingAFieldDescription(what);
            apply(fixture.Memory, fixture);
            Equal(false, fixture.Clip.IsPlaying, $"{what}: the field description stops");
            Equal(1, fixture.Clip.Stops, $"{what}: exactly once");
        }
    }

    /// <summary>
    /// The player's report: a recorded action description is cut off the instant a text
    /// box opens. One session's log carries 18 of them.
    ///
    /// <para>A description that has already started is a sentence or two on its own
    /// device. It finishes, and the game's own words wait for it - which the shared
    /// priority can only know by asking that device, because the recording is outside
    /// the screen reader and neither Prism nor the word-count estimate can see it.</para>
    ///
    /// <para>What does not change: no second description is offered while the text box
    /// is up, and every other reason to stop a clip still stops it.</para>
    /// </summary>
    private static void ADialogueBoxLetsTheStartedClipFinishAndWaitsForIt()
    {
        var fixture = SpeakingAFieldDescription("a text box opened");
        var dialogue = Timestamp.AddSeconds(1);

        fixture.Memory.ActiveMessageCount = 1;
        fixture.Coordinator.ObserveNativeFilm(dialogue, () => true);

        Equal(true, fixture.Clip.IsPlaying, "the description the player is hearing keeps going");
        Equal(0, fixture.Clip.Stops, "and nothing stopped it");
        Equal(
            true,
            fixture.Coordinator.ShouldQueueDialogue(Gldst, dialogue),
            "the game's words wait for it, on the device's word rather than an estimate");

        // And nothing new starts on top of it while the box is up.
        Equal(
            false,
            fixture.Coordinator.TrySpeakPending(true, () => true, _ => true, dialogue, out _),
            "no second description is offered over the first");
        Equal(1, fixture.Clip.Starts, "still exactly one clip");

        // The device reaches the end of the clip by itself - not a stop.
        fixture.Clip.Finish();
        Equal(
            false,
            fixture.Coordinator.ShouldQueueDialogue(Gldst, dialogue.AddMilliseconds(1)),
            "and the moment it finishes, the dialogue is released");
        Equal(0, fixture.Clip.Stops, "the clip was never cut short");
    }

    private static void AChoicePausesTheRoomRecordingAndItResumesAtTheSamePosition()
    {
        var room = SpeakingAShortDescription(
            "room-choice", new FieldCutsceneDescriptionCue(
                Gldst, 0, 0, 5, "A quiet room.", FieldOpcodeAddressResolver.OpcodeMapNameIndex), 8d);
        var choiceTime = Timestamp.AddSeconds(1);

        room.Coordinator.UpdateRoomDescriptionSpeechPriority(true);
        Equal(false, room.Coordinator.ShouldDeferDialogueDelivery(choiceTime),
            "the visible choice can be spoken before the room clip ends");
        Equal(true, room.Clip.IsPlaying, "the room clip keeps its playback ownership");
        Equal(true, room.Clip.Paused, "the device pauses rather than speaking over the choice");
        Equal(0, room.Clip.Stops, "the interruption preserves the rest of the clip");

        room.Coordinator.UpdateRoomDescriptionSpeechPriority(false);
        Equal(false, room.Clip.Paused, "the room recording resumes when the choice is finished");
        Equal(1, room.Clip.Starts, "the interrupted clip never starts over");
        Equal(true, room.Coordinator.ShouldDeferDialogueDelivery(choiceTime.AddMilliseconds(50)),
            "ordinary dialogue still waits during the resumed recording");
    }

    private static void APausedRoomRecordingEndsWhenTheFieldChanges()
    {
        var room = SpeakingAShortDescription(
            "room-choice-transition", new FieldCutsceneDescriptionCue(
                Gldst, 0, 0, 5, "A quiet room.", FieldOpcodeAddressResolver.OpcodeMapNameIndex), 8d);
        room.Coordinator.UpdateRoomDescriptionSpeechPriority(true);

        room.Memory.FieldId = Nivl;
        room.Coordinator.ObserveStableField(Timestamp.AddSeconds(1));
        room.Coordinator.UpdateRoomDescriptionSpeechPriority(false);

        Equal(false, room.Clip.IsPlaying, "a room recording that was paused still ends on field change");
        Equal(1, room.Clip.Stops, "leaving the room releases the paused device exactly once");
    }

    /// <summary>
    /// The hold is the device's, so anything that takes the device away releases it at
    /// once. A host boundary must not leave the game's words waiting on a clip that is
    /// no longer playing.
    /// </summary>
    private static void AHostCancelReleasesTheHeldDialogueImmediately()
    {
        var fixture = SpeakingAFieldDescription("the host cancelled");
        var dialogue = Timestamp.AddSeconds(1);

        fixture.Memory.ActiveMessageCount = 1;
        fixture.Coordinator.ObserveNativeFilm(dialogue, () => true);
        Equal(true, fixture.Coordinator.ShouldQueueDialogue(Gldst, dialogue), "the dialogue is waiting");

        fixture.Coordinator.SuspendNativeFilmNarration(FieldMovieNarrationStopReason.Suspended);

        Equal(false, fixture.Clip.IsPlaying, "the host takes the device back");
        Equal(1, fixture.Clip.Stops, "exactly once");
        Equal(
            false,
            fixture.Coordinator.ShouldQueueDialogue(Gldst, dialogue.AddMilliseconds(1)),
            "and the game's words are no longer held behind it");
    }

    /// <summary>A field description playing in the recorded voice, and nothing else.</summary>
    private static void AnUnrecordedCueWaitsBehindAPlayingRecording()
    {
        var f = SpeakingAFieldDescription("unrecorded next cue");
        var spoken = new List<string>();
        f.Coordinator.Observe(Snapshot(Gldst, 20, 2, Timestamp.AddSeconds(1)));
        Equal(false, f.Coordinator.TrySpeakPending(true, () => false,
            t => { spoken.Add(t); return true; }, Timestamp.AddSeconds(1), out _),
            "an unrecorded next cue must not use Prism over the current recording");
        Equal(0, spoken.Count, "no second voice overlaps");
        f.Clip.Finish();
        Equal(true, f.Coordinator.TrySpeakPending(true, () => false,
            t => { spoken.Add(t); return true; }, Timestamp.AddSeconds(2), out _),
            "the unrecorded cue still falls back to speech once the device is free");
        Equal(Second, spoken.Single(), "the queued cue was not lost");
    }

    private static Fixture SpeakingAFieldDescription(string what)
    {
        var memory = new FakeAddressSpace { Module = 1, FieldId = Gldst };
        var filmOutput = new FakeOutput();
        var clip = new FakeOutput();
        CutsceneVoicePlayer? voice = null;
        var narration = new FieldMovieNarrationTracker(
            _ => filmOutput,
            _ => { },
            FieldPositionReader.FieldModule,
            null,
            (owner, reason) => voice?.StopIfOwnedBy(owner, reason));
        voice = new CutsceneVoicePlayer(
            Manifest((First, 30d)), _ => clip, _ => { }, () => narration.IsPlaying);
        var coordinator = Create(memory, narration, voice);

        Equal(true, coordinator.Observe(Snapshot(Gldst, 10, 1, Timestamp)), $"{what}: the cue is queued");
        Equal(true, coordinator.TrySpeakPending(true, () => false, _ => true, Timestamp, out _),
            $"{what}: the description is delivered");
        Equal(true, clip.IsPlaying, $"{what}: in the recorded voice, and still going");
        return new Fixture(memory, coordinator, clip, filmOutput);
    }

    /// <summary>
    /// Root's first seam. The delivery step asks the recorded voice, and a "not yet"
    /// used to be indistinguishable from a "never": both were false, and false meant
    /// speak it. Two cues a frame apart - which the story scripts do constantly -
    /// therefore overlapped, and the second was spent in the screen reader's voice.
    /// </summary>
    private static void ABusyDeviceKeepsTheCueInsteadOfSpendingItInTheWrongVoice()
    {
        var memory = new FakeAddressSpace { Module = 1, FieldId = Gldst };
        var filmOutput = new FakeOutput();
        var clip = new FakeOutput();
        CutsceneVoicePlayer? voice = null;
        var narration = new FieldMovieNarrationTracker(
            _ => filmOutput,
            _ => { },
            FieldPositionReader.FieldModule,
            null,
            (owner, reason) => voice?.StopIfOwnedBy(owner, reason));
        voice = new CutsceneVoicePlayer(
            Manifest((First, 2.5d), (Second, 1.5d)),
            _ => clip,
            _ => { },
            () => narration.IsPlaying);
        var coordinator = Create(memory, narration, voice);

        var spokenAloud = new List<string>();
        bool Prism(string text) { spokenAloud.Add(text); return true; }

        // Two descriptions in the same field, a frame apart.
        Equal(true, coordinator.Observe(Snapshot(Gldst, 10, 1, Timestamp)), "the first cue is queued");
        Equal(true, coordinator.Observe(Snapshot(Gldst, 20, 2, Timestamp.AddMilliseconds(33))),
            "the second cue is queued");

        Equal(true, coordinator.TrySpeakPending(true, () => false, Prism, Timestamp, out var firstCue),
            "the first description is delivered");
        Equal(First, firstCue.Text, "the oldest first");
        Equal(1, clip.Starts, "in the recorded voice");
        Equal(0, spokenAloud.Count, "and not by the screen reader");

        // The seam. The first clip is still playing.
        Equal(false,
            coordinator.TrySpeakPending(true, () => false, Prism, Timestamp.AddMilliseconds(66), out _),
            "the second is not delivered while the first is still playing");
        Equal(0, spokenAloud.Count, "and nothing reaches the screen reader");
        Equal(1, clip.Starts, "nothing is started over the first clip");
        Equal(true, coordinator.HasPendingNarration(Gldst), "the cue is still queued");

        // The main movie holding the device is the same answer: wait, do not fall
        // back. The film has its own voice and the description is not read over it.
        clip.Finish();
        memory.SetFilm(CatalogFilm, active: true);
        memory.MovieFrame = 0;
        coordinator.ObserveNativeFilm(Timestamp.AddMilliseconds(99));
        Equal(true, coordinator.IsNativeFilmNarrationPlaying, "the film's own recording is playing");
        Equal(false,
            coordinator.TrySpeakPending(true, () => false, Prism, Timestamp.AddMilliseconds(132), out _),
            "the queued description waits for the film rather than talking over it");
        Equal(0, spokenAloud.Count, "still nothing reaches the screen reader");
        Equal(true, coordinator.HasPendingNarration(Gldst), "and it is still queued");

        // The film ends and the device is free. The cue is delivered late, but in the
        // voice it was always meant to have, and exactly once.
        memory.SetFilm(0, active: false);
        coordinator.ObserveNativeFilm(Timestamp.AddSeconds(30));
        Equal(false, coordinator.IsNativeFilmNarrationPlaying, "the film is over");
        Equal(true,
            coordinator.TrySpeakPending(true, () => false, Prism, Timestamp.AddSeconds(30), out var secondCue),
            "a later tick delivers it");
        Equal(Second, secondCue.Text, "it is the cue that was held, unreordered");
        Equal(2, clip.Starts, "in the recorded voice");
        Equal(0, spokenAloud.Count, "the screen reader was never used for a recorded description");
        Equal(false, coordinator.HasPendingNarration(Gldst), "and now it is spent");

        // The control. Busy is not a queue that has stopped delivering: a description
        // nobody recorded still reaches the screen reader, because a scene left
        // undescribed is the worst outcome there is.
        clip.Finish();
        Equal(true, coordinator.Observe(Snapshot(Gldst, 30, 3, Timestamp.AddSeconds(31))),
            "an unrecorded cue is queued");
        Equal(true,
            coordinator.TrySpeakPending(true, () => false, Prism, Timestamp.AddSeconds(31), out _),
            "the control - it is delivered");
        Equal(1, spokenAloud.Count, "by the screen reader");
    }

    /// <summary>
    /// The x64 half of the movie-overlap check for the 2026-09-21 continuation batch.
    /// The x86 half is <c>ContinuationMovieOverlapTests</c> in the other project; this is
    /// the same guarantee through the actual x64 coordinator.
    ///
    /// <para>Seven of the batch's new arrival descriptions are on screens that play a film
    /// with a reviewed recording of its own - 311, 312, 567, 569, 637, 647 and 763. This
    /// runtime has no MPNAM callback at all - <c>Steam2026FieldCutsceneCallbackCatalog</c>
    /// hooks sixteen opcode handlers and the area-name one is not among them - so on x64
    /// every arrival description is delivered by the settling-window path below rather than
    /// by the field's own anchor. That path fires about two seconds after the field becomes
    /// readable, which on these screens can be while the film is running.</para>
    ///
    /// <para>The cue must then be held, not spoken. Falling back to the screen reader
    /// would read the room over the film's own description and spend the cue doing it.</para>
    /// </summary>
    private static void ABatch6ArrivalWaitsForTheFilmsOwnRecording()
    {
        // mtnvl2, whose film is movie 31 mtnvl on disc 1 - a reviewed recording.
        const int Mtnvl2 = 311;
        const int MtnvlFilm = 31;

        var arrival = FieldCutsceneDescriptionCatalog.CreateAllAreaDescriptions()
            .Single(cue => cue.FieldId == Mtnvl2 &&
                           cue.Opcode == FieldOpcodeAddressResolver.OpcodeMapNameIndex);

        var memory = new FakeAddressSpace { Module = 1, FieldId = Mtnvl2, Disc = 1 };
        var filmOutput = new FakeOutput();
        var clip = new FakeOutput();
        CutsceneVoicePlayer? voice = null;
        var narration = new FieldMovieNarrationTracker(
            _ => filmOutput,
            _ => { },
            FieldPositionReader.FieldModule,
            null,
            (owner, reason) => voice?.StopIfOwnedBy(owner, reason));
        voice = new CutsceneVoicePlayer(
            Manifest((arrival.Text, 8.5d)), _ => clip, _ => { }, () => narration.IsPlaying);
        var coordinator = new Steam2026FieldCutsceneDescriptionCoordinator(
            memory,
            FieldCutsceneDescriptionCatalog.CreateEarlyGameDescriptions(),
            narration,
            voice);

        // The film is running and describing itself.
        memory.SetFilm(MtnvlFilm, active: true);
        memory.MovieFrame = 0;
        coordinator.ObserveNativeFilm(Timestamp);
        Equal(true, coordinator.IsNativeFilmNarrationPlaying,
            "the mtnvl film narration started, or the rest of this proves nothing");

        // The stable-field observer keeps polling during the film. A full-screen
        // movie has not presented the room yet, so its scenery cannot settle here.
        coordinator.ObserveStableField(Timestamp.AddSeconds(1));
        coordinator.ObserveStableField(
            Timestamp.AddSeconds(1) + FieldAreaDescriptionColdStartTracker.SettlingWindow
                + TimeSpan.FromMilliseconds(1));

        var spokenByScreenReader = new List<string>();
        bool Speak(string text)
        {
            spokenByScreenReader.Add(text);
            return true;
        }

        Equal(false,
            coordinator.TrySpeakPending(true, () => false, Speak, Timestamp.AddSeconds(2), out _),
            "nothing is delivered over the film");
        Equal(0, spokenByScreenReader.Count, "and the screen reader was never handed the words");
        Equal(0, clip.Starts, "and no second clip opened on the device");
        Equal(true, filmOutput.IsPlaying, "the film's own description is untouched");

        // The film finishes. Now the room is described, in its own recorded voice.
        filmOutput.Finish();
        memory.SetFilm(0, active: false);
        coordinator.ObserveNativeFilm(Timestamp.AddSeconds(21));
        Equal(false, coordinator.IsNativeFilmNarrationPlaying, "the film is over");
        coordinator.ObserveStableField(Timestamp.AddSeconds(21));
        coordinator.ObserveStableField(Timestamp.AddSeconds(21) +
            FieldAreaDescriptionColdStartTracker.SettlingWindow + TimeSpan.FromMilliseconds(1));

        Equal(true,
            coordinator.TrySpeakPending(true, () => false, Speak, Timestamp.AddSeconds(25), out var spoken),
            "the room is delivered after it becomes visible and settles");
        Equal(arrival.Text, spoken.Text, "and it is the arrival description, unaltered");
        Equal(1, clip.Starts, "said once, by its own recording");
        Equal(0, spokenByScreenReader.Count, "never by the screen reader");
    }

    /// <summary>
    /// Root's second seam. Ownership only worked one way: a description would not
    /// start over a playing film, but a film would start over a playing description,
    /// because the native tick that starts a film never consulted the recorded voice.
    /// The description has to give way <em>before</em> the film's own output opens -
    /// not after, and without the film being delayed or restarted from zero.
    /// </summary>
    private static void AFilmStartingTakesTheDeviceFromAFieldDescription()
    {
        var memory = new FakeAddressSpace { Module = 1, FieldId = Gldst };
        var filmOutput = new FakeOutput();
        var clip = new FakeOutput();

        // Wired exactly as the research session wires it: the tracker can take the
        // description device back, and the player can see the film holding it.
        CutsceneVoicePlayer? voice = null;
        var narration = new FieldMovieNarrationTracker(
            _ => filmOutput,
            _ => { },
            FieldPositionReader.FieldModule,
            null,
            (owner, reason) => voice?.StopIfOwnedBy(owner, reason));
        voice = new CutsceneVoicePlayer(
            Manifest((First, 6d)), _ => clip, _ => { }, () => narration.IsPlaying);
        var coordinator = Create(memory, narration, voice);

        Equal(true, coordinator.Observe(Snapshot(Gldst, 10, 1, Timestamp)), "the cue is queued");
        Equal(true, coordinator.TrySpeakPending(true, () => false, _ => true, Timestamp, out _),
            "the description plays in the recorded voice");
        Equal(true, clip.IsPlaying, "and is still going");

        // Six seconds of description, and the film starts one second in.
        memory.SetFilm(CatalogFilm, active: true);
        memory.MovieFrame = 0;
        coordinator.ObserveNativeFilm(Timestamp.AddSeconds(1));

        Equal(false, clip.IsPlaying, "the description gives way to the film");
        Equal(1, clip.Stops, "exactly once");
        Equal(true, coordinator.IsNativeFilmNarrationPlaying, "and the film is being described");
        Equal(1, filmOutput.Starts, "the film started once");

        // The film must not have been held back or restarted while the device was
        // handed over: the frames that follow are the same film, from where it is.
        for (var frame = 1; frame <= 10; frame++)
        {
            memory.MovieFrame = (ushort)(frame * 15);
            coordinator.ObserveNativeFilm(Timestamp.AddSeconds(1 + frame));
        }

        Equal(1, filmOutput.Starts, "and is never restarted from zero");
        Equal(true, coordinator.IsNativeFilmNarrationPlaying, "and is still playing");
    }

    /// <summary>
    /// Root's third seam. A cue spoken from a film's deferred schedule is a clip with
    /// its own life on the device: it is still talking after the schedule that
    /// produced it has been dropped, after the schedule has run out, and after the
    /// film itself has gone. Every way of losing the film has to take it back.
    /// </summary>
    private static void ADeferredCueClipDiesWithTheFilmItDescribes()
    {
        // Each case is a different way the film stops being what is on screen. The
        // first four are what a native tick can see; the last two are the host.
        var cases = new (string What, Action<FakeAddressSpace, Fixture> Apply)[]
        {
            ("the film ended", (memory, f) =>
            {
                memory.SetFilm(0, active: false);
                f.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(30));
            }),
            ("the player skipped it", (memory, f) =>
            {
                memory.MoviesSkipped = 1;
                f.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(30));
            }),
            ("its frame stopped reading", (memory, f) =>
            {
                memory.MovieFrameReadable = false;
                f.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(30));
            }),
            ("the command byte changed hands", (memory, f) =>
            {
                memory.MovieCommand = FieldMovieNarrationSample.CommandStopMovie;
                f.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(30));
            }),
            ("another film took over", (memory, f) =>
            {
                memory.SetFilm(OtherCatalogFilm, active: true);
                memory.MovieFrame = 0;
                f.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(30));
            }),
            ("the whole film state stopped reading", (memory, f) =>
            {
                memory.FilmStateReadable = false;
                f.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(30));
            }),
            ("the window lost the foreground", (_, f) =>
                f.Coordinator.SuspendNativeFilmNarration(
                    FieldMovieNarrationStopReason.Suspended)),
            ("the session was unloaded", (_, f) =>
                f.Coordinator.SuspendNativeFilmNarration(FieldMovieNarrationStopReason.Unloaded)),
            ("the coordinator was reset", (_, f) => f.Coordinator.Reset()),
        };

        foreach (var (what, apply) in cases)
        {
            var fixture = SpeakingADeferredCue(what);
            apply(fixture.Memory, fixture);
            Equal(false, fixture.Clip.IsPlaying, $"{what}: the cue's clip stops");
            Equal(1, fixture.Clip.Stops, $"{what}: exactly once");
        }
    }

    /// <summary>
    /// The control for the case above, and the reason ownership is tracked at all.
    /// One film runs across several fields - the Highwind sequence does - and its cue
    /// is about the film, not about the room. A field change must leave it alone.
    /// </summary>
    private static void ADeferredCueClipSurvivesAFieldChangeUnderTheSameFilm()
    {
        var fixture = SpeakingADeferredCue("the control");

        // The story moves to the next field while the same verified film runs on.
        fixture.Memory.FieldId = Nivl;
        fixture.Memory.MovieFrame = 15 * 22;
        fixture.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(22));
        Equal(true, fixture.Clip.IsPlaying,
            "a field change under the same film must not stop the film's own cue");

        // A field-bound description would have gone, which is what makes the two
        // lifetimes different rather than the same rule written twice.
        Equal(true,
            fixture.Coordinator.Observe(Snapshot(Nivl, 10, 9, Timestamp.AddSeconds(22))),
            "the new field queues its own cue");
        Equal(true, fixture.Clip.IsPlaying, "and that alone still does not stop the film's cue");

        // And the film ending does stop it, so the survival above is ownership and
        // not a clip nothing can reach.
        fixture.Memory.SetFilm(0, active: false);
        fixture.Coordinator.ObserveNativeFilm(Timestamp.AddSeconds(40));
        Equal(false, fixture.Clip.IsPlaying, "the film ending stops it");
    }

    /// <summary>
    /// Drives the real adapter to the state every case above starts from: a film
    /// playing its own recording, the game talking over it so the recording gives way
    /// to its cue schedule, and one of those cues now being spoken by a clip.
    /// </summary>
    private static Fixture SpeakingADeferredCue(string what)
    {
        var fixture = WithADeferredCueDue(what);
        Equal(true,
            fixture.Coordinator.TryDeliverDeferredFilmCue(
                Timestamp.AddSeconds(12), null, _ => true, out var delivered, out _),
            $"{what}: the film's cue is delivered");
        Equal(CueText, delivered, $"{what}: it is the cue whose moment it is");
        Equal(1, fixture.Clip.Starts, $"{what}: in the recorded voice");
        Equal(true, fixture.Clip.IsPlaying, $"{what}: and it is still playing");
        return fixture;
    }

    /// <summary>
    /// The same film, stopped one step earlier: its recording has given way, its cue
    /// schedule has taken over, and the cue whose moment it is has not been offered
    /// to anybody yet.
    /// </summary>
    private static Fixture WithADeferredCueDue(string what)
    {
        var memory = new FakeAddressSpace { Module = 1, FieldId = Gldst };
        var filmOutput = new FakeOutput();
        var clip = new FakeOutput();
        CutsceneVoicePlayer? voice = null;
        var narration = new FieldMovieNarrationTracker(
            _ => filmOutput,
            _ => { },
            FieldPositionReader.FieldModule,
            _ => [new MovieNarrationCue(10d, 16d, CueText)],
            (owner, reason) => voice?.StopIfOwnedBy(owner, reason));
        voice = new CutsceneVoicePlayer(
            Manifest((CueText, 30d)), _ => clip, _ => { }, () => narration.IsPlaying);
        var coordinator = Create(memory, narration, voice);

        memory.SetFilm(CatalogFilm, active: true);
        memory.MovieFrame = 0;
        coordinator.ObserveNativeFilm(Timestamp);
        Equal(true, coordinator.IsNativeFilmNarrationPlaying, $"{what}: the film's recording starts");

        // The game puts its own words on screen eleven seconds in. The recording has
        // no way to duck, so it stops and the rest of the film is described from its
        // cue windows instead.
        memory.MovieFrame = 15 * 11;
        memory.ActiveMessageCount = 1;
        coordinator.ObserveNativeFilm(Timestamp.AddSeconds(11), () => true);
        Equal(false, coordinator.IsNativeFilmNarrationPlaying,
            $"{what}: the recording gives way to the game's own words");

        // The dialogue closes and the cue whose moment this is gets said - in the
        // recorded voice, which is a clip on the same device with a long way to run.
        memory.ActiveMessageCount = 0;
        memory.MovieFrame = 15 * 12;
        coordinator.ObserveNativeFilm(Timestamp.AddSeconds(12));
        Equal(0, clip.Starts, $"{what}: nothing has said the cue yet");

        return new Fixture(memory, coordinator, clip, filmOutput);
    }

    private sealed record Fixture(
        FakeAddressSpace Memory,
        Steam2026FieldCutsceneDescriptionCoordinator Coordinator,
        FakeOutput Clip,
        FakeOutput FilmOutput);

    private static Steam2026FieldCutsceneDescriptionCoordinator Create(
        FakeAddressSpace memory,
        FieldMovieNarrationTracker narration,
        CutsceneVoicePlayer voice) =>
        new(memory, Cues(), narration, voice);

    /// <summary>
    /// Three plain script descriptions in each field, at addresses no film anchor
    /// claims, so the film narration path reports <c>NotDescribed</c> and the
    /// ordinary spoken-description path is what runs.
    /// </summary>
    private static IEnumerable<FieldCutsceneDescriptionCue> Cues()
    {
        foreach (var fieldId in new[] { Gldst, Nivl })
        {
            yield return new FieldCutsceneDescriptionCue(
                fieldId, 7, 3, 10, First, FieldOpcodeAddressResolver.OpcodeRequestIndex);
            yield return new FieldCutsceneDescriptionCue(
                fieldId, 7, 3, 20, Second, FieldOpcodeAddressResolver.OpcodeRequestIndex);
            yield return new FieldCutsceneDescriptionCue(
                fieldId, 7, 3, 30, "Nobody recorded this one.",
                FieldOpcodeAddressResolver.OpcodeRequestIndex);
        }
    }

    private static Steam2026FieldCutsceneIngressSnapshot Snapshot(
        int fieldId, int byteIndex, int sequence, DateTime capturedUtc) =>
        new(
            sequence,
            capturedUtc,
            new FieldScriptContext(
                fieldId, 7, 3, byteIndex, FieldOpcodeAddressResolver.OpcodeRequestIndex));

    private static CutsceneVoiceManifest Manifest(params (string Text, double Seconds)[] entries) =>
        CutsceneVoiceManifest.Parse(
            "{ \"entries\": [" + string.Join(",", entries.Select(entry =>
                $"{{ \"text\": {System.Text.Json.JsonSerializer.Serialize(entry.Text)}, " +
                $"\"file\": \"{CutsceneVoiceManifest.FileNameFor(entry.Text)}\", " +
                $"\"duration_seconds\": " +
                $"{entry.Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} }}")) +
            "] }");

    private sealed class FakeAddressSpace : ILegacyAddressSpace
    {
        private const uint ScriptContext = 0x00700000;

        public byte Module { get; set; } = 1;
        public ushort FieldId { get; set; }
        public byte ActiveMessageCount { get; set; }
        public byte Disc { get; set; } = 1;
        public byte MovieCommand { get; set; } = FieldMovieNarrationSample.CommandStartMovie;
        public byte MoviesSkipped { get; set; }
        public ushort MovieFrame { get; set; }

        /// <summary>Whether the film's own frame counter still reads.</summary>
        public bool MovieFrameReadable { get; set; } = true;

        /// <summary>Whether the film's active flag and number still read at all.</summary>
        public bool FilmStateReadable { get; set; } = true;

        private ushort movieActive;
        private ushort movieNumber;

        public void SetFilm(int number, bool active)
        {
            movieNumber = (ushort)number;
            movieActive = active ? (ushort)1 : (ushort)0;
        }

        public bool TryRead(uint virtualAddress, Span<byte> destination)
        {
            switch (virtualAddress)
            {
                case (uint)FieldPositionReader.AddressCurrentModule when destination.Length == 1:
                    destination[0] = Module;
                    return true;
                case (uint)FieldAudibleCueStateReader.AddressActiveFieldMessageCount
                    when destination.Length == 1:
                    destination[0] = ActiveMessageCount;
                    return true;
                case (uint)FieldAudibleCueStateReader.AddressFieldScriptContextPointer
                    when destination.Length == 4:
                    return Write(destination, ScriptContext);
                case ScriptContext + FieldAudibleCueStateReader.FieldScriptContextStateOffset
                    when destination.Length == 1:
                    destination[0] = FieldMovieNarrationPolicy.MovieHandlerStateInProgress;
                    return true;
                case ScriptContext + FieldAudibleCueStateReader.FieldScriptContextPhaseOffset
                    when destination.Length == 2:
                    return Write(destination, (ushort)FieldMovieNarrationPolicy.MovieHandlerPhaseYielding);
                case (uint)FieldPositionReader.AddressFieldId when destination.Length == 2:
                    return Write(destination, FieldId);
                case (uint)FieldAudibleCueStateReader.AddressFieldBackgroundMovieMode when destination.Length == 1:
                    destination[0] = 0;
                    return true;
                case (uint)FieldAudibleCueStateReader.AddressFieldMovieActive when destination.Length == 2:
                    return FilmStateReadable && Write(destination, movieActive);
                case (uint)FieldAudibleCueStateReader.AddressFieldMovieNumber when destination.Length == 2:
                    return FilmStateReadable && Write(destination, movieNumber);
                case (uint)MovieFilmNameResolver.AddressMovieDisc when destination.Length == 1:
                    destination[0] = Disc;
                    return true;
                case (uint)FieldAudibleCueStateReader.AddressFieldMovieCommand
                    when destination.Length == 1:
                    destination[0] = MovieCommand;
                    return true;
                case (uint)FieldAudibleCueStateReader.AddressFieldMoviesSkipped
                    when destination.Length == 1:
                    destination[0] = MoviesSkipped;
                    return true;
                case (uint)FieldAudibleCueStateReader.AddressFieldMovieFrame
                    when destination.Length == 2:
                    return MovieFrameReadable && Write(destination, MovieFrame);
                default:
                    return false;
            }
        }

        private static bool Write(Span<byte> destination, ushort value)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(destination, value);
            return true;
        }

        private static bool Write(Span<byte> destination, uint value)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(destination, value);
            return true;
        }
    }

    private sealed class FakeOutput : IFieldMovieNarrationOutput, IFieldMovieNarrationPause
    {
        private bool playing;

        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public bool IsPlaying => playing;
        public bool Paused { get; private set; }

        public bool SetPaused(bool paused)
        {
            if (!playing) return false;
            Paused = paused;
            return true;
        }

        /// <summary>The clip reaching its own end, which is not a stop.</summary>
        public void Finish() => playing = false;

        public bool Start(string reason)
        {
            Starts++;
            playing = true;
            return true;
        }

        public bool Stop(string reason)
        {
            if (playing)
            {
                Stops++;
            }

            playing = false;
            return true;
        }

        public void Dispose() => playing = false;
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"x64 cutscene voice adapter - {label}: expected {expected}, got {actual}.");
        }
    }
}
