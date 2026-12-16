using OneShotMG.src;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    public static class SaveLoadPatches
    {
        [GamePatch(typeof(GameSaveManager), "LoadSave", PatchType.Postfix)]
        public static void LoadSave_Postfix()
        {
            if (!APSaveManager.IsAPModeActive) return;
            GameStateManager.RequestItemResync();
        }
    }
}
