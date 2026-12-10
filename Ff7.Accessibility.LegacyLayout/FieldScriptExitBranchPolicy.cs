namespace Ff7.Accessibility.Reloaded;

/// <summary>
/// Resolves native field-script exits whose MAPJUMP destinations are selected
/// by progression branches that the static script scan cannot evaluate.
/// </summary>
public static class FieldScriptExitBranchPolicy
{
    private const int SharedReactorElevatorField = 121;
    private static readonly IReadOnlyList<int> ReactorElevatorDestinations =
        [120, 122, 128, 129];

    public static IReadOnlyList<FieldNavigationTarget> Resolve(
        int fieldId,
        int gameMoment,
        IReadOnlyList<FieldNavigationTarget> scriptExits)
    {
        ArgumentNullException.ThrowIfNull(scriptExits);
        // fship_4/jump Move: IFSW 2[0] == 1614 maps fship_2 (68); otherwise
        // IFSW 2[0] < 1199 maps fship_23 (70), and the remaining branch maps
        // fship_25 (72). All are the same visible forward bridge door. Keep its
        // identity while selecting the one destination its native handler uses now.
        if (fieldId == 74 && scriptExits.Any(IsHighwindBridgeExit))
        {
            var bridge = gameMoment == 1614 ? 68 : gameMoment < 1199 ? 70 : 72;
            return scriptExits.Select(target => IsHighwindBridgeExit(target)
                ? target with { DestinationFieldIds = [bridge] }
                : target).ToArray();
        }

        if (fieldId != SharedReactorElevatorField || scriptExits.Count == 0)
        {
            return scriptExits;
        }

        List<FieldNavigationTarget>? resolved = null;
        for (var index = 0; index < scriptExits.Count; index++)
        {
            var target = scriptExits[index];
            if (!IsConditionalReactorElevatorExit(target))
            {
                resolved?.Add(target);
                continue;
            }

            resolved ??= new List<FieldNavigationTarget>(scriptExits.Take(index));
            // jp0's native guards already selected the floor and reactor. An
            // ambiguous list means the current destination could not be read.
            if (target.DestinationFieldIds is { Count: 1 } destinations)
            {
                resolved.Add(target with
                {
                    StableId = $"script-exit:{fieldId}:{target.TriggerEntityId}:{destinations[0]}"
                });
            }
        }

        return resolved ?? scriptExits;
    }

    private static bool IsHighwindBridgeExit(FieldNavigationTarget target) =>
        target.FieldId == 74 && target.Category == FieldNavigationCategory.Exits &&
        target.TriggerEntityId == 6 && target.StableId == "script-exit:74:6:68,70,72";

    private static bool IsConditionalReactorElevatorExit(FieldNavigationTarget target) =>
        target.FieldId == SharedReactorElevatorField &&
        target.Category == FieldNavigationCategory.Exits &&
        target.DestinationFieldIds is { Count: > 0 } destinations &&
        destinations.Any(ReactorElevatorDestinations.Contains);
}
