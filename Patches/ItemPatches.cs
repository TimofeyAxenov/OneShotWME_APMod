using OneShotMG.src.Menus;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    public class ItemPatches
    {
        [GamePatch(typeof(ItemManager), "AddItem", PatchType.Prefix, typeof(int))]
        public static bool AddItem_Prefix(int itemId)
        {
            if (!APSaveManager.IsAPModeActive)
                return true;

            if (ArchipelagoClient.ReceivingAPItem)
                return true;

            // If player already has this item, allow the no-op add through
            var osWindow = GameStateManager.GetWindow();
            if (osWindow != null && osWindow.menuMan.ItemMan.HasItem(itemId))
                return true;
            if (osWindow == null)
                return true;

            // Items the game deliberately takes back and later hands out again (lenses):
            // allow the re-pickup once the item was actually consumed.
            if (GameStateManager.RePickableItems.Contains(itemId) &&
                GameStateManager.ConsumedItems.Contains(itemId))
            {
                Mod.Context.Logger.Log($"Archipelago: allowing re-pickup of consumed item {itemId}");
                return true;
            }

            var mapIdField = osWindow.tileMapMan.GetType().GetField("currentMapId",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

            if (mapIdField != null)
            {
                int mapId = (int)mapIdField.GetValue(osWindow.tileMapMan);
                if (mapId == 39 & itemId == 1)
                {
                    return true;
                }
                if (mapId == 156)
                {
                    return true;
                }
            }

            // The TV remote must never be intercepted: it is needed to use the PC,
            // so let it into the inventory. Its location check is still sent by
            // ItemAddedEvent when AddItem completes.
            if (itemId == 2)
                return true;
            
            if (ArchipelagoClient.IncludeCrafts() &&
                LocationTracker.ItemCraftToLocation != null &&
                LocationTracker.ItemCraftToLocation.ContainsKey(itemId))
            {
                Mod.Context.Logger.Log($"Archipelago: Blocked crafted item {itemId} from being added to inventory (AP mode)");
                return false;
            }

            if (LocationTracker.ItemPickupToLocation != null &&
                LocationTracker.ItemPickupToLocation.ContainsKey(itemId))
            {
                Mod.Context.Logger.Log($"Archipelago: Blocked in-game item {itemId} from being added to inventory (AP mode)");
                return false;
            }

            return true;
        }

        [GamePatch(typeof(ItemManager), "RemoveItem", PatchType.Prefix, typeof(int))]
        public static void RemoveItem_Prefix(int itemId)
        {
            if (!APSaveManager.IsAPModeActive)
                return;

            var osWindow = GameStateManager.GetWindow();
            if (osWindow == null)
                return;

            // WML's ItemRemovedEvent also fires for removals of items the player does
            // not own (events often clear items unconditionally). Only remember real
            // removals, so AP does not skip an item the player never had.
            if (!osWindow.menuMan.ItemMan.HasItem(itemId))
                return;

            GameStateManager.OnItemRemoved(itemId);
        }
    }
}
