using OneShotMG.src.Entities;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    /// <summary>
    /// Variable 1 ("g Item") is the equipped/selected item. Events such as the torch
    /// craft set it immediately after adding the item, so when AP interception blocks
    /// the add the variable still points at an item the player does not own - the item
    /// stays in the equipped slot and its "use item" checks (e.g. the fireplace looking
    /// for the torch) can be triggered without owning it.
    ///
    /// This postfix runs right after every Control Variables command so the slot is
    /// cleared before the event continues. GameStateManager.Tick also runs the same
    /// check as a safety net for already-loaded saves.
    /// </summary>
    public class EquipGuardPatch
    {
        [GamePatch(typeof(EventRunner), "commandControlVariables", PatchType.Postfix, typeof(EventCommand))]
        public static void CommandControlVariables_Postfix()
        {
            var osWindow = GameStateManager.GetWindow();
            if (osWindow == null) return;

            GameStateManager.ClearUnownedEquippedItem(osWindow);
        }
    }
}
