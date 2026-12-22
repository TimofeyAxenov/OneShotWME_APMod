using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using OneShotMG;
using OneShotMG.src;
using OneShotMG.src.Entities;
using OneShot.Archipelago.UI;
using OneShotMG.src.Map;
using OneShotMG.src.TWM;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    [HarmonyPatch(typeof(EventRunner), "commandTransferPlayer")]
    public static class TransferPatches
    {
        private static readonly HashSet<int> RefugeMaps = new HashSet<int>
        {
            47, 48, 49, 52, 54,
            84, 85, 87, 90, 91,
            116, 120,
            213, 214, 215, 216, 219, 225
        };

        [HarmonyPrefix]
        public static bool Prefix(EventCommand command)
        {
            if (!APSaveManager.IsAPModeActive)
                return true;

            if (!int.TryParse(command.parameters[1], NumberStyles.Any, CultureInfo.InvariantCulture, out int destMapId))
                return true;

            if (!RefugeMaps.Contains(destMapId))
                return true;

            if (ArchipelagoClient.Connected && ArchipelagoClient.HasOwnedLogicalKey(RegionWindow.KEY_REFUGE))
                return true;

            Mod.Context.Logger.Log($"Archipelago: Blocked transfer to Refuge (map {destMapId}) — player lacks Refuge Key, redirecting to home");

            command.parameters[1] = "4";
            command.parameters[2] = "21";
            command.parameters[3] = "10";

            return true;
        }
    }

    public static class TransitionEventPatches
    {
        private static readonly long? LightbulbDoorLocation = LocationTracker.LOC_ID_BASE + 6;
        private static readonly long? RowbotAmberLocation = LocationTracker.LOC_ID_BASE + 20;
        private static readonly long? GlenScrollLocation = LocationTracker.LOC_ID_BASE + 36;
        internal static readonly long? TowerWindowCloseLocation = LocationTracker.LOC_ID_BASE + 75;

        private static readonly string[] LightbulbDoorDialogue =
        {
            "@ed [Behind the door there is a note.]",
            "@ed [Niko takes it.]",
            "@ed [It disappears from Niko's hands.]"
        };
        private static readonly string[] RowbotAmberDialogue =
        {
            "@rowbot [WAIT. THE LAKE'S WATER IS UNSTABLE. WE CANNOT DEPART.]",
            "@niko_speak Um... How am I going to get to the Tower then?",
            "@rowbot [HERE. TAKE THESE COORDINATES. \\p WILL KNOW WHAT TO DO.]",
            "@niko_speak \\p... He gave me a piece of paper but it disappeared before I could read what's on it.",
            "@niko_speak I hope you do know what to do."
        };
        private static readonly string[] GlenScrollDialogue =
        {
            "@green_gatekeeper [Hold On. I Am Getting A Call From The Refuge]",
            "@green_gatekeeper [I Am Afraid Further Passage Is Unavailable]",
            "@niko_speak Then... How do I get to the Tower?",
            "@green_gatekeeper [Since You Are With \\p, You Are Allowed To Use These Coordinates]",
            "@green_gatekeeper [Please Utilize Them For Your Pilgrimage]",
            "@niko_speak \\p... He gave me a note but it disappeared.",
            "@niko_speak I hope you know what to do."
        };

        private static readonly string[] LamplighterCardDialogue =
        {
            "@niko_speak \\p, maybe we should catch up to that Lamplighter before we go in...",
        };
        private static readonly string[] LamplighterStairDialogue =
        {
            "@niko_speal \\p, I really think we should catch up to the Lamplighter before he leaves.",
        };

        private const string DoorCheckScript = "ap_check_lightbulb_door";
        private const string RowbotCheckScript = "ap_check_rowbot_amber";
        private const string ScrollCheckScript = "ap_check_glen_scroll";
        private static readonly FieldInfo? EntityListField = AccessTools.Field(typeof(Entity), "<list>k__BackingField");
        private static readonly FieldInfo? EntityEventDataField = AccessTools.Field(typeof(Entity), "eventData");

        [GamePatch(typeof(TileMapManager), "StartEvent", PatchType.Prefix, typeof(Entity), typeof(bool))]
        public static void Prefix(TileMapManager __instance, Entity triggeringEntity, bool parallelProcess,
            out EventCommand[]? __state)
        {
            __state = null;
            if (!APSaveManager.IsAPModeActive || parallelProcess || EntityListField == null ||
                triggeringEntity?.list == null)
                return;

            int mapId = __instance.GetMapID();
            if (mapId != 4 && mapId != 19 && mapId != 44 && mapId != 72 && mapId != 119)
                return;

            int eventId = triggeringEntity.GetID();
            int page = triggeringEntity.GetCurrentPageNumber();
            var commands = new List<EventCommand>(triggeringEntity.list);
            int index;
            switch (mapId)
            {
                case 4 when eventId == 4 && page == 2: // Livingroom door, successful Lightbulb branch.
                    index = commands.FindIndex(command => Matches(command, EventRunner.EventCommandCode.TransferPlayer,
                        "0", "13", "16", "16", "6", "1"));
                    if (index < 0) return;
                    int doorIndent = commands[index].indent;
                    // The cutscene has already erased picture 1; remove the white overlay.
                    commands.Insert(index++, Command(EventRunner.EventCommandCode.ErasePicture, doorIndent, "2"));
                    index = InsertDialogue(commands, index, doorIndent, DoorCheckScript, LightbulbDoorDialogue);
                    commands.Insert(index++, Command(EventRunner.EventCommandCode.ControlVariables, doorIndent,
                        "4", "4", "0", "0", "0"));
                    commands.Insert(index, Command(EventRunner.EventCommandCode.ExitEventProcessing, doorIndent));
                    break;

                case 19 when eventId == 6 && page == 0: // Rowbot's departure branch, after he accepts the Amber.
                    index = commands.FindIndex(command => Matches(command, EventRunner.EventCommandCode.ShowText,
                        "@rowbot [SETTING COURSE...]"));
                    if (index < 0) return;
                    int rowbotIndent = commands[index].indent;
                    index = InsertDialogue(commands, index + 1, rowbotIndent, RowbotCheckScript, RowbotAmberDialogue);
                    commands.Insert(index, Command(EventRunner.EventCommandCode.ExitEventProcessing, rowbotIndent));
                    break;

                case 44 when eventId == 5 && page == 0: // Glen Gate, after "name signed" is set.
                    index = commands.FindIndex(command => Matches(command, EventRunner.EventCommandCode.ControlSwitches,
                        "19", "19", "0"));
                    if (index < 0) return;
                    InsertDialogue(commands, index + 1, commands[index].indent, ScrollCheckScript, GlenScrollDialogue);
                    break;

                case 72 when eventId == 21 && page == 1: // Library front desk.
                    if (!IsLamplighterProfilePending()) return;

                    index = commands.FindIndex(command => Matches(command, EventRunner.EventCommandCode.ControlSwitches,
                        "66", "66", "0"));
                    if (index < 0) return;
                    InsertText(commands, index + 1, commands[index].indent, LamplighterCardDialogue);

                    // This is the first "totally me" line, in the already-accepted card branch.
                    index = commands.FindIndex(command => Matches(command, EventRunner.EventCommandCode.ShowText,
                        "@niko Yup, that's... totally me."));
                    if (index >= 0)
                        InsertText(commands, index + 1, commands[index].indent, LamplighterCardDialogue);
                    break;

                case 72 when eventId >= 2 && eventId <= 4 && page == 0: // Stairs to George.
                    if (!IsLamplighterProfilePending()) return;

                    if (commands.Count == 0 || commands[0].code != (int)EventRunner.EventCommandCode.TransferPlayer)
                        return;
                    commands[0] = Command(EventRunner.EventCommandCode.SetMoveRoute, 0, "-1", "0");
                    commands[0].move_route = new MoveRoute
                    {
                        skippable = true,
                        list = new[]
                        {
                            new MoveCommand { code = (int)Entity.MoveCommandCode.MoveDown, parameters = new string[0] },
                            new MoveCommand { code = (int)Entity.MoveCommandCode.End, parameters = new string[0] },
                        },
                    };
                    commands.Insert(1, Command(EventRunner.EventCommandCode.WaitForMoveCompletion, 0));
                    InsertText(commands, 2, 0, LamplighterStairDialogue);
                    break;

                case 119 when eventId == 5: // Stairwell PC.
                    if (!ArchipelagoClient.IsLocationInSeed(LocationTracker.WeirdFilmLocation) ||
                        LocationTracker.WasCheckSent(LocationTracker.WeirdFilmLocation))
                        return;

                    // Reuse the original offer even if the screen is off or self-switch B
                    // sent the PC to its hint branch. Leave the saved flags and pages intact.
                    if (EntityEventDataField?.GetValue(triggeringEntity) is not Event pc ||
                        pc.pages.Length == 0)
                        return;

                    commands = new List<EventCommand>(pc.pages[0].list);
                    index = commands.FindIndex(command =>
                        Matches(command, EventRunner.EventCommandCode.ConditionalBranch, "2", "B", "0"));
                    if (index < 0) return;

                    // "Variable 1 != variable 1" is always false, so take the offer's Else.
                    commands[index] = Command(EventRunner.EventCommandCode.ConditionalBranch,
                        commands[index].indent, "1", "1", "1", "1", "5");
                    break;

                default:
                    return;
            }

            // Keep the original branch delimiters. StartEvent captures this array in its
            // runner; restore the entity's vanilla list for future interactions.
            __state = triggeringEntity.list;
            EntityListField.SetValue(triggeringEntity, commands.ToArray());
        }

        [GamePatch(typeof(TileMapManager), "StartEvent", PatchType.Postfix, typeof(Entity), typeof(bool))]
        public static void Postfix(Entity triggeringEntity, EventCommand[]? __state)
        {
            if (__state != null)
                EntityListField!.SetValue(triggeringEntity, __state);
        }

        internal static bool TryHandleCheckScript(string script)
        {
            switch (script)
            {
                case DoorCheckScript:
                    LocationTracker.SendCheck(LightbulbDoorLocation, requireActiveSeed: true);
                    return true;
                case RowbotCheckScript:
                    LocationTracker.SendCheck(RowbotAmberLocation, requireActiveSeed: true);
                    return true;
                case ScrollCheckScript:
                    LocationTracker.SendCheck(GlenScrollLocation, requireActiveSeed: true);
                    return true;
                default:
                    return false;
            }
        }

        private static int InsertDialogue(List<EventCommand> commands, int index, int indent,
            string checkScript, string[] dialogue)
        {
            commands.Insert(index++, Command(EventRunner.EventCommandCode.Script, indent, checkScript));
            return InsertText(commands, index, indent, dialogue);
        }

        private static int InsertText(List<EventCommand> commands, int index, int indent, string[] dialogue)
        {
            foreach (string line in dialogue)
                commands.Insert(index++, Command(EventRunner.EventCommandCode.ShowText, indent, line));
            return index;
        }

        private static bool IsLamplighterProfilePending()
        {
            // After translation, the Vendor Street NPC no longer starts the conversation.
            // Don't trap older saves that have already progressed that far.
            var window = GameStateManager.GetWindow();
            return window != null && !window.flagMan.IsFlagSet(68) &&
                ArchipelagoClient.IsLocationInSeed(LocationTracker.LamplighterProfileLocation) &&
                !LocationTracker.WasCheckSent(LocationTracker.LamplighterProfileLocation);
        }

        private static bool Matches(EventCommand command, EventRunner.EventCommandCode code, params string[] parameters)
            => command.code == (int)code && command.parameters.SequenceEqual(parameters);

        private static EventCommand Command(EventRunner.EventCommandCode code, int indent, params string[] parameters)
            => new EventCommand { code = (int)code, indent = indent, parameters = parameters };
    }
}
