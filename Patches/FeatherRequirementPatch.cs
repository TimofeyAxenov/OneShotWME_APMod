using System;
using Newtonsoft.Json.Linq;
using OneShotMG.src.Entities;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    /// <summary>
    /// The two "x room time" events (map 229 and map 97) require Amber (23) +
    /// Feather (25) + Die (31) in the inventory before they set flag 190
    /// ("time for dream"). The AP world's Tower rule instead depends on the
    /// "Include Craftable Items" option:
    ///   crafts disabled -> HasAll("Amber", "Die", "Feather")
    ///   crafts enabled  -> HasAll("Amber", "Die", "Feather Pen")
    /// The mod keeps the Feather Pen at the Gate and suppresses the Feather, so the
    /// vanilla "has Feather" check can never succeed. Mirror the world rule here:
    ///   crafts enabled  -> check Feather Pen (30) instead of Feather (25)
    ///   crafts disabled -> accept either Feather (25) or Feather Pen (30)
    /// </summary>
    public static class FeatherRequirementPatch
    {
        private const string HasItemCondition = "8";
        private const int Feather = 25;
        private const int FeatherPen = 30;

        private static EventCommand? _patchedCommand;
        private static string? _savedItemId;

        [GamePatch(typeof(EventRunner), "commandConditionalBranch", PatchType.Prefix, typeof(EventCommand))]
        public static void Prefix(EventCommand command)
        {
            _patchedCommand = null;
            _savedItemId = null;

            if (!APSaveManager.IsAPModeActive) return;

            string[]? parameters = command.parameters;
            if (parameters == null || parameters.Length < 2) return;
            if (parameters[0] != HasItemCondition) return;
            if (parameters[1] != Feather.ToString()) return;

            if (IncludeCrafts())
            {
                // World rule with crafts: the Feather Pen is the requirement.
                SwapToFeatherPen(command);
                return;
            }

            // World rule without crafts: Feather, or the Feather Pen we keep instead
            // of the Feather that the Gate signing suppresses.
            var osWindow = GameStateManager.GetWindow();
            if (osWindow == null) return;

            var items = osWindow.menuMan.ItemMan;
            if (items.HasItem(Feather)) return;      // vanilla check already succeeds
            if (!items.HasItem(FeatherPen)) return;  // neither owned -> normal (false)

            SwapToFeatherPen(command);
        }

        [GamePatch(typeof(EventRunner), "commandConditionalBranch", PatchType.Postfix, typeof(EventCommand))]
        public static void Postfix(EventCommand command)
        {
            if (_patchedCommand == null || !ReferenceEquals(_patchedCommand, command)) return;

            if (command.parameters != null && command.parameters.Length >= 2 && _savedItemId != null)
                command.parameters[1] = _savedItemId;

            _patchedCommand = null;
            _savedItemId = null;
        }

        private static void SwapToFeatherPen(EventCommand command)
        {
            _patchedCommand = command;
            _savedItemId = command.parameters![1];
            command.parameters[1] = FeatherPen.ToString();
        }

        private static bool IncludeCrafts()
        {
            var data = ArchipelagoClient.SlotData;
            if (data == null) return false;
            if (!data.TryGetValue("include_crafts", out object? value) || value == null)
                return false;

            try
            {
                if (value is bool b) return b;
                if (value is int i) return i != 0;
                if (value is long l) return l != 0;
                if (value is JValue jv)
                {
                    if (jv.Type == JTokenType.Boolean) return (bool)jv.Value!;
                    if (jv.Type == JTokenType.Integer) return Convert.ToInt64(jv.Value) != 0;
                    return Convert.ToBoolean(jv.Value);
                }
                return Convert.ToInt64(value) != 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
