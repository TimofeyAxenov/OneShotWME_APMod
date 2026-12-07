using System.Linq;
using System.Reflection;
using OneShotMG.src;
using OneShotMG.src.Entities;
using OneShotMG.src.Map;
using OneShotMG.src.TWM;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    /// <summary>
    /// Silver hands the Amber over right before the chess game: her script gives the item
    /// and sets flag 177 ("chess time with silver") in the same scene, and the next talk
    /// starts the chess. When the Amber arrives from AP first, the "do you already have the
    /// Amber?" branch swallows that whole scene, flag 177 is never set and the chess can
    /// never happen.
    /// In that case force the Amber scene to run (the item add is a no-op, the player
    /// already owns it) so the game itself sets flag 177 and the Amber -> chess order is
    /// kept exactly as in vanilla.
    /// </summary>
    public static class SilverAmberPatches
    {
        private const int Amber = 23;
        private const int RowbotCleaned = 48;
        private const int ChessTime = 177;
        private const int ChessDone = 361;

        private const int CodeShowText = 101;
        private const int CodeConditionalBranch = 111;
        private const int CodeElse = 411;

        private const int SilverMap = 24;               // Silver's house (Barrens)
        private const string SilverEventName = "npc_silver";
        private const string OffYouGoMarker = "Off you go";

        [GamePatch(typeof(TileMapManager), "StartEvent", PatchType.Prefix, typeof(Entity), typeof(bool))]
        public static bool Prefix(Entity triggeringEntity)
        {
            if (!APSaveManager.IsAPModeActive)
                return true;

            var osWindow = GameStateManager.GetWindow();
            if (osWindow == null) return true;

            if (GetCurrentMapId(osWindow) != SilverMap)
                return true;

            if (triggeringEntity == null) return true;
            if (triggeringEntity.GetName() != SilverEventName) return true;

            var list = triggeringEntity.list;
            if (list == null || list.Length == 0) return true;

            // Only when the Amber came from AP before Silver could hand it over and the
            // chess has not been played yet. Otherwise the vanilla script is untouched.
            if (!osWindow.menuMan.ItemMan.HasItem(Amber)) return true;
            if (!osWindow.flagMan.IsFlagSet(RowbotCleaned)) return true;
            if (osWindow.flagMan.IsFlagSet(ChessTime)) return true;
            if (osWindow.flagMan.IsFlagSet(ChessDone)) return true;

            int condIndex = FindAmberBranch(list);
            if (condIndex < 0) return true;

            int elseIndex = FindElse(list, condIndex);
            if (elseIndex < 0) return true;

            // Drop "if player has Amber -> Off you go" so the giving scene below runs
            // directly: Silver hands over the Amber (AddItem is intercepted as usual)
            // and the scene sets flag 177 itself. The surrounding branches stay intact.
            var rebuilt = list.Take(condIndex)
                              .Concat(list.Skip(elseIndex + 1))
                              .ToArray();

            SetEntityList(triggeringEntity, rebuilt);

            Mod.Context.Logger.Log("Archipelago: Amber owned -> running Silver's Amber scene before the chess");
            return true;
        }

        // ---- helpers ----

        /// <summary>
        /// Finds the "Conditional Branch: item 23 (Amber) is in the inventory" command whose
        /// true branch shows Silver's "Off you go" line.
        /// </summary>
        private static int FindAmberBranch(EventCommand[] list)
        {
            int markerIndex = -1;
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i].code == CodeShowText &&
                    list[i].parameters != null &&
                    list[i].parameters.Length > 0 &&
                    list[i].parameters[0] != null &&
                    list[i].parameters[0].Contains(OffYouGoMarker))
                {
                    markerIndex = i;
                    break;
                }
            }
            if (markerIndex < 0) return -1;

            for (int i = markerIndex - 1; i >= 0; i--)
            {
                if (list[i].code != CodeConditionalBranch) continue;
                var p = list[i].parameters;
                if (p != null && p.Length >= 2 && p[0] == "8" && p[1] == Amber.ToString())
                    return i;
            }
            return -1;
        }

        private static int FindElse(EventCommand[] list, int condIndex)
        {
            int indent = list[condIndex].indent;
            for (int i = condIndex + 1; i < list.Length; i++)
            {
                if (list[i].code == CodeElse && list[i].indent == indent)
                    return i;
            }
            return -1;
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
