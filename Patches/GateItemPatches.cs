using OneShotMG.src.Entities;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    /// <summary>
    /// The Gate signing event (map 44, event 5) normally removes the Feather Pen (30)
    /// and gives the Feather (25). Under AP the Feather is a location and the pen is a
    /// received item, so keep the pen and suppress the feather instead: the event still
    /// sets flag 19 ("name signed"), but the pen is returned to the player rather than
    /// being consumed.
    /// </summary>
    public class GateItemPatches
    {
        [GamePatch(typeof(EventRunner), "commandChangeItems", PatchType.Prefix, typeof(EventCommand))]
        public static bool ChangeItems_Prefix(EventCommand command)
        {
            if (!APSaveManager.IsAPModeActive) return true;
            if (LocationTracker.GetCurrentMapId() != 44) return true;
            if (command.parameters == null || command.parameters.Length < 2) return true;

            if (!int.TryParse(command.parameters[0], out int itemId)) return true;
            if (!int.TryParse(command.parameters[1], out int operation)) return true;

            // operation 1 = decrease (remove), 0 = increase (add)
            if (itemId == 30 && operation == 1)
            {
                Mod.Context.Logger.Log("Archipelago: keeping Feather Pen at the Gate (signing)");
                return false;
            }
            if (itemId == 25 && operation == 0)
            {
                Mod.Context.Logger.Log("Archipelago: suppressing Feather from Gate signing");
                return false;
            }
            return true;
        }
    }
}
