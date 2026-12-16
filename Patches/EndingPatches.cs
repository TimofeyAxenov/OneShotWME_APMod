using OneShotMG.src.Entities;
using WorldMachineLoader.API.Core;

namespace OneShot.Archipelago.Patches
{
    public static class EndingPatches
    {
        [GamePatch(typeof(EventRunner), "commandShowPicture", PatchType.Postfix, typeof(EventCommand))]
        public static void ShowPicture_Postfix(EventCommand command)
        {
            if (!APSaveManager.IsAPModeActive || command.parameters == null ||
                command.parameters.Length < 2)
                return;

            string picture = command.parameters[1];
            if (picture != "title_white" && picture != "title_black")
                return;

            int? mapId = GameStateManager.GetWindow()?.tileMapMan.GetMapID();
            // Both normal endings show the title and immediately start its fade-in.
            if ((mapId == 60 && picture == "title_white") ||
                (mapId == 61 && picture == "title_black"))
                LocationTracker.OnNormalEndingReached();
        }
    }
}
