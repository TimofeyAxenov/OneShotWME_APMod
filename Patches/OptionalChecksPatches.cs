using System.Collections.Generic;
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
    /// Two optional checks depend on optional player behaviour that an AP seed cannot
    /// guarantee:
    ///  - the Ram Whisperer badge (common event 94) is only called when the ram puzzle
    ///    is solved AND flag 134 ("reset ram puzzle once") is unset, i.e. the player
    ///    never rang a reset bell;
    ///  - the Novelty T-Shirt (item 50) is only added in the "Ehh..." haggle branch of
    ///    Magpie's wool trade, not in the normal "Take the offer!" branch.
    /// Rewrite those two event pages in AP mode so the checks always happen.
    /// Magpie's page is also reworded: the haggle branch is removed, the choice becomes
    /// a single "Take the offer!" and a new line offers the T-shirt up front.
    /// Magpie's tradepost and the Library pancake hint/George interaction are also
    /// covered: meeting George enables the Library hunger hint without requiring the Die.
    /// </summary>
    public static class OptionalChecksPatches
    {
        private const int RamMap = 29;      // Glen, ram peninsula quest check
        private const int MagpieMap = 37;   // Magpie's tradepost
        private const int GeorgeMap = 51;   // GeorgeRoom
        private const int LobbyMap = 237;   // Library lobby (George also stands here)
        private const string GeorgeEventName = "npc_george";
        private const int KipMap = 113;     // Kip's house
        private const string KipEventName = "kip";

        private const int CodeShowText = 101;
        private const int CodeShowChoices = 102;
        private const int CodeConditionalBranch = 111;
        private const int CodeBranchEnd = 412;
        private const int CodeWhenChoice = 402;
        private const int CodeChoiceEnd = 404;
        private const int CodeCallCommonEvent = 117;
        private const int CodeChangeItems = 126;
        private const int CodeEmpty = 0;

        private const string RamAchievementCommonEvent = "94";
        private const string TakeTheOfferChoice = "Take the offer!";
        private const string DyeItem = "26";
        private const string TShirtItem = "50";

        // New line offered before the choice (English only; the changed text is not in
        // the localization .po files, so other languages would show this literal).
        private const string TShirtOfferLine =
            "@magpie_smile Tell you what, savior...\\>\\nI'll throw in this commemorative T-shirt too!";

        [GamePatch(typeof(TileMapManager), "StartEvent", PatchType.Prefix, typeof(Entity), typeof(bool))]
        public static bool Prefix(Entity triggeringEntity)
        {
            if (!APSaveManager.IsAPModeActive) return true;

            var osWindow = GameStateManager.GetWindow();
            if (osWindow == null) return true;

            int mapId = GetCurrentMapId(osWindow);

            // Meeting George is enough for the Library pancake hint; the vanilla trigger
            // additionally requires the Die at the GeorgeRoom exit. George stands both in
            // her room (map 51) and in the Library lobby (map 237).
            if (mapId == GeorgeMap || mapId == LobbyMap)
            {
                if (triggeringEntity != null &&
                    triggeringEntity.GetName().StartsWith(GeorgeEventName))
                    GameStateManager.EnablePancakeHint(osWindow);
                return true;
            }

            // Kip's card check must survive the card being used up or Kip's card scene
            // being skipped; talking to Kip is the vanilla source of the check.
            if (mapId == KipMap)
            {
                if (triggeringEntity != null &&
                    triggeringEntity.GetName().StartsWith(KipEventName))
                    GameStateManager.OnKipInteraction(osWindow);
                return true;
            }

            if (mapId != RamMap && mapId != MagpieMap) return true;

            if (triggeringEntity == null) return true;
            var list = triggeringEntity.list;
            if (list == null || list.Length == 0) return true;

            var rewritten = mapId == RamMap
                ? RamWhispererAlways(list)
                : RewriteMagpieOffer(list);

            if (rewritten != null)
                SetEntityList(triggeringEntity, rewritten);

            return true;
        }

        // ---- Ram Whisperer ----

        /// <summary>
        /// Removes the "if flag 134 not set" guard around the RAM_WHISPERER common event
        /// call, keeping the call itself. The puzzle still has to be solved for this page
        /// to run, so the badge is granted on any successful attempt.
        /// </summary>
        private static EventCommand[]? RamWhispererAlways(EventCommand[] list)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i].code != CodeConditionalBranch) continue;

                string[]? p = list[i].parameters;
                if (p == null || p.Length < 2 || p[0] != "0" || p[1] != "134") continue;

                int branchEnd = FindBranchEnd(list, i);
                if (branchEnd < 0) continue;

                bool callsAchievement = false;
                for (int j = i + 1; j < branchEnd; j++)
                {
                    if (list[j].code == CodeCallCommonEvent &&
                        list[j].parameters != null && list[j].parameters.Length > 0 &&
                        list[j].parameters[0] == RamAchievementCommonEvent)
                    {
                        callsAchievement = true;
                        break;
                    }
                }
                if (!callsAchievement) continue;

                var result = new List<EventCommand>(list.Length - 1);
                for (int j = 0; j < list.Length; j++)
                {
                    if (j == i || j == branchEnd) continue;
                    result.Add(list[j]);
                }

                Mod.Context.Logger.Log("Archipelago: Ram Whisperer badge no longer requires a bell-less run");
                return result.ToArray();
            }
            return null;
        }

        private static int FindBranchEnd(EventCommand[] list, int condIndex)
        {
            int indent = list[condIndex].indent;
            for (int j = condIndex + 1; j < list.Length; j++)
            {
                if (list[j].code == CodeBranchEnd && list[j].indent == indent)
                    return j;
            }
            return -1;
        }

        // ---- Magpie's Novelty T-Shirt ----

        /// <summary>
        /// Reworks Magpie's wool trade: removes the "Ehh..." haggle branch, reduces the
        /// choice to "Take the offer!", adds the T-Shirt offer line before the choice and
        /// adds the Novelty T-Shirt to the normal offer.
        /// </summary>
        private static EventCommand[]? RewriteMagpieOffer(EventCommand[] list)
        {
            var work = new List<EventCommand>(list);
            bool changed = false;

            changed |= RemoveHaggleBranch(work);
            changed |= SingleOfferChoice(work);
            changed |= AddTShirtOfferLine(work);
            changed |= AddTShirtItem(work);

            if (changed)
                Mod.Context.Logger.Log("Archipelago: Magpie's wool offer now includes the Novelty T-Shirt");

            return changed ? work.ToArray() : null;
        }

        /// <summary>Removes the second choice branch ("Ehh..." -> haggle -> Yes/No).</summary>
        private static bool RemoveHaggleBranch(List<EventCommand> work)
        {
            int start = -1;
            for (int i = 0; i < work.Count; i++)
            {
                if (work[i].code != CodeWhenChoice) continue;
                string[]? p = work[i].parameters;
                if (p != null && p.Length >= 2 && p[0] == "1" && p[1] == "Ehh...")
                {
                    start = i;
                    break;
                }
            }
            if (start < 0) return false;

            int indent = work[start].indent;
            int end = -1;
            for (int i = start + 1; i < work.Count; i++)
            {
                if (work[i].code == CodeChoiceEnd && work[i].indent == indent)
                {
                    end = i;
                    break;
                }
            }
            if (end < 0) return false;

            work.RemoveRange(start, end - start);
            return true;
        }

        /// <summary>Leaves a single choice option: "Take the offer!".</summary>
        private static bool SingleOfferChoice(List<EventCommand> work)
        {
            for (int i = 0; i < work.Count; i++)
            {
                if (work[i].code != CodeShowChoices) continue;
                string[]? p = work[i].parameters;
                if (p == null || p.Length < 1 || p[0] == null) continue;
                if (!p[0].Contains("Ehh")) continue;

                p[0] = "[\"Take the offer!\"]";
                return true;
            }
            return false;
        }

        /// <summary>Adds Magpie's T-Shirt line right before Niko's "Hmm... How about it?".</summary>
        private static bool AddTShirtOfferLine(List<EventCommand> work)
        {
            for (int i = 0; i < work.Count; i++)
            {
                if (work[i].code == CodeShowText &&
                    work[i].parameters != null && work[i].parameters.Length > 0 &&
                    work[i].parameters[0] == TShirtOfferLine)
                {
                    return false;
                }
            }

            for (int i = 0; i < work.Count; i++)
            {
                if (work[i].code != CodeShowText) continue;
                if (work[i].parameters == null || work[i].parameters.Length == 0) continue;
                if (!work[i].parameters[0].StartsWith("@niko Hmm... How about it")) continue;

                work.Insert(i, new EventCommand
                {
                    code = CodeShowText,
                    indent = work[i].indent,
                    parameters = new[] { TShirtOfferLine },
                });
                return true;
            }
            return false;
        }

        /// <summary>Adds "Change Items: +1 Novelty T-Shirt" after the dye in the normal branch.</summary>
        private static bool AddTShirtItem(List<EventCommand> work)
        {
            int offerChoice = -1;
            for (int i = 0; i < work.Count; i++)
            {
                if (work[i].code != CodeWhenChoice) continue;
                string[]? p = work[i].parameters;
                if (p != null && p.Length >= 2 && p[0] == "0" && p[1] == TakeTheOfferChoice)
                {
                    offerChoice = i;
                    break;
                }
            }
            if (offerChoice < 0) return false;

            int dyeIndex = -1;
            for (int j = offerChoice + 1; j < work.Count; j++)
            {
                if (work[j].code == CodeWhenChoice || work[j].code == CodeChoiceEnd)
                    break;

                string[]? p = work[j].parameters;
                if (work[j].code == CodeChangeItems && p != null && p.Length >= 2 &&
                    p[0] == DyeItem && p[1] == "0")
                {
                    dyeIndex = j;
                    break;
                }
            }
            if (dyeIndex < 0) return false;

            if (dyeIndex + 1 < work.Count)
            {
                EventCommand next = work[dyeIndex + 1];
                string[]? p = next.parameters;
                if (next.code == CodeChangeItems && p != null && p.Length >= 2 &&
                    p[0] == TShirtItem && p[1] == "0")
                {
                    return false;
                }
            }

            work.Insert(dyeIndex + 1, new EventCommand
            {
                code = CodeChangeItems,
                indent = work[dyeIndex].indent,
                parameters = new[] { TShirtItem, "0", "0", "1" },
            });
            return true;
        }

        // ---- helpers ----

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
