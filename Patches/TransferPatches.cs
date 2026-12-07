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

            if (ArchipelagoClient.Connected && ArchipelagoClient.OwnedLogicalKeys.Contains(RegionWindow.KEY_REFUGE))
                return true;

            Mod.Context.Logger.Log($"Archipelago: Blocked transfer to Refuge (map {destMapId}) — player lacks Refuge Key, redirecting to home");

            command.parameters[1] = "4";
            command.parameters[2] = "21";
            command.parameters[3] = "10";

            return true;
        }
    }

    public static class RowbotPatches
    {
        // EventCommandCode enum values (all public int fields on EventCommand)
        private const int CodeShowText = 101;        // 0x65  ShowText
        private const int CodeExit     = 115;        // 0x73  ExitEventProcessing

        // The marker dialogue after which we cut the departure short.
        private const string CutMarker = "SETTING COURSE";

        // First line we insert; also used to detect an already-rewritten page.
        private const string ReplacementStart = "@rowbot WAIT. THE LAKE'S WATER IS UNSTABLE. WE CANNOT DEPART.";

        [GamePatch(typeof(TileMapManager), "StartEvent", PatchType.Prefix, typeof(Entity), typeof(bool))]
        public static bool Prefix(Entity triggeringEntity)
        {
            if (!APSaveManager.IsAPModeActive)
                return true;

            var osWindow = GameStateManager.GetWindow();
            if (osWindow == null) return true;

            if (GetCurrentMapId(osWindow) != 19)   // Docks
                return true;

            if (triggeringEntity == null)
                return true;

            var list = triggeringEntity.list;
            if (list == null || list.Length == 0)
                return true;

            // Only run for the rowbot's scripted page (contains our marker).
            int cutIndex = FindMarkerIndex(list);
            if (cutIndex < 0)
                return true;

            // Already rewritten (replacement inserted on a previous interaction).
            if (HasReplacement(list))
                return true;

            // Keep the marker's own indentation so the branch structure stays intact.
            int indent = list[cutIndex].indent;

            var replacement = new[]
            {
                NewText(ReplacementStart, indent),
                NewText("@niko_speak Um... How am I going to get to the Tower then?", indent),
                NewText("@rowbot PERHAPS OUR GOD COULD FIND A DIFFERENT WAY?", indent),
                NewExit(indent),
            };

            // Insert the replacement instead of truncating the page. Everything after
            // the marker must stay in the list: the Else/BranchEnd commands closing the
            // enclosing conditionals live there, and EventRunner.conditionalBranchNavigation
            // has no bounds check, so removing them crashes the game with
            // IndexOutOfRangeException as soon as one of those conditions is false.
            var rebuilt = list.Take(cutIndex + 1)
                              .Concat(replacement)
                              .Concat(list.Skip(cutIndex + 1))
                              .ToArray();

            SetEntityList(triggeringEntity, rebuilt);

            return true; // let StartEvent build the runner from the new list
        }

        // ---- helpers ----

        private static int FindMarkerIndex(EventCommand[] list)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i].code == CodeShowText &&
                    list[i].parameters != null &&
                    list[i].parameters.Length > 0 &&
                    list[i].parameters[0] != null &&
                    list[i].parameters[0].Contains(CutMarker))
                {
                    return i;
                }
            }
            return -1;
        }

        private static bool HasReplacement(EventCommand[] list)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i].code == CodeShowText &&
                    list[i].parameters != null &&
                    list[i].parameters.Length > 0 &&
                    list[i].parameters[0] == ReplacementStart)
                {
                    return true;
                }
            }
            return false;
        }

        private static EventCommand NewText(string text, int indent)
        {
            return new EventCommand
            {
                code = CodeShowText,
                indent = indent,
                parameters = new[] { text },
            };
        }

        private static EventCommand NewExit(int indent)
        {
            return new EventCommand
            {
                code = CodeExit,
                indent = indent,
                parameters = new string[0],
            };
        }

        private static int GetCurrentMapId(OneshotWindow osWindow)
        {
            var field = osWindow.tileMapMan.GetType().GetField("currentMapId",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null) return -1;
            return (int)field.GetValue(osWindow.tileMapMan);
        }

        // Entity.list has a public getter but a PRIVATE setter — set the backing field via reflection.
        private static void SetEntityList(Entity entity, EventCommand[] list)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var field = typeof(Entity).GetField("<list>k__BackingField", flags)
                ?? typeof(Entity).GetField("list", flags);
            if (field == null)
            {
                Mod.Context.Logger.Log("Archipelago: Could not find Entity list backing field.");
                return;
            }
            field.SetValue(entity, list);
        }
    }
}
