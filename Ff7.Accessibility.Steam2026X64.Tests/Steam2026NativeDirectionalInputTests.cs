using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Reflection;
using Ff7.Accessibility.Core;
using Ff7.Accessibility.LegacyLayout;
using Ff7.Accessibility.Reloaded;
using Ff7.Accessibility.Runtime.Abstractions;
using Ff7.Accessibility.Steam2026X64;
using Ff7.Accessibility.Steam2026X64.Runtime;
using Ff7.Accessibility.Steam2026X64.Runtime.Field;
using Ff7.Accessibility.Steam2026X64.Runtime.Input;
using Reloaded.Hooks;

/// <summary>
/// Automatic movement on the Steam 2026 host, from the commanded direction to the
/// direction the game itself is holding.
///
/// <para>What these exist to stop happening again: the x64 runtime pressed the keys the
/// guest control table names with <c>SendInput</c>, reported every transition inserted,
/// and the party did not move - because that table is the <em>output</em> of the host's own
/// <c>IDirectInputDeviceA::GetDeviceState</c> shim, which synthesizes a legacy DIK array
/// from its own logical actions rather than watching those keys. The presses did reach
/// something, though: numpad 2 is NVDA's read-current-character command, and the player
/// heard "blank" over and over.</para>
///
/// <para>So the assertions here are about the game's state and the game's direction, never
/// about an emission having been accepted.</para>
/// </summary>
internal static class Steam2026NativeDirectionalInputTests
{
    private const uint ControlTable = 0x009A85E8;
    private const int ControlTableLength = 3 * 0x64;
    private const uint Keyboard = Steam2026NativeDirectInputKeyboardHook.ExpectedGuestDestination;
    private const int StateLength = Steam2026NativeDirectInputKeyboardHook.KeyboardStateLength;
    private const nint Device = 0x4321;

    // The live bank-0 tokens of the running game, captured from its own memory: the
    // numeric keypad, which is also why SendInput was talking to the screen reader.
    private const byte TokenUp = 0x48;
    private const byte TokenRight = 0x4D;
    private const byte TokenDown = 0x50;
    private const byte TokenLeft = 0x4B;

    private static readonly DateTime Start = new(2026, 9, 11, 16, 0, 0, DateTimeKind.Utc);

    public static void Run()
    {
        TheRegistrationRecordIsWhatAuthorizesTheHook();
        ACommandedDirectionBecomesTheDirectionTheGameHolds();
        ADiagonalIsBothCardinalsAndSurvivesEveryPoll();
        ADirectionChangeReplacesTheOldOne();
        WorldSubmarineThrustReachesConfirmAndYawReleasesIt();
        LettingGoNeedsNoWriteAndLeavesNothingBehind();
        ARemappedControlTableIsFollowedRatherThanAssumed();
        WhatThePlayerIsHoldingIsNeverTakenAway();
        NothingIsWrittenOnTheCallsThatAreNotOurs();
        AStaleOrUnfocusedDirectionIsNotDelivered();
        NearAFlytrapTheGuestsOwnPollsEndTheHold();
        NearAFlytrapASlowScanStillDrivesTheGuest();
        AnInputOwnerCanRetireItsKeysBeforeTheWorkerSeesTheTransition();
        PressesNeedTheOverlayAndReleasesNeverFail();
        TheRealGuestWritePathLandsInTheGamesOwnPage();
        TheProductionDetourInstallsOverARealNativeFunction();
        AutowalkUsesTheNativeSink();
        CondorJumpUsesTheNativeKeyboard();
        BikeSteeringStaysInTheNativeKeyboardBeyondTheLease();
        BikeSteeringOnlyRenewsSuccessfulOwnedInput();
    }

    private static void CondorJumpUsesTheNativeKeyboard()
    {
        foreach (var hash in new[] { Steam2026Fingerprint.SupportedSha256, Steam2026Fingerprint.GogSha256 })
        {
            ReplayCondorJump(hash, mode: 1, cursorAddress: 0x00CBCCC0);
            ReplayCondorJump(hash, mode: 3, cursorAddress: 0x00C75268);
        }
    }

    private static void ReplayCondorJump(string hash, int mode, uint cursorAddress)
    {
        var fixture = FieldObservationFixture.CreatePopulated();
        var fingerprint = new Steam2026FingerprintResult(
            new RuntimeIdentity(Steam2026Fingerprint.SupportedRuntimeId,
                Path.GetFullPath("FFVII.exe"), hash, true, ""),
            true, string.Empty);
        foreach (var page in new uint[]
                 {
                     0x00901000, 0x00C60000, 0x00C62000, 0x00C72000, 0x00C74000,
                     0x00C75000, 0x00CBC000, 0x00CBD000, 0x00CBE000
                 })
        {
            fixture.Write(page, new byte[0x1000]);
        }

        const int module = 9;
        const byte remappedDown = 0xD0;
        const short targetY = 650;
        WriteInt(0x00C74C50, mode);
        WriteInt(0x00C625D4, 2); // A running battle has already initialized.
        WriteInt(0x00C60AA4, 1); // One loaded collision record.
        WriteInt(0x00C60AD0, 1);
        WriteInt(0x00C60AE8, 700);
        WriteShort(0x00C752B4, 1);
        fixture.WriteByte(FieldPositionReader.AddressCurrentModule, module);
        WriteShort(0x00CBCCC0, 230);
        WriteShort(0x00CBCCC2, 445);
        WriteShort(0x00C75268, 230);
        WriteShort(0x00C7526A, 445);
        WriteShort(0x00CBCCD8, 1); // Ally slot 0 is allocated.
        WriteShort(0x00CBCCDE, 1); // Fighter.
        fixture.Write(0x00CBCCE8, [200, 200, 30]);
        WriteShort(0x00CBCD20, 230);
        WriteShort(0x00CBCD22, targetY);
        fixture.Write(ControlTable, new byte[ControlTableLength]);
        WriteInt(ControlTable + 0x64 + 14 * 4, remappedDown);

        var now = Start;
        Steam2026ResearchObservationPump? pump = null;
        var sink = new Steam2026NativeDirectionalInputSink(
            now: () => now, deliveryIsAllowed: () => pump?.MayDeliverCondorInputNow == true);
        var native = new WritableFakeNativeMemory(fixture.Native);
        var addressSpace = ValidatedTranslatedX86AddressSpaceFactory.Create(
            fingerprint, FieldObservationFixture.ModuleBase, native, native);
        using var hook = Steam2026NativeDirectInputKeyboardHook.CreateForOverlayTest(
            sink, addressSpace, addressSpace, (_, _, _) =>
            {
                fixture.Write(Keyboard, new byte[StateLength]);
                return 0;
            }, () => now);
        pump = new Steam2026ResearchObservationPump(fingerprint,
            FieldObservationFixture.ModuleBase, fixture.Native, TimeSpan.FromMilliseconds(100),
            new AccessibilityConfig(), sink);

        try
        {
            var opening = pump.ObserveCondorBattle(module, false, now,
                [CondorNavigationAction.NextTarget, CondorNavigationAction.JumpToTarget]);
            Equal(true, opening.Any(line => line.Text == "Moving."),
                $"the Fort Condor navigator accepts a jump in mode {mode}");

            for (var frame = 1; frame <= 8; frame++)
            {
                now += TimeSpan.FromMilliseconds(100);
                _ = pump.ObserveCondorBattle(module, false, now);
                Equal((byte)0x80, KeyboardState(), $"the game sees remapped Down on frame {frame}");
                WriteInt(0x00C72E80, 0x4000); // Acknowledgement from the game update.
                WriteShort(cursorAddress + 2, (short)(445 + frame * 5));
            }

            if (mode == 3)
            {
                WriteInt(0x00C625E0, CondorBattleSnapshot.PauseModalState);
                Equal((byte)0, KeyboardState(), "a pause stops delivery on the game's next poll");
                now += TimeSpan.FromMilliseconds(100);
                _ = pump.ObserveCondorBattle(module, false, now);
                WriteInt(0x00C625E0, 0);
                Equal((byte)0, KeyboardState(), "closing the pause does not restart the cancelled jump");
            }
            else
            {
                WriteShort(cursorAddress + 2, targetY);
                now += TimeSpan.FromMilliseconds(100);
                var arrived = pump.ObserveCondorBattle(module, false, now);
                Equal(true, arrived.Any(line => line.Text == "Moving stopped."), "arrival is spoken");
                Equal((byte)0, KeyboardState(), "arrival releases the native keyboard hold");
            }
        }
        finally
        {
            pump.ResetCondorBattle();
        }

        byte KeyboardState()
        {
            Equal(0, hook.InvokeForTest(Device, StateLength, Keyboard), "the game's keyboard poll succeeds");
            return addressSpace.TryReadByte(Keyboard + remappedDown, out var value)
                ? value
                : throw new InvalidOperationException("The game's keyboard buffer is unreadable.");
        }

        void WriteInt(uint address, int value) => fixture.Write(address, BitConverter.GetBytes(value));
        void WriteShort(uint address, short value) => fixture.Write(address, BitConverter.GetBytes(value));
    }

    private static void BikeSteeringStaysInTheNativeKeyboardBeyondTheLease()
    {
        var host = new FakeHost();
        var config = new AccessibilityConfig { EnableHighwaySteeringGuidance = false };
        using var coordinator = host.CreateBikeCoordinator(config);
        for (var ms = 0; ms <= 1600; ms += 100)
        {
            if (ms > 0) host.Advance(TimeSpan.FromMilliseconds(100));
            coordinator.Update(host.Now, true, true, false, false);
            host.Poll();
            Equal(FieldNavigationInput.Up, host.ObservedDirection(),
                $"unchanged bike direction remains in the game's rebuilt keyboard at {ms} ms");
        }
        coordinator.Update(host.Now, true, true, false, true);
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "F8 manual mode releases the native bike direction immediately");
        host.Advance(TimeSpan.FromMilliseconds(700));
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "manual mode never renews or restores automatic input");
        coordinator.Update(host.Now, true, true, false, true);
        host.Poll();
        Equal(FieldNavigationInput.Up, host.ObservedDirection(), "return to automatic mode acquires its direction");
        host.IsForeground = false;
        coordinator.Update(host.Now, true, false, false, false);
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "background ownership releases native bike keys");
        host.IsForeground = true;
        host.Advance(TimeSpan.FromMilliseconds(700));
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "focus restoration alone cannot resurrect released bike keys");
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.Up, host.ObservedDirection(), "valid foreground bike poll reacquires steering");
        host.Advance(Steam2026NativeDirectionalInputSink.Freshness + TimeSpan.FromMilliseconds(1));
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "stopped coordinator still lets its lease expire");
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.Up, host.ObservedDirection(), "a valid update restores an expired lease");
        coordinator.Update(host.Now, false, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "module exit releases native bike input");
    }

    private static void BikeSteeringOnlyRenewsSuccessfulOwnedInput()
    {
        var refused = new FakeHost();
        var refusedRenewals = 0;
        using var refusedCoordinator = refused.CreateBikeCoordinator(
            new AccessibilityConfig { EnableHighwaySteeringGuidance = false }, _ => refusedRenewals++);
        refused.Hook.Dispose();
        refusedCoordinator.Update(refused.Now, true, true, false, false);
        Equal(0, refusedRenewals, "a refused native key press cannot renew ownership");

        var host = new FakeHost();
        var config = new AccessibilityConfig { EnableHighwaySteeringGuidance = false };
        var renewals = 0;
        using var coordinator = host.CreateBikeCoordinator(config, _ => renewals++);
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.Up, host.ObservedDirection(), "the verified bike state acquires native keys");
        var acceptedRenewals = renewals;
        Equal(true, acceptedRenewals > 0, "accepted owned input renews its lease");
        host.SetBikeModule(0);
        host.HostHeldTokens = [TokenLeft];
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.Left, host.ObservedDirection(), "unavailable snapshots release automatic keys and preserve physical input");
        Equal(acceptedRenewals, renewals, "unavailable native state never renews keys");
        host.SetBikeModule(HighwayStateReader.HighwayModule);
        host.HostHeldTokens = [];
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.Up, host.ObservedDirection(), "coherent state recovery reacquires native input");
        acceptedRenewals = renewals;
        config.EnableHighwayAccessibility = false;
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "disabling accessibility releases owned native input");
        Equal(acceptedRenewals, renewals, "disabled accessibility never renews keys");
        config.EnableHighwayAccessibility = true;
        coordinator.Update(host.Now, true, true, false, false);
        host.Poll();
        Equal(FieldNavigationInput.Up, host.ObservedDirection(), "enabled ownership can reacquire native input");
        acceptedRenewals = renewals;
        coordinator.Update(host.Now, true, true, false, true);
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "manual mode releases native steering");
        Equal(acceptedRenewals, renewals, "manual mode never renews keys");
        coordinator.Update(host.Now, true, true, false, true);
        acceptedRenewals = renewals;
        host.IsForeground = false;
        coordinator.Update(host.Now, true, false, false, false);
        host.Poll();
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "background mode releases native steering");
        Equal(acceptedRenewals, renewals, "background mode never renews keys");
    }

    /// <summary>
    /// The hook is allowed nowhere except the function the host's own named registration
    /// table still points at, under the name it is registered with, with the argument
    /// count this detour's ABI declares, and with the entry bytes that were decompiled.
    /// The live prefix is the only usable signature: this image's code is encrypted on
    /// disk.
    /// </summary>
    private static void TheRegistrationRecordIsWhatAuthorizesTheHook()
    {
        var memory = CreateRegisteredImage();
        Equal(
            true,
            Steam2026NativeDirectInputKeyboardHook.TryValidateRegistration(
                ImageBase, ImageSize, memory, out var hostAddress, out var diagnostic),
            $"the evidenced registration validates ({diagnostic})");
        Equal(
            ImageBase + Steam2026NativeDirectInputKeyboardHook.GetDeviceStateRva,
            hostAddress,
            "the validated address is the registered one");

        foreach (var (name, corrupt) in new (string, Action<FakeNativeMemoryReader>)[]
                 {
                     ("a record pointing somewhere else", m => m.Write(
                         ImageBase + Steam2026NativeDirectInputKeyboardHook.RegistrationRecordRva
                             + sizeof(ulong),
                         BitConverter.GetBytes(ImageBase + 0x00001000))),
                     ("a record registered under another name", m => m.Write(
                         ImageBase + Steam2026NativeDirectInputKeyboardHook.RegistrationRecordRva,
                         BitConverter.GetBytes(ImageBase + 0x00002000))),
                     ("the one-argument shape Acquire uses", m => m.Write(
                         ImageBase + Steam2026NativeDirectInputKeyboardHook.RegistrationRecordRva
                             + (2 * sizeof(ulong)),
                         BitConverter.GetBytes(0x0000000100000001UL))),
                     ("a name that does not read back", m => m.Write(
                         ImageBase + Steam2026NativeDirectInputKeyboardHook.NameRva,
                         "IDirectInputDeviceA::GetDeviceData\0"u8.ToArray())),
                     ("a different live prefix", m => m.Write(
                         ImageBase + Steam2026NativeDirectInputKeyboardHook.GetDeviceStateRva,
                         [0xE9, 0x00, 0x00, 0x00, 0x00])),
                     ("code that is not executable", m =>
                     {
                         m.ClearRegions();
                         m.MapRegion(
                             ImageBase,
                             ImageSize,
                             ImageBase,
                             isCommitted: true,
                             isExecutable: false);
                     }),
                 })
        {
            var tampered = CreateRegisteredImage();
            corrupt(tampered);
            Equal(
                false,
                Steam2026NativeDirectInputKeyboardHook.TryValidateRegistration(
                    ImageBase, ImageSize, tampered, out _, out _),
                $"{name} is refused");
        }
    }

    private static void ACommandedDirectionBecomesTheDirectionTheGameHolds()
    {
        var host = new FakeHost();
        host.Command(FieldNavigationInput.Down);

        Equal(0, host.Poll(), "the host's own call still returns its own result");
        Equal((byte)0x80, host.State(TokenDown), "the game's keyboard state holds the Down key");
        Equal(
            FieldNavigationInput.Down,
            host.ObservedDirection(),
            "and the game's logical direction is Down");
        Equal(1, host.Overlays, "one byte was written for one direction");
    }

    private static void WorldSubmarineThrustReachesConfirmAndYawReleasesIt()
    {
        var allowed = true;
        var host = new FakeHost(deliveryGate: () => allowed);
        host.CommandWorldSubmarine(FieldNavigationInput.None, thrust: true);
        host.Poll();
        Equal((byte)0x80, host.State(0x2D), "world-map thrust reaches native Confirm");
        Equal(FieldNavigationInput.None, host.ObservedDirection(), "forward thrust never presses Up to descend");
        host.CommandWorldSubmarine(FieldNavigationInput.Left, thrust: false);
        host.Poll();
        Equal((byte)0, host.State(0x2D), "turning in place releases thrust on next native poll");
        Equal(FieldNavigationInput.Left, host.ObservedDirection(), "world yaw reaches native Left");
        host.CommandWorldSubmarine(FieldNavigationInput.Down, thrust: false);
        host.Poll();
        Equal(FieldNavigationInput.Down, host.ObservedDirection(), "safe-depth recovery reaches native Down alone");
        host.CommandWorldSubmarine(FieldNavigationInput.None, thrust: true);
        allowed = false;
        host.Poll();
        Equal((byte)0, host.State(0x2D), "lost native ownership suppresses thrust before worker scan");
        allowed = true;
        host.IsForeground = false;
        host.Poll();
        Equal((byte)0, host.State(0x2D), "lost foreground suppresses native world thrust");
        host.IsForeground = true;
        host.Advance(Steam2026NativeDirectionalInputSink.Freshness + TimeSpan.FromMilliseconds(1));
        host.Poll();
        Equal((byte)0, host.State(0x2D), "expired coordinator lease stops thrust");
    }

    private static void ADiagonalIsBothCardinalsAndSurvivesEveryPoll()
    {
        // Up and Left are 0x48 and 0x4B - the same four-byte word - so this also covers the
        // second of the two writes not undoing the first.
        foreach (var diagonal in new[] { FieldNavigationInput.UpLeft, FieldNavigationInput.DownRight })
        {
            AssertDiagonalHolds(diagonal);
        }
    }

    private static void AssertDiagonalHolds(FieldNavigationInput diagonal)
    {
        var host = new FakeHost();
        host.Command(diagonal);

        // Two seconds of polls with nothing else happening. The shim rebuilds the buffer
        // every time, so a direction that is only marked once would last a single frame.
        for (var frame = 0; frame < 120; frame++)
        {
            host.Advance(TimeSpan.FromMilliseconds(16));
            host.Renew();
            _ = host.Poll();
            Equal(
                diagonal,
                host.ObservedDirection(),
                $"{diagonal} is still held on frame {frame}");
        }

        var down = diagonal == FieldNavigationInput.DownRight;
        Equal((byte)(down ? 0x80 : 0x00), host.State(TokenDown), "Down");
        Equal((byte)(down ? 0x80 : 0x00), host.State(TokenRight), "and Right");
        Equal((byte)(down ? 0x00 : 0x80), host.State(TokenUp), "or Up");
        Equal((byte)(down ? 0x00 : 0x80), host.State(TokenLeft), "and Left");
    }

    private static void ADirectionChangeReplacesTheOldOne()
    {
        var host = new FakeHost();
        host.Command(FieldNavigationInput.Down);
        _ = host.Poll();
        host.Command(FieldNavigationInput.Left);
        _ = host.Poll();

        Equal((byte)0x00, host.State(TokenDown), "the old direction is gone");
        Equal((byte)0x80, host.State(TokenLeft), "and the new one is held");
        Equal(FieldNavigationInput.Left, host.ObservedDirection(), "the game turns left");
    }

    /// <summary>
    /// Releasing is the absence of a write. The shim clears and rebuilds all 256 bytes on
    /// its next poll, so nothing has to be undone - and nothing may be, because the bytes
    /// it has just written are the player's.
    /// </summary>
    private static void LettingGoNeedsNoWriteAndLeavesNothingBehind()
    {
        var host = new FakeHost();
        host.Command(FieldNavigationInput.Down);
        _ = host.Poll();
        var written = host.Overlays;

        host.Command(FieldNavigationInput.None);
        _ = host.Poll();
        Equal((byte)0x00, host.State(TokenDown), "the key is not held any more");
        Equal(
            FieldNavigationInput.None,
            host.ObservedDirection(),
            "and the game is holding no direction");
        Equal(written, host.Overlays, "letting go wrote nothing at all");
    }

    /// <summary>
    /// The bytes come from the live control table, not from a constant. A player who has
    /// remapped the legacy keys moves on the keys they chose - here an extended token,
    /// which is the case the resolver splits into a scan code and a flag and this sink has
    /// to put back together.
    /// </summary>
    private static void ARemappedControlTableIsFollowedRatherThanAssumed()
    {
        const byte remappedDown = 0xD0;
        var host = new FakeHost(downToken: remappedDown);
        host.Command(FieldNavigationInput.Down);
        _ = host.Poll();

        Equal((byte)0x80, host.State(remappedDown), "the remapped Down key is the one held");
        Equal((byte)0x00, host.State(TokenDown), "and the stock one is untouched");
        Equal(
            FieldNavigationInput.Down,
            host.ObservedDirection(),
            "the game reads its own mapping and moves down");
    }

    private static void WhatThePlayerIsHoldingIsNeverTakenAway()
    {
        // 0x51 shares the four-byte word the Down token lives in, which is the byte only a
        // read-modify-write keeps: an overlay that simply stored the word would erase it.
        const byte sameWordAsDown = 0x51;
        var host = new FakeHost();
        host.HostHeldTokens = [TokenLeft, sameWordAsDown];
        host.Command(FieldNavigationInput.Down);
        _ = host.Poll();

        Equal((byte)0x80, host.State(TokenLeft), "the player's own key survives the overlay");
        Equal(
            (byte)0x80,
            host.State(sameWordAsDown),
            "including one in the same four-byte word as the direction");
        Equal((byte)0x80, host.State(TokenDown), "beside the automatic one");

        // And a direction the host already holds costs no write at all.
        var both = new FakeHost();
        both.HostHeldTokens = [TokenDown];
        both.Command(FieldNavigationInput.Down);
        _ = both.Poll();
        Equal(0, both.Overlays, "a direction the host already holds is left alone");
        Equal((byte)0x80, both.State(TokenDown), "and is still held");
    }

    private static void NothingIsWrittenOnTheCallsThatAreNotOurs()
    {
        var mouse = new FakeHost();
        mouse.Command(FieldNavigationInput.Down);
        _ = mouse.PollRaw(0x10, Keyboard);
        Equal(0, mouse.Overlays, "a 16-byte device state is not a keyboard");

        var failed = new FakeHost { OriginalResult = unchecked((int)0x8007001E) };
        failed.Command(FieldNavigationInput.Down);
        Equal(
            unchecked((int)0x8007001E),
            failed.PollRaw(StateLength, Keyboard),
            "a failed call keeps its own HRESULT");
        Equal(0, failed.Overlays, "and is not written into");

        var elsewhere = new FakeHost();
        elsewhere.Command(FieldNavigationInput.Down);
        _ = elsewhere.PollRaw(StateLength, Keyboard + 0x1000);
        Equal(0, elsewhere.Overlays, "another destination is not the buffer we know");
        Equal(1, (int)elsewhere.Hook.RefusedDestinations, "and it is counted, not ignored");
    }

    private static void AStaleOrUnfocusedDirectionIsNotDelivered()
    {
        var stale = new FakeHost();
        stale.Command(FieldNavigationInput.Down);
        stale.Advance(Steam2026NativeDirectionalInputSink.Freshness + TimeSpan.FromMilliseconds(1));
        _ = stale.Poll();
        Equal(0, stale.Overlays, "a direction nobody renews is not delivered");

        // Renewing it again brings it straight back: the command was never taken off the
        // shared controller behind its back, which would have left it owning a key it
        // could not re-press.
        stale.Renew();
        _ = stale.Poll();
        Equal((byte)0x80, stale.State(TokenDown), "and a renewed one is delivered again");

        var background = new FakeHost();
        background.Command(FieldNavigationInput.Down);
        background.IsForeground = false;
        _ = background.Poll();
        Equal(0, background.Overlays, "nothing is delivered while the game is not in front");
    }

    /// <summary>
    /// Near a Mutant Flytrap a field direction is in the game's keyboard state for the polls its
    /// decision was given and no more. The worker is silent and no time passes - a sped-up game
    /// polls faster than any clock - yet it is gone well inside the 500 ms freshness lease; the
    /// next decision's budget brings it back, and an ordinary direction is unbounded as before.
    /// </summary>
    private static void NearAFlytrapTheGuestsOwnPollsEndTheHold()
    {
        var host = new FakeHost();
        Equal(true, host.PollLease.IsPolled, "the overlay spends the lease");
        host.CommandBounded(FieldNavigationInput.Right, safePolls: 3);
        var first = host.PollAndObserve(12);
        Equal(3, first.Count(direction => direction == FieldNavigationInput.Right), "Right for its three polls");
        Equal(true, first.Skip(3).All(direction => direction == FieldNavigationInput.None),
            "and then nothing, with the worker silent and the clock still");

        host.CommandBounded(FieldNavigationInput.Right, safePolls: 2);
        var second = host.PollAndObserve(12);
        Equal(2, second.Count(direction => direction == FieldNavigationInput.Right), "the next decision's two polls");

        host.Command(FieldNavigationInput.Right);
        Equal(true, host.PollAndObserve(200).All(direction => direction == FieldNavigationInput.Right),
            "an unbounded direction is held on every poll, as before");
    }

    /// <summary>
    /// The scan that decides a direction spends sixteen of the guest's polls on its route work -
    /// 0.10.8's 351 to 530 ms in 622 - with two polls to spare where the leader stands, at this
    /// host's three steps a poll. Counted from a mark taken before that work, as the coordinator
    /// first did, the budget is spent before the press and the guest never sees the key, scan
    /// after scan (root's probe, 2026-11-04). Measured as the coordinator now does, just before
    /// the press, the direction is in the keyboard state for both polls after every scan, and in
    /// no poll of the next scan's work - with the clock still, so no freshness lease is involved.
    /// </summary>
    private static void NearAFlytrapASlowScanStillDrivesTheGuest()
    {
        var position = new FieldPositionSnapshot(FieldPositionReader.FieldModule, 622, 0, 353, -937, 40, 24, 0);
        var planner = new BoundPlanner(2);
        Equal(Steam2026NativeDirectionalInputSink.UnitsPerPoll, new FakeHost().PollLease.UnitsPerPoll,
            "the sink's lease budgets three runs' steps a poll");
        foreach (var fresh in new[] { false, true })
        {
            var host = new FakeHost();
            host.CommandBounded(FieldNavigationInput.Right, safePolls: 0);
            var duringWork = 0;
            var afterPress = 0;
            for (var scan = 0; scan < 8; scan++)
            {
                var scanMark = host.PollLease.Mark();
                duringWork += host.PollAndObserve(16).Count(direction => direction == FieldNavigationInput.Right);
                if (fresh)
                {
                    host.CommandMeasured(FieldNavigationInput.Right, planner, position);
                }
                else
                {
                    host.CommandFromMark(FieldNavigationInput.Right, scanMark, 2);
                }

                afterPress += host.PollAndObserve(2).Count(direction => direction == FieldNavigationInput.Right);
            }

            Equal(0, duringWork, $"{(fresh ? "measured" : "stale")}: no poll of the route work acts on a spent budget");
            Equal(fresh ? 16 : 0, afterPress, fresh
                ? "measured just before the press, both polls act after every slow scan"
                : "counted from before the scan's work, the guest never sees the direction");
        }
    }

    /// <summary>A planner whose jaw leaves this many polls at the sink's pace.</summary>
    private sealed class BoundPlanner(int safe) : IFieldNavigationRoutePlanner, IFieldNavigationFlytrapHoldBound
    {
        public string LastDiagnostic => string.Empty;

        public int? FlytrapSafeFrames(FieldPositionSnapshot position, double unitsPerFrame) =>
            unitsPerFrame == Steam2026NativeDirectionalInputSink.UnitsPerPoll
                ? safe
                : throw new InvalidOperationException($"measured at {unitsPerFrame} a poll");

        public bool TryResolvePlayerTriangle(FieldPositionSnapshot position, out int triangle)
        {
            triangle = -1;
            return false;
        }

        public bool TryBuildRoute(FieldPositionSnapshot position, FieldNavigationTarget target, out FieldNavigationRoutePlan plan)
        {
            plan = null!;
            return false;
        }

        public bool TryGetNextWaypoint(FieldPositionSnapshot position, FieldNavigationTarget target, out FieldNavigationRouteWaypoint waypoint)
        {
            waypoint = default;
            return false;
        }
    }

    private static void AnInputOwnerCanRetireItsKeysBeforeTheWorkerSeesTheTransition()
    {
        var allowed = true;
        var gateThrows = false;
        var host = new FakeHost(deliveryGate: () => gateThrows
            ? throw new InvalidOperationException("native owner unreadable")
            : allowed);
        host.Command(FieldNavigationInput.Down);
        _ = host.Poll();
        Equal((byte)0x80, host.State(TokenDown), "the live owner can drive");

        // A submarine can pause or return to the field between worker ticks. The
        // input poll must drop its commands immediately, preserving physical input.
        allowed = false;
        host.HostHeldTokens = [TokenLeft];
        _ = host.Poll();
        Equal((byte)0, host.State(TokenDown), "retired owner cannot leak into the next screen");
        Equal((byte)0x80, host.State(TokenLeft), "the player's own input still reaches the game");

        allowed = true;
        _ = host.Poll();
        Equal((byte)0x80, host.State(TokenDown), "a temporary pause does not discard commanded keys");
        gateThrows = true;
        _ = host.Poll();
        Equal((byte)0, host.State(TokenDown), "an unreadable native owner refuses delivery");
    }

    private static void PressesNeedTheOverlayAndReleasesNeverFail()
    {
        var detached = new Steam2026NativeDirectionalInputSink(now: () => Start);
        var press = detached.Send([new HighwayKeyboardTransition(TokenDown, IsKeyDown: true)]);
        Equal(0, press.InsertedCount, "a press with no overlay installed is refused");
        Equal(
            true,
            detached.Diagnostic.Contains("overlay is not installed", StringComparison.Ordinal),
            $"and says why ({detached.Diagnostic})");

        var release = detached.Send([new HighwayKeyboardTransition(TokenDown, IsKeyDown: false)]);
        Equal(
            1,
            release.InsertedCount,
            "a release is always accepted, or the shared controller would own a key forever");
    }

    /// <summary>
    /// The same overlay over the production translated address space and its guarded
    /// write, so the byte is proved to land in the page the game's own mapper resolves
    /// rather than in a dictionary that agrees with itself.
    /// </summary>
    private static void TheRealGuestWritePathLandsInTheGamesOwnPage()
    {
        var fixture = FieldObservationFixture.CreatePopulated();
        var native = new WritableFakeNativeMemory(fixture.Native);
        var addressSpace = new TranslatedX86AddressSpace(
            FieldObservationFixture.ModuleBase, native, native);
        Equal(
            true,
            addressSpace.HasExpectedResolverSignature(),
            "the fixture carries the real resolver signature");

        var sink = new Steam2026NativeDirectionalInputSink(now: () => Start);
        using var hook = Steam2026NativeDirectInputKeyboardHook.CreateForOverlayTest(
            sink,
            addressSpace,
            addressSpace,
            (_, byteCount, destination) =>
            {
                // The shim's own behaviour: clear all 256 bytes, then mark what it has.
                for (var index = 0; index < byteCount; index++)
                {
                    fixture.Write(destination + (uint)index, [0]);
                }

                return 0;
            },
            () => Start);

        Equal(
            1,
            sink.Send([new HighwayKeyboardTransition(TokenDown, IsKeyDown: true)]).InsertedCount,
            "the overlay accepts the press");
        Equal(0, hook.InvokeForTest(Device, StateLength, Keyboard), "the call succeeds");
        Equal(1, (int)hook.AppliedOverlays, "one guarded guest write");

        Span<byte> state = stackalloc byte[StateLength];
        Equal(true, addressSpace.TryRead(Keyboard, state), "the guest buffer reads back");
        Equal((byte)0x80, state[TokenDown], "and the game's own page holds the Down key");
    }

    /// <summary>
    /// Autowalk must use native delivery even when no sink is passed to the field
    /// coordinator. An unattached native sink refuses movement instead of sending
    /// Windows key events to the screen reader.
    /// </summary>
    private static void AutowalkUsesTheNativeSink()
    {
        var sink = new Steam2026NativeDirectionalInputSink();
        Equal(
            true,
            ReferenceEquals(
                sink,
                ResolveSink(NavigationAutoWalkController.CreateCurrentProcess(
                    new OverlayGuestMemory(), sink))),
            "the shared auto-walk factory delivers through the sink it is given");

        var fixture = FieldObservationFixture.CreatePopulated();
        fixture.Write(
            (uint)FieldNavigationInputReader.AddressCurrentKeyInput,
            BitConverter.GetBytes(0u));
        fixture.Write(
            (uint)FieldNavigationObjectReader.AddressFieldEventDataPtr,
            BitConverter.GetBytes(0u));
        const uint processId = 42;
        var foregroundInput = new Steam2026ForegroundInputAdapter(
            () => (nint)1, _ => processId, _ => (short)0, processId);
        using var coordinator = new Steam2026FieldNavigationCoordinator(
            new AccessibilityConfig
            {
                EnableFieldNavigationAssistant = true,
                EnableFieldExitProximityCues = false,
                EnableFieldLadderProximityCues = false,
            },
            fixture.Direct,
            foregroundInput,
            new Steam2026FieldObjectObservationReader(
                fixture.Direct, _ => null, _ => null, Array.Empty<FieldNavigationObjectDefinition>()),
            Path.GetTempPath(),
            AppContext.BaseDirectory,
            (_, _) => { },
            _ => { });

        var coordinatorSink = Field<Steam2026NativeDirectionalInputSink>(
            coordinator, "directionalInput");
        var fieldAutoWalk = Field<NavigationAutoWalkController>(coordinator, "autoWalk");
        Equal(
            true,
            ReferenceEquals(
                coordinatorSink,
                ResolveSink(fieldAutoWalk)),
            "the field runtime's own auto walk delivers through the native overlay");
        Equal(
            true,
            ReferenceEquals(coordinatorSink.PollLease, fieldAutoWalk.PollLease),
            "and arms the lease the overlay's own polls spend");

        // The world map's auto walk shares the sink, never the field's lease: its pauses and
        // resets cannot lift a field direction's bound.
        var world = NavigationAutoWalkController.CreateCurrentProcess(new OverlayGuestMemory(), coordinatorSink);
        Equal(false, ReferenceEquals(coordinatorSink.PollLease, world.PollLease), "another controller has its own lease");
        coordinatorSink.PollLease.Arm(new AutoWalkPollBudget(coordinatorSink.PollLease.Mark(), 2));
        world.Suspend();
        world.Reset();
        Equal(true, coordinatorSink.PollLease.IsBounded, "and its suspend and reset leave the field's bound");
        coordinatorSink.PollLease.Disarm();
    }


    /// <summary>
    /// The production detour over a real native function, installed by the real hooking
    /// backend and called through a function pointer - not a delegate standing in for one.
    /// The stub counts its own invocations, so "the original ran exactly once" is observed
    /// rather than arranged, and the overlay has to reach the guest page afterwards.
    ///
    /// <para>A bare test host cannot initialise Reloaded's backend - the NuGet graph
    /// resolves a Reloaded.Memory that dropped the type Reloaded.Assembler was built
    /// against - so that case is reported loudly instead of passing quietly. The isolated
    /// host runner substitutes the loader's own copy and does exercise it.</para>
    /// </summary>
    private static void TheProductionDetourInstallsOverARealNativeFunction()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var page = NativeStub.Allocate();
        if (page == 0)
        {
            Console.WriteLine("Native keyboard overlay: skipped, no executable page.");
            return;
        }

        var counter = page + 0x80;
        NativeStub.WriteCountingStub(page, counter);

        var fixture = FieldObservationFixture.CreatePopulated();
        var native = new WritableFakeNativeMemory(fixture.Native);
        var addressSpace = new TranslatedX86AddressSpace(
            FieldObservationFixture.ModuleBase, native, native);
        for (var index = 0; index < StateLength; index++)
        {
            fixture.Write(Keyboard + (uint)index, [0]);
        }

        // What the host left in the buffer: the player holding Left.
        fixture.Write(Keyboard + TokenLeft, [0x80]);

        var sink = new Steam2026NativeDirectionalInputSink(now: () => Start);
        Steam2026NativeDirectInputKeyboardHook installed;
        try
        {
            installed = Steam2026NativeDirectInputKeyboardHook.CreateOverValidatedAddress(
                sink,
                addressSpace,
                ReloadedHooks.Instance,
                (ulong)page,
                () => Start,
                Console.WriteLine);
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"Native keyboard overlay: INSTALL NOT EXERCISED in this host - {ex.Message}");
            return;
        }

        using (installed)
        {
            Equal(
                1,
                sink.Send([new HighwayKeyboardTransition(TokenDown, IsKeyDown: true)]).InsertedCount,
                "the overlay is installed, so the press is accepted");
            var call = Marshal.GetDelegateForFunctionPointer
                <Steam2026NativeDirectInputKeyboardHook.GetDeviceStateDelegate>(page);
            Equal(0, call(Device, StateLength, Keyboard), "the detour returns the original HRESULT");
            Equal(1L, NativeStub.ReadCounter(counter), "the original ran exactly once");

            Span<byte> state = stackalloc byte[StateLength];
            Equal(true, addressSpace.TryRead(Keyboard, state), "the guest buffer reads back");
            Equal((byte)0x80, state[TokenDown], "the real detour marked the commanded direction");
            Equal((byte)0x80, state[TokenLeft], "and left the player's own key alone");
            Equal(1, (int)installed.AppliedOverlays, "one overlay, through the real backend");
        }
    }

    private static class NativeStub
    {
        private const uint Commit = 0x1000;
        private const uint Reserve = 0x2000;
        private const uint ExecuteReadWrite = 0x40;

        internal static nint Allocate() =>
            VirtualAlloc(0, 0x1000, Commit | Reserve, ExecuteReadWrite);

        /// <summary>
        /// <c>mov rax, counter; inc qword [rax]; xor eax, eax; ret</c> - a real native
        /// function with this ABI's return, and position independent so the backend may
        /// relocate its prologue into a trampoline.
        /// </summary>
        internal static void WriteCountingStub(nint page, nint counter)
        {
            var code = new List<byte> { 0x48, 0xB8 };
            code.AddRange(BitConverter.GetBytes((long)counter));
            code.AddRange([0x48, 0xFF, 0x00, 0x33, 0xC0, 0xC3]);
            Marshal.Copy(code.ToArray(), 0, page, code.Count);
            Marshal.WriteInt64(counter, 0);
        }

        internal static long ReadCounter(nint counter) => Marshal.ReadInt64(counter);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint VirtualAlloc(nint address, nuint size, uint type, uint protect);
    }
    private const ulong ImageBase = 0x0000000140000000;
    private const ulong ImageSize = 0x02100000;

    private static FakeNativeMemoryReader CreateRegisteredImage()
    {
        var memory = new FakeNativeMemoryReader();
        memory.MapRegion(ImageBase, ImageSize, ImageBase, isCommitted: true, isExecutable: true);
        memory.Write(
            ImageBase + Steam2026NativeDirectInputKeyboardHook.RegistrationRecordRva,
            BitConverter.GetBytes(ImageBase + Steam2026NativeDirectInputKeyboardHook.NameRva));
        memory.Write(
            ImageBase + Steam2026NativeDirectInputKeyboardHook.RegistrationRecordRva
                + sizeof(ulong),
            BitConverter.GetBytes(
                ImageBase + Steam2026NativeDirectInputKeyboardHook.GetDeviceStateRva));
        memory.Write(
            ImageBase + Steam2026NativeDirectInputKeyboardHook.RegistrationRecordRva
                + (2 * sizeof(ulong)),
            BitConverter.GetBytes(Steam2026NativeDirectInputKeyboardHook.ExpectedArgumentWord));
        memory.Write(
            ImageBase + Steam2026NativeDirectInputKeyboardHook.NameRva,
            "IDirectInputDeviceA::GetDeviceState\0"u8.ToArray());
        memory.Write(
            ImageBase + Steam2026NativeDirectInputKeyboardHook.GetDeviceStateRva,
            Convert.FromHexString(Steam2026NativeDirectInputKeyboardHook.ExpectedPrefixHex));
        return memory;
    }

    /// <summary>
    /// The host's side of one automatic direction: a guest memory with the control table
    /// the resolver reads, the real shared auto-walk controller commanding directions
    /// through the production sink, and a stand-in for the native shim that clears and
    /// rebuilds the 256-byte state on every poll exactly as the decompiled one does.
    /// </summary>
    private sealed class FakeHost
    {
        private readonly OverlayGuestMemory guest = new();
        private readonly Steam2026NativeDirectionalInputSink sink;
        private readonly NavigationAutoWalkController autoWalk;
        private readonly FieldNavigationInputReader consumer;
        private readonly byte up;
        private readonly byte right;
        private readonly byte down;
        private readonly byte left;

        public FakeHost(
            byte upToken = TokenUp,
            byte rightToken = TokenRight,
            byte downToken = TokenDown,
            byte leftToken = TokenLeft,
            Func<bool>? deliveryGate = null)
        {
            up = upToken;
            right = rightToken;
            down = downToken;
            left = leftToken;
            // The resolver reads all three banks in one go, so the whole table has to be
            // mapped - a partial read is a refusal, not a zero.
            guest.Write(ControlTable, new byte[ControlTableLength]);
            WriteToken(12, up);
            WriteToken(13, right);
            WriteToken(14, down);
            WriteToken(15, left);
            WriteToken(5, 0x2D);
            guest.Write(Keyboard, new byte[StateLength]);
            guest.Write(
                (uint)FieldNavigationInputReader.AddressCurrentKeyInput,
                BitConverter.GetBytes(0u));

            sink = new Steam2026NativeDirectionalInputSink(() => IsForeground, () => Now,
                deliveryGate);
            Hook = Steam2026NativeDirectInputKeyboardHook.CreateForOverlayTest(
                sink, guest, guest, Original, () => Now);
            autoWalk = NavigationAutoWalkController.CreateCurrentProcess(guest, sink, sink.PollLease);
            _ = autoWalk.TryStart(NavigationAutoWalkDomain.Field, routeActive: true);
            consumer = new FieldNavigationInputReader(
                address => guest.ReadUInt32((uint)address));
        }

        public Steam2026NativeDirectInputKeyboardHook Hook { get; }

        public DateTime Now { get; private set; } = Start;

        public bool IsForeground { get; set; } = true;

        public int OriginalResult { get; set; }

        /// <summary>Keys the host itself reports held - the player's own hands.</summary>
        public byte[] HostHeldTokens { get; set; } = [];

        public int Overlays => (int)Hook.AppliedOverlays;

        public void Advance(TimeSpan span) => Now += span;

        /// <summary>What the route asks for this frame, through the real controller.</summary>
        public void Command(FieldNavigationInput direction)
        {
            var result = autoWalk.Drive(
                direction,
                canMove: direction != FieldNavigationInput.None,
                routeActive: true);
            Equal(
                true,
                result.Success,
                $"the shared controller accepted {direction} ({result.Diagnostic})");
            Renew();
        }

        public void Renew() => sink.Renew(Now);

        public AutoWalkPollLease PollLease => sink.PollLease;

        /// <summary>A decision near a Mutant Flytrap, bounded from a mark taken now.</summary>
        public void CommandBounded(FieldNavigationInput direction, int safePolls)
        {
            var result = autoWalk.Drive(
                direction,
                canMove: true,
                routeActive: true,
                pollBudget: new AutoWalkPollBudget(sink.PollLease.Mark(), safePolls));
            Equal(true, result.Success, $"the shared controller accepted {direction} ({result.Diagnostic})");
            Renew();
        }

        /// <summary>A decision armed from a mark the caller took earlier: the coordinator's old order.</summary>
        public void CommandFromMark(FieldNavigationInput direction, AutoWalkPollMark mark, int safePolls)
        {
            var result = autoWalk.Drive(direction, canMove: true, routeActive: true,
                pollBudget: new AutoWalkPollBudget(mark, safePolls));
            Equal(true, result.Success, $"the shared controller accepted {direction} ({result.Diagnostic})");
            Renew();
        }

        /// <summary>A decision measured as the coordinator measures it, just before the press.</summary>
        public void CommandMeasured(FieldNavigationInput direction, IFieldNavigationRoutePlanner planner, FieldPositionSnapshot position)
        {
            var measured = sink.PollLease.ResolveFreshFieldBudget(planner, position, () => position);
            Equal(true, measured.Blocked is null && measured.Handoff is null && measured.Budget is not null,
                $"a measured budget ({measured})");
            var result = autoWalk.Drive(direction, canMove: true, routeActive: true, pollBudget: measured.Budget);
            Equal(true, result.Success, $"the shared controller accepted {direction} ({result.Diagnostic})");
            Renew();
        }

        /// <summary>That many of the game's polls, and the direction it holds after each.</summary>
        public FieldNavigationInput[] PollAndObserve(int polls) =>
            Enumerable.Range(0, polls).Select(_ =>
            {
                _ = Poll();
                return ObservedDirection();
            }).ToArray();

        public HighwayAccessibilityCoordinator CreateBikeCoordinator(AccessibilityConfig config, Action<DateTime>? observeRenewal = null)
        {
            guest.Write((uint)HighwayStateReader.AddressCurrentModule, [HighwayStateReader.HighwayModule]);
            guest.Write((uint)HighwayStateReader.AddressActorTable, new byte[HighwayStateReader.ActorCount * HighwayStateReader.ActorStride]);
            guest.Write((uint)HighwayStateReader.AddressPartyHealth, new byte[HighwayStateReader.PartySlotCount * HighwayStateReader.PartyHealthStride]);
            guest.Write((uint)HighwayStateReader.AddressStoryMode, BitConverter.GetBytes(0));
            guest.Write((uint)HighwayStateReader.AddressScore, BitConverter.GetBytes(0));
            guest.Write((uint)HighwayStateReader.AddressHighScore, BitConverter.GetBytes(0));
            guest.Write((uint)(HighwayStateReader.AddressActorTable + HighwayStateReader.ActorStride + HighwayStateReader.ActorLongitudinalOffset), BitConverter.GetBytes(800 * 256));
            var enemy = (uint)(HighwayStateReader.AddressActorTable + 2 * HighwayStateReader.ActorStride);
            guest.Write(enemy + HighwayStateReader.ActorHitPointsOffset, BitConverter.GetBytes(5));
            guest.Write(enemy + HighwayStateReader.ActorTypeOffset, BitConverter.GetBytes(10));
            guest.Write(enemy + HighwayStateReader.ActorLateralOffset, BitConverter.GetBytes(300 * 256));
            guest.Write(enemy + HighwayStateReader.ActorLongitudinalOffset, BitConverter.GetBytes(150 * 256));
            return new(config, guest, Path.Combine(Path.GetTempPath(), "blind-soldier-bike-no-audio"),
                (_, _) => { }, _ => { }, HighwayAutoSteeringController.CreateCurrentProcess(guest, sink), now =>
                {
                    observeRenewal?.Invoke(now);
                    sink.Renew(now);
                });
        }

        public void SetBikeModule(byte module) =>
            guest.Write((uint)HighwayStateReader.AddressCurrentModule, [module]);

        public void CommandWorldSubmarine(FieldNavigationInput direction, bool thrust)
        {
            if (!autoWalk.IsEnabledFor(NavigationAutoWalkDomain.WorldMap))
                Equal(true, autoWalk.TryStart(NavigationAutoWalkDomain.WorldMap, true), "world input owns the navigator");
            var result = autoWalk.Drive(direction, canMove: true, routeActive: true,
                worldSubmarine: true, holdSubmarineThrust: thrust);
            Equal(true, result.Success, $"native submarine input accepted: {result.Diagnostic}");
            Renew();
        }

        public int Poll() => PollRaw(StateLength, Keyboard);

        public int PollRaw(int byteCount, uint destination) =>
            Hook.InvokeForTest(Device, byteCount, destination);

        public byte State(byte token) =>
            guest.ReadByte(Keyboard + token);

        /// <summary>
        /// The direction the game ends up holding. This is <c>FUN_0041A21E</c>'s contract -
        /// each control bank slot's token is looked up in the DIK array and its logical bit
        /// set - decoded by the production reader the rest of the mod observes.
        /// </summary>
        public FieldNavigationInput ObservedDirection()
        {
            var mask = 0u;
            mask |= Bit(up, FieldNavigationInputReader.UpMask);
            mask |= Bit(right, FieldNavigationInputReader.RightMask);
            mask |= Bit(down, FieldNavigationInputReader.DownMask);
            mask |= Bit(left, FieldNavigationInputReader.LeftMask);
            guest.Write(
                (uint)FieldNavigationInputReader.AddressCurrentKeyInput,
                BitConverter.GetBytes(mask));
            return consumer.Read().Direction;

            uint Bit(byte token, uint bit) => (State(token) & 0x80) != 0 ? bit : 0u;
        }

        private int Original(nint device, int byteCount, uint destination)
        {
            if (OriginalResult != 0)
            {
                return OriginalResult;
            }

            if (byteCount == StateLength && destination == Keyboard)
            {
                guest.Write(destination, new byte[StateLength]);
                foreach (var token in HostHeldTokens)
                {
                    guest.Write(destination + token, [0x80]);
                }
            }

            return 0;
        }

        private void WriteToken(int slot, byte token) =>
            guest.Write(
                ControlTable + ((uint)slot * sizeof(uint)),
                BitConverter.GetBytes((uint)token));
    }

    /// <summary>Guest memory that can be written, which the read-only doubles cannot.</summary>
    private sealed class OverlayGuestMemory : ILegacyAddressSpace, ILegacyMemoryWriter
    {
        private readonly Dictionary<uint, byte> bytes = [];

        public void Write(uint address, IReadOnlyList<byte> values)
        {
            for (var index = 0; index < values.Count; index++)
            {
                bytes[checked(address + (uint)index)] = values[index];
            }
        }

        public bool TryRead(uint virtualAddress, Span<byte> destination)
        {
            if (virtualAddress == 0)
            {
                destination.Clear();
                return false;
            }

            for (var index = 0; index < destination.Length; index++)
            {
                if (!bytes.TryGetValue(virtualAddress + (uint)index, out destination[index]))
                {
                    destination.Clear();
                    return false;
                }
            }

            return true;
        }

        public bool TryWriteInt32(uint virtualAddress, int value)
        {
            if (virtualAddress == 0 || (virtualAddress & 3) != 0)
            {
                return false;
            }

            Write(virtualAddress, BitConverter.GetBytes(value));
            return true;
        }

        public byte ReadByte(uint virtualAddress)
        {
            Span<byte> buffer = stackalloc byte[1];
            return TryRead(virtualAddress, buffer) ? buffer[0] : (byte)0;
        }

        public uint ReadUInt32(uint virtualAddress)
        {
            Span<byte> buffer = stackalloc byte[sizeof(uint)];
            return TryRead(virtualAddress, buffer)
                ? BinaryPrimitives.ReadUInt32LittleEndian(buffer)
                : 0u;
        }
    }

    private sealed class WritableFakeNativeMemory(FakeNativeMemoryReader inner)
        : INativeMemoryReader, INativeMemoryWriter
    {
        public bool TryReadUInt64(ulong address, out ulong value) =>
            inner.TryReadUInt64(address, out value);

        public bool TryRead(ulong address, Span<byte> destination) =>
            inner.TryRead(address, destination);

        public bool TryQueryRegion(ulong address, out NativeMemoryRegion region) =>
            inner.TryQueryRegion(address, out region);

        public bool TryExchangeInt32(ulong hostAddress, int value)
        {
            inner.Write(hostAddress, BitConverter.GetBytes(value));
            return true;
        }
    }

    private static IHighwayKeyboardInputSink? ResolveSink(NavigationAutoWalkController controller) =>
        SinkOf(Field<object>(controller, "directionalInput"));

    private static IHighwayKeyboardInputSink? SinkOf(object steering) =>
        Field<IHighwayKeyboardInputSink>(steering, "sink");

    private static T Field<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(
            name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                $"Native directional input: {instance.GetType().Name} has no {name} field.");
        return (T)field.GetValue(instance)!;
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Native directional input: {message}. Expected {expected}, actual {actual}.");
        }
    }
}
