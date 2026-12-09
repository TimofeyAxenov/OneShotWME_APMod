using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using OneShot.Archipelago.UI;
using OneShotMG;
using OneShotMG.src.TWM;
using OneShotMG.src.TWM.Filesystem;

namespace OneShot.Archipelago
{
    public static class GameStateManager
    {
        public static readonly ConcurrentQueue<int>    PendingItems = new ConcurrentQueue<int>();
        public static readonly ConcurrentQueue<string> PendingTraps = new ConcurrentQueue<string>();
        public static readonly ConcurrentQueue<string> PendingChat  = new ConcurrentQueue<string>();
        public static volatile bool PendingLocationRefresh = false;

        // Set when a save is loaded / an AP save is activated: the next Tick re-queues
        // every item the slot has received so far (used-up ones are skipped).
        private static volatile bool PendingItemResync = false;

        public static void RequestItemResync() => PendingItemResync = true;

        public static List<long> ReceivedButUnsent = new List<long>();
        public static List<long>? SentButUnreceived = new List<long>();

        public static List<int> PhotoIds = new List<int> {61, 62, 63, 64, 65, 67, 68, 69, 70};

        public static OneshotWindow? GetWindow() => Game1.windowMan?.GetOneshotWindow();
        public static ToastManager? GetToastManager() => Game1.windowMan?.ToastMan;

        public static Random random = new Random();

        // The game gates a few things on story flags instead of the inventory item.
        // Those flags are set by the vanilla pickup events, so items that arrive
        // through AP never set them.
        //   45 "has gasmask" - checked by common event 17 "Cannot Breathe"; without it
        //                      the player is pushed back out of the gas rooms.
        //   46 "has gloves"  - checked by common event 1 "Use Item" for the acid puzzle.
        // Only flags that do NOT hide/disable the vanilla pickup events (and therefore
        // their location checks) belong here.
        private static readonly Dictionary<int, int> ItemStoryFlags = new Dictionary<int, int>
        {
            { 47, 45 }, // gas mask -> "has gasmask"
            { 48, 46 }, // rubber gloves -> "has gloves"
        };

        // Items the player has consumed/given away. The AP server resends every item on
        // each login, so without this list an item that was removed by the game (e.g. the
        // Lightbulb given to Maize) would be added back from AP on the next connection.
        public static HashSet<int> ConsumedItems = new HashSet<int>();

        // Items the game deliberately takes away and later offers again (e.g. the four
        // Photo center lenses). Once consumed these may be re-picked in-game and may
        // be re-applied from AP, so they are exempt from the consumed-items skip.
        public static readonly HashSet<int> RePickableItems = new HashSet<int>
        {
            40, 41, 42, 43, // concave, convex, thin, thick lenses
        };

        public static void LoadConsumedItems(List<int>? items)
        {
            ConsumedItems = items != null ? new HashSet<int>(items) : new HashSet<int>();
        }

        public static void OnItemRemoved(int itemId)
        {
            if (!APSaveManager.IsAPModeActive) return;
            if (!ConsumedItems.Add(itemId)) return;

            Mod.Context.Logger.Log($"Archipelago: item {itemId} removed by the game -> won't re-apply from AP");
            APSaveManager.RecordConsumedItem(itemId);
        }

        private static void SyncItemStoryFlags(OneshotWindow osWindow)
        {
            foreach (var entry in ItemStoryFlags)
            {
                int itemId = entry.Key;
                int flagId = entry.Value;

                if (!osWindow.menuMan.ItemMan.HasItem(itemId)) continue;
                if (osWindow.flagMan.IsFlagSet(flagId)) continue;

                Mod.Context.Logger.Log($"Archipelago: item {itemId} owned -> setting story flag {flagId}");
                osWindow.flagMan.SetFlag(flagId);
            }
        }

        /// <summary>
        /// Safety net for Kip's card after the player has been let into the library:
        /// the hand-over scene is gated on 62 ON / 64 OFF and is skipped while Niko's
        /// card or the Amber is equipped, and it never runs again once 64 is set. If the
        /// player reaches Kip while the card quest is (or was) active, or after the
        /// library/George arc (which is only reachable past his card), grant the
        /// "Kip's Library Card" check so it can never be lost.
        /// </summary>
        public static void OnKipInteraction(OneshotWindow osWindow)
        {
            const int CardQuestActive = 62;
            const int KipGaveCard = 64;
            const int GeorgeHasBook = 67;
            const int LibrarianPleased = 66;
            const int GeorgeDoneTranslating = 68;
            const int ReceivedDieFromGeorge = 364;
            const int LeavingGeorgeRoom = 105;

            bool questActive = osWindow.flagMan.IsFlagSet(CardQuestActive);
            bool cardGiven = osWindow.flagMan.IsFlagSet(KipGaveCard);
            bool metGeorge = osWindow.flagMan.IsFlagSet(GeorgeHasBook)
                || osWindow.flagMan.IsFlagSet(LibrarianPleased)
                || osWindow.flagMan.IsFlagSet(GeorgeDoneTranslating)
                || osWindow.flagMan.IsFlagSet(ReceivedDieFromGeorge)
                || osWindow.flagMan.IsFlagSet(LeavingGeorgeRoom);

            if (!questActive && !cardGiven && !metGeorge) return;

            LocationTracker.TrySendKipCardCheck();
        }

        /// <summary>
        /// Kip's library card can arrive from AP before the library bot's "no card"
        /// dialogue has set flag 62 ("card quest active"). Kip's card-giving event
        /// requires 62 ON and 64 OFF, so without this the event is unreachable and
        /// flags 64/70 (and the photo quest) never happen.
        /// Enable 62 once the card has reached the player and Kip has not given it
        /// yet (64 OFF). It must not require the card to be in the inventory *now*:
        /// the combine recipes consume Kip's card (46) when it is glued to a photo
        /// (52) or turned into Niko's card (51). Players who use the AP-granted card
        /// that way before talking to Kip used to lose the "Kip's Library Card"
        /// check forever, because 62 could never be set and Kip never offered it.
        /// The same applies once the player has been let into the library: meeting
        /// George proves they are past Kip's card, so 62 is restored there too.
        /// </summary>
        private static void SyncCardQuestFlag(OneshotWindow osWindow)
        {
            const int KipCard = 46;
            const int NikoCard = 51;
            const int GluedCard = 52;
            const int CardQuestActive = 62;
            const int KipGaveCard = 64;
            const int GeorgeHasBook = 67;
            const int LibrarianPleased = 66;
            const int GeorgeDoneTranslating = 68;
            const int ReceivedDieFromGeorge = 364;
            const int LeavingGeorgeRoom = 105;

            if (osWindow.flagMan.IsFlagSet(KipGaveCard)) return;
            if (osWindow.flagMan.IsFlagSet(CardQuestActive)) return;

            var items = osWindow.menuMan.ItemMan;
            bool metGeorge = osWindow.flagMan.IsFlagSet(GeorgeHasBook)
                || osWindow.flagMan.IsFlagSet(LibrarianPleased)
                || osWindow.flagMan.IsFlagSet(GeorgeDoneTranslating)
                || osWindow.flagMan.IsFlagSet(ReceivedDieFromGeorge)
                || osWindow.flagMan.IsFlagSet(LeavingGeorgeRoom);

            bool cardReachedPlayer = metGeorge
                || items.HasItem(KipCard)
                || items.HasItem(GluedCard)
                || items.HasItem(NikoCard)
                || ConsumedItems.Contains(KipCard)
                || ArchipelagoClient.HasReceivedItem(KipCard);

            if (!cardReachedPlayer) return;

            Mod.Context.Logger.Log("Archipelago: Kip's card reached the player -> enabling card quest (flag 62)");
            osWindow.flagMan.SetFlag(CardQuestActive);
        }

        /// <summary>
        /// The Library's hunger autorun requires flag 105 ("leaving george room with die").
        /// Vanilla only sets it when leaving George's room with the Die in the inventory;
        /// under AP the Die is a randomized item, so the pancake scene should not wait for
        /// it. Meeting George is enough. Called both from the George interaction itself
        /// (OptionalChecksPatches) and from Tick for saves that already met her.
        /// </summary>
        public static void EnablePancakeHint(OneshotWindow osWindow)
        {
            const int LeavingWithDie = 105;
            const int HungryForPancakes = 74;
            const int AtePancakes = 76;

            if (osWindow.flagMan.IsFlagSet(LeavingWithDie)) return;
            if (osWindow.flagMan.IsFlagSet(HungryForPancakes)) return;
            if (osWindow.flagMan.IsFlagSet(AtePancakes)) return;

            Mod.Context.Logger.Log("Archipelago: met George -> enabling the Library pancake hint (flag 105)");
            osWindow.flagMan.SetFlag(LeavingWithDie);
        }

        /// <summary>
        /// Safety net for saves where George was met before the interaction hook existed:
        /// any George progress flag enables the Library hint.
        /// </summary>
        private static void SyncPancakeHintFlag(OneshotWindow osWindow)
        {
            const int GeorgeHasBook = 67;
            const int GeorgeDoneTranslating = 68;
            const int ReceivedDieFromGeorge = 364;

            if (!osWindow.flagMan.IsFlagSet(GeorgeHasBook) &&
                !osWindow.flagMan.IsFlagSet(GeorgeDoneTranslating) &&
                !osWindow.flagMan.IsFlagSet(ReceivedDieFromGeorge))
                return;

            EnablePancakeHint(osWindow);
        }

        /// <summary>
        /// Variable 1 ("g Item") is the item that is currently equipped/selected.
        /// Several events set it right after adding an item, so when the add is blocked
        /// by AP interception the event still equips an item the player does not own
        /// (e.g. the crafted torch), which shows it in the equipped slot and lets the
        /// "use item" checks pass. Clear it whenever the item is not in the inventory.
        /// </summary>
        public static void ClearUnownedEquippedItem(OneshotWindow osWindow)
        {
            int equipped = osWindow.varMan.GetVariable(1);
            if (equipped <= 0) return;
            if (osWindow.menuMan.ItemMan.HasItem(equipped)) return;

            Mod.Context.Logger.Log($"Archipelago: clearing equipped item {equipped} (not owned)");
            osWindow.varMan.SetVariable(1, 0);
        }

        public static void Tick()
        {
                try {
//                        Mod.Context.Logger.Log("[AP DEBUG] Tick entered");
                // Never leave the "an AP item is being applied" guard stuck from a
                // previous pass: while it is set, every pickup skips its location check.
                ArchipelagoClient.ReceivingAPItem = false;

        if (ArchipelagoClient.Session == null)
        {
//            Mod.Context.Logger.Log("[AP DEBUG] AP client null");
            return;
        }

        if (Game1.windowMan == null)
        {
//            Mod.Context.Logger.Log("[AP DEBUG] windowMan null");
            return;
        }

            var osWindow = GetWindow();
            if (osWindow == null) return;

            // Keep story flags in sync with AP-granted items (gas mask / gloves).
            SyncItemStoryFlags(osWindow);

            // Kip's card: make the card quest reachable when the card came from AP.
            SyncCardQuestFlag(osWindow);

            // George's Die: re-create the Library exit flag if the Die arrived from AP
            // after the player already left her room.
            SyncPancakeHintFlag(osWindow);

            // Silver's Amber scene / chess is handled by SilverAmberPatches when the
            // Amber came from AP (the scene itself sets flag 177).

            // Don't leave an intercepted (not owned) item in the equipped slot.
            ClearUnownedEquippedItem(osWindow);

            // Re-queue everything the slot has received (save load / AP save activation).
            // Waits until the AP session is connected.
            if (PendingItemResync && ArchipelagoClient.Connected)
            {
                PendingItemResync = false;
                ArchipelagoClient.ResyncReceivedItems();
            }

            // Give items
            while (PendingItems.TryDequeue(out int itemId))
            {
                // The AP server resends every item on each login; don't put back an item
                // the game has already consumed or given away (e.g. the Lightbulb).
                // Re-pickable items (lenses) are exempt: the game hands them out again.
                if (ConsumedItems.Contains(itemId) && !RePickableItems.Contains(itemId))
                {
                    Mod.Context.Logger.Log($"Archipelago: skipping item {itemId} (already consumed/given away)");
                    continue;
                }

                // Existing saves made before removals were tracked: if the sun was already
                // given to Maize (flag 12), the Lightbulb must not be granted again.
                if (itemId == 1 && osWindow.flagMan.IsFlagSet(12))
                {
                    Mod.Context.Logger.Log("Archipelago: skipping Lightbulb (already given to Maize)");
                    continue;
                }

                var ItemInterceptedBefore = LocationTracker.InterceptedItems?.Contains(itemId) ?? false;
                if (!ItemInterceptedBefore) {
                Mod.Context.Logger.Log($"Archipelago: Applying item ID {itemId}");
                ArchipelagoClient.ReceivingAPItem = true;
                try
                {
                if (itemId >= 1 && itemId <= 78 && itemId != 2)
                {
                        if (itemId == 45) {
                                // "Photo of Niko" hands out one random photo. The server
                                // replays every item on each resync, so only give photos
                                // the player does not own yet; when the album is full
                                // there is nothing left to hand out (and the old code used
                                // to index an empty list, crashing every single Tick).
                                var itemMan = osWindow.menuMan.ItemMan;
                                var available = PhotoIds.FindAll(p => !itemMan.HasItem(p));
                                if (available.Count > 0) {
                                        var PhotoId = available[random.Next(available.Count)];
                                        itemMan.AddItem(PhotoId);
                                        PhotoIds.Remove(PhotoId);
                                }
                                else {
                                        Mod.Context.Logger.Log("Archipelago: item 45 (Photo of Niko) - all photos already owned, skipping");
                                }
                        }
                        else {
                                osWindow.menuMan.ItemMan.AddItem(itemId);
                        }
                }
                else if (itemId >= 1000 && itemId < 1100) // FILE items
                {
                        HandleFileItem(itemId, osWindow);
                }
                else if (itemId >= 1100 && itemId < 1200) // wallpapers
                {
                        HandleWallpaperItem(itemId, osWindow);
                }
                else if (itemId >= 1200 && itemId < 1300) // themes
                {
                        HandleThemeItem(itemId, osWindow);
                }
                else if (itemId >= 1300 && itemId < 1400) // friends/messages
                {
                        HandleFriendItem(itemId, osWindow);
                }
                else if (itemId >= 1400 && itemId < 1500) // badges
                {
                        HandleBadgeItem(itemId, osWindow);
                }
                }
                finally
                {
                    // Must always be reset: if an item handler throws while this is true,
                    // every later pickup would be treated as an AP grant and its location
                    // check would be skipped (only the one Tick error is logged).
                    ArchipelagoClient.ReceivingAPItem = false;
                }
                }
            }

            // Execute traps
            while (PendingTraps.TryDequeue(out string? trapType))
                ExecuteTrap(trapType!, osWindow);

            // Forward chat — route hints to APHintsWindow too
            while (PendingChat.TryDequeue(out string? msg))
            {
                APClientWindow.AddMessage(msg!);
                // AP hint messages contain "Hint:" prefix
                if (msg!.Contains("Hint:") || msg.Contains("[Hint]"))
                    APHintsWindow.AddHint(msg);
            }

            // Refresh location list when AP server confirms checks
            if (PendingLocationRefresh)
            {
                PendingLocationRefresh = false;
                APLocationWindow.Refresh();
            }}
        catch (Exception ex)
    {
        Mod.Context.Logger.Log($"[AP ERROR] Tick crash: {ex}");
    }
        }

private static void HandleFileItem(int itemId, OneshotWindow osWindow)
{
    var fs = Game1.windowMan.FileSystem;

    string id = itemId.ToString();

    var file = new TWMFile(
        $"ap_file_{id}",         // internal name
        $"AP File {id}",         // display name
        LaunchableWindowType.GALLERY   // or another type if needed
    );

    fs.WriteFile("/docs_foldername/", file);

    Game1.windowMan.SaveDesktopAndFileSystem();

    APClientWindow.AddMessage($"[File] Created AP file {id}");
}

private static readonly Dictionary<int, string> WallpaperItemMap = new Dictionary<int, string>
{
    { 1100, "lamp" },
    { 1101, "factory" },
    { 1102, "navigate" },
    { 1103, "courtyard" },
    { 1104, "ruins" },
    { 1105, "catwalks" },
    { 1106, "library" },
    { 1107, "secret" },
    { 1108, "lamplighter" },
    { 1109, "cafe" },
    { 1110, "plant" },
    { 1111, "tower" },
};

private static readonly Dictionary<int, string> ThemeItemMap = new Dictionary<int, string>
{
    { 1200, "blue" },
    { 1201, "teal" },
    { 1202, "green" },
    { 1203, "yellow" },
    { 1204, "red" },
    { 1205, "pink" },
    { 1206, "orange" },
    { 1207, "white" },
    { 1208, "rainbow" },
};

private static readonly Dictionary<int, string> ProfileItemMap = new Dictionary<int, string>
{
    { 1300, "prophetbot" },
    { 1301, "silver" },
    { 1302, "rowbot" },
    { 1303, "shepherd" },
    { 1304, "magpie" },
    { 1305, "calamus" },
    { 1306, "alula" },
    { 1307, "maize" },
    { 1308, "ling" },
    { 1309, "watcher" },
    { 1310, "mason" },
    { 1311, "lamplighter" },
    { 1312, "kelvin" },
    { 1313, "kip" },
    { 1314, "george1" },
};

private static string MapItemId(int itemId, Dictionary<int, string> map, string label)
{
    if (map.TryGetValue(itemId, out string? gameId))
        return gameId;
    APClientWindow.AddMessage($"[{label}] Warning: no game string mapping for item {itemId}");
    return itemId.ToString();
}

private static void HandleWallpaperItem(int itemId, OneshotWindow osWindow)
{

    string gameId = MapItemId(itemId, WallpaperItemMap, "Wallpaper");

    if (LocationTracker.WallpaperToLocation == null ||
        !LocationTracker.WallpaperToLocation.TryGetValue(gameId, out long locId))
    {
        APClientWindow.AddMessage($"[Wallpaper] Warning: no location mapping for '{gameId}' (item {itemId})");
        return;
    }

    if (SentButUnreceived.Contains(locId)) {
        Game1.windowMan.UnlockMan.UnlockWallpaper(gameId);

        Game1.windowMan.FileSystem.CreateWallpaperFile(gameId);

        Game1.windowMan.SaveDesktopAndFileSystem();

        APClientWindow.AddMessage($"[Wallpaper] Unlocked wallpaper '{gameId}'");

        SentButUnreceived.Remove(locId);
    } else {
        ReceivedButUnsent.Add(locId);
    }

    
}

private static void HandleThemeItem(int itemId, OneshotWindow osWindow)
{
    string gameId = MapItemId(itemId, ThemeItemMap, "Theme");

    if (LocationTracker.ThemeToLocation == null ||
        !LocationTracker.ThemeToLocation.TryGetValue(gameId, out long locId))
    {
        APClientWindow.AddMessage($"[Theme] Warning: no location mapping for '{gameId}' (item {itemId})");
        return;
    }

    if (SentButUnreceived.Contains(locId)) {
        Game1.windowMan.UnlockMan.UnlockTheme(gameId);

        Game1.windowMan.FileSystem.CreateThemeFile(gameId);

        Game1.windowMan.SaveDesktopAndFileSystem();

        APClientWindow.AddMessage($"[Theme] Unlocked theme '{gameId}'");

        SentButUnreceived.Remove(locId);
    } else {
        ReceivedButUnsent.Add(locId);
    }

    
}

private static void HandleFriendItem(int itemId, OneshotWindow osWindow)
{
    string gameId = MapItemId(itemId, ProfileItemMap, "Profile");

    if (LocationTracker.ProfileToLocation == null ||
        !LocationTracker.ProfileToLocation.TryGetValue(gameId, out long locId))
    {
        APClientWindow.AddMessage($"[Profile] Warning: no location mapping for '{gameId}' (item {itemId})");
        return;
    }

    if (SentButUnreceived.Contains(locId)) {

        Game1.windowMan.UnlockMan.UnlockProfile(gameId);

        Game1.windowMan.SaveDesktopAndFileSystem();

        APClientWindow.AddMessage($"[Profile] Unlocked profile '{gameId}'");
        
        SentButUnreceived.Remove(locId);
    } else {
        ReceivedButUnsent.Add(locId);
    }
}

private static readonly Dictionary<int, string> BadgeItemMap = new Dictionary<int, string>
{
    { 1400, "CHAOTIC_EVIL" },
    { 1401, "SHOCK" },
    { 1402, "EXTREME_BARTERING" },
    { 1403, "RAM_WHISPERER" },
    { 1404, "WE_RIDE_AT_DAWN" },
    { 1405, "SECRET" },
    { 1406, "BOOKWORM" },
    { 1407, "PANCAKES" },
    { 1408, "REBIRTH" },
    { 1409, "ONESHOT" },
};

private static void HandleBadgeItem(int itemId, OneshotWindow osWindow)
{
    string badgeId = itemId.ToString();
    if (BadgeItemMap.TryGetValue(itemId, out string? mappedId))
        badgeId = mappedId;

    if (LocationTracker.BadgeToLocation == null ||
        !LocationTracker.BadgeToLocation.TryGetValue(badgeId, out long locId))
    {
        APClientWindow.AddMessage($"[Badge] Warning: no location mapping for '{badgeId}' (item {itemId})");
        return;
    }

    if (SentButUnreceived.Contains(locId)) {
        Game1.windowMan.UnlockMan.UnlockAchievement(badgeId);

        Game1.windowMan.SaveDesktopAndFileSystem();

        APClientWindow.AddMessage($"[Badge] Unlocked badge '{badgeId}'");

        SentButUnreceived.Remove(locId);
    } else {
        ReceivedButUnsent.Add(locId);
    }
}

        private static void ExecuteTrap(string trapType, OneshotWindow osWindow)
        {
            Mod.Context.Logger.Log($"Archipelago: Trap — {trapType}");
            switch (trapType)
            {
                case "Spooky Popup Trap":
                    osWindow.ShowModalWindow(
                        ModalWindow.ModalType.Info,
                        "( ._.) ʕ•ᴥ•ʔ boo.",
                        null, playModalNoise: true, canAutomash: true);
                    break;
                case "Crash Trap":
                    APClientWindow.AddMessage("[Trap] Saving and closing...");
                    osWindow.gameSaveMan.MakeSave();
                    osWindow.ExitGame();
                    break;
            }
        }
    
        public static void EnqueueToast(string icon, string message)
        {
            Mod.EnqueueCallback(() =>
            {
                GameStateManager.GetToastManager()
                    ?.AddToast(icon, message);
            });
        }
    }
}
