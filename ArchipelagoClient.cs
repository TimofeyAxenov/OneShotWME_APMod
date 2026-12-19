using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.Models;
using Archipelago.MultiClient.Net.Packets;
using APMessageLog = Archipelago.MultiClient.Net.MessageLog.Messages.LogMessage;
using OneShot.Archipelago.UI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using Archipelago.MultiClient.Net.MessageLog.Messages;

namespace OneShot.Archipelago
{
    public static class ArchipelagoClient
    {
        public static ArchipelagoSession? Session { get; private set; }
        public static bool Connected => Session?.Socket.Connected ?? false;

        public static Dictionary<string, object>? SlotData { get; private set; }

        // Track which logical key items (IDs 700‑704) the player currently owns.
        // Items arrive on the AP network thread while the game thread reads this set
        // (region/tower gates) and saves clear it, so it is guarded by a lock: a HashSet
        // resized during a concurrent read can corrupt itself and hang or crash the game.
        private static readonly System.Collections.Generic.HashSet<int> _ownedLogicalKeys =
            new System.Collections.Generic.HashSet<int>();
        private static readonly object _ownedLogicalKeysLock = new object();

        public static void AddOwnedLogicalKey(int keyId)
        {
            lock (_ownedLogicalKeysLock) _ownedLogicalKeys.Add(keyId);
        }

        public static bool HasOwnedLogicalKey(int keyId)
        {
            lock (_ownedLogicalKeysLock) return _ownedLogicalKeys.Contains(keyId);
        }

        public static void ClearOwnedLogicalKeys()
        {
            lock (_ownedLogicalKeysLock) _ownedLogicalKeys.Clear();
        }

        private static readonly HashSet<long> CheckedLocations = new();

        public static HashSet<int> PendingAPItems = new HashSet<int>();

        public static bool ReceivingAPItem = false;

        public static bool IsLocationChecked(long locationId)
        {
            return CheckedLocations.Contains(locationId);
        }


        public static void MarkLocationChecked(long locationId)
        {
            CheckedLocations.Add(locationId);
        }

        public static bool IsLocationInSeed(long locationId)
        {
            return Session?.Locations.AllLocations.Contains(locationId) ?? false;
        }

/// <summary>
/// True if the server already has this location checked for the slot. Used to
/// avoid re-sending checks that the mod has to grant out of the normal order.
/// </summary>
public static bool IsCheckedOnServer(long locationId)
{
    var session = Session;
    if (session == null) return false;
    return session.Locations.AllLocationsChecked.Contains(locationId);
}

        public static bool Connect(string host, int port, string slotName, string? password = null)
        {
            try
            {
                Session = ArchipelagoSessionFactory.CreateSession(host, port);
                Session.Items.ItemReceived += OnItemReceived;
                Session.MessageLog.OnMessageReceived += OnMessageReceived;
                Session.Locations.CheckedLocationsUpdated += OnCheckedLocationsUpdated;

                var result = Session.TryConnectAndLogin(
                    game: "OneShot: World Machine Edition",
                    name: slotName,
                    itemsHandlingFlags: ItemsHandlingFlags.AllItems,
                    password: password
                );

                if (result is LoginSuccessful success)
                {
                    SlotData = success.SlotData;
                    object optionsObj;
                    if (SlotData != null && SlotData.TryGetValue("options", out optionsObj)
                                         && optionsObj is JObject optionsJson)
                    {
                        foreach (var kvp in optionsJson)
                            SlotData[kvp.Key] = kvp.Value!;
                    }

                    object goalVal;
                    string goalStr = SlotData != null && SlotData.TryGetValue("Goal", out goalVal)
                        ? goalVal.ToString()
                        : "unknown";
                    Mod.Context.Logger.Log($"Archipelago: Connected as {slotName}! Goal = {goalStr}");
                    APClientWindow.AddMessage($"Connected as {slotName}!");
                    return true;
                }
                else if (result is LoginFailure failure)
                {
                    Mod.Context.Logger.Log($"Archipelago: Connection failed — {string.Join(", ", failure.Errors)}");
                    return false;
                }

                return false;
            }
            catch (Exception ex)
            {
                Mod.Context.Logger.Log($"Archipelago: Exception during connect — {ex.Message}");
                return false;
            }
        }

        private static void OnItemReceived(ReceivedItemsHelper helper)
        {
            RouteItem(helper.DequeueItem(), announce: true);
        }

        /// <summary>
        /// Routes one AP item to the game. Every item is processed: the server resends the
        /// whole item stream on login, re-applying an owned item is a no-op, and items the
        /// player already used up are filtered by GameStateManager.Tick via ConsumedItems.
        /// (The old "already applied" counters could desync with ResetItemTracking and
        /// silently swallow newly received items.)
        /// </summary>
        private static void RouteItem(ItemInfo item, bool announce)
        {
            long gameItemId = item.ItemId - LocationTracker.ITEM_ID_BASE;
            if (announce)
                Mod.Context.Logger.Log($"Archipelago: Received '{item.ItemName}' AP={item.ItemId} gameId={gameItemId}");

            if (item.Player.Equals(Session?.Players.ActivePlayer))
            {
                GameStateManager.EnqueueToast("", $"Got\n{item.ItemDisplayName}");
            }
            else
            {
                GameStateManager.EnqueueToast("", $"{item.ItemDisplayName}\nsent to you by\n{item.Player.Alias}");
            }

            // Logical keys (700-704) — no game action, just notify and track ownership
            if (gameItemId >= 700 && gameItemId <= 704)
            {
                AddOwnedLogicalKey((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Key] Received: {item.ItemName}");
                return;
            }

            // Filler
            if (gameItemId == 900)
            {
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Filler] Received: {item.ItemName}");
                return;
            }

            // Game items (IDs 1-80 in game = ITEM_ID_BASE+1 to ITEM_ID_BASE+80 in AP)
            if (gameItemId >= 1 && gameItemId <= 80)
            {
                GameStateManager.PendingItems.Enqueue((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Item] {item.ItemName}");
                return;
            }

            // Collectibles: wallpapers (401-416), profiles (426-451), themes (461-469)
            if ((gameItemId >= 401 && gameItemId <= 416) ||
                (gameItemId >= 426 && gameItemId <= 451) ||
                (gameItemId >= 461 && gameItemId <= 469))
            {
                GameStateManager.PendingItems.Enqueue((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Collectible] {item.ItemName}");
                return;
            }

            // Wallpapers received as AP items (1100-1199)
            if (gameItemId >= 1100 && gameItemId < 1200)
            {
                GameStateManager.PendingItems.Enqueue((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Wallpaper] {item.ItemName}");
                return;
            }

            // Themes received as AP items (1200-1299)
            if (gameItemId >= 1200 && gameItemId < 1300)
            {
                GameStateManager.PendingItems.Enqueue((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Theme] {item.ItemName}");
                return;
            }

            // Profiles received as AP items (1300-1399)
            if (gameItemId >= 1300 && gameItemId < 1400)
            {
                GameStateManager.PendingItems.Enqueue((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Profile] {item.ItemName}");
                return;
            }

            // Badges received from AP (1400-1499)
            if (gameItemId >= 1400 && gameItemId < 1500)
            {
                GameStateManager.PendingItems.Enqueue((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[Badge] {item.ItemName}");
                return;
            }

            // Files received from AP (1000-1099)
            if (gameItemId >= 1000 && gameItemId < 1100)
            {
                GameStateManager.PendingItems.Enqueue((int)gameItemId);
                if (announce)
                    GameStateManager.PendingChat.Enqueue($"[File] {item.ItemName}");
                return;
            }

            Mod.Context.Logger.Log(
                $"Archipelago: Unhandled item '{item.ItemName}' gameId={gameItemId}");
        }

        /// <summary>
        /// True if this slot has ever been sent the given game item (1-80). Used to
        /// re-enable vanilla quest flags whose item may already be used up in-game.
        /// </summary>
        public static bool HasReceivedItem(int gameItemId)
        {
            var session = Session;
            if (session == null) return false;

            var received = session.Items.AllItemsReceived;
            if (received == null) return false;

            long apItemId = LocationTracker.ITEM_ID_BASE + gameItemId;
            foreach (ItemInfo item in received)
            {
                if (item.ItemId == apItemId) return true;
            }
            return false;
        }

        /// <summary>
        /// Re-queues every item already received in this slot. Called when a save is
        /// loaded (or an AP save is activated) so the inventory matches the AP item
        /// stream. Used-up items are skipped later by GameStateManager.Tick.
        /// </summary>
        public static void ResyncReceivedItems()
        {
            var session = Session;
            if (session == null) return;

            var received = session.Items.AllItemsReceived;
            if (received == null || received.Count == 0)
            {
                Mod.Context.Logger.Log("Archipelago: item resync - no received items yet");
                return;
            }

            int inventoryCount = 0;
            foreach (ItemInfo item in received)
            {
                long gameItemId = item.ItemId - LocationTracker.ITEM_ID_BASE;

                if (gameItemId >= 700 && gameItemId <= 704)
                {
                    AddOwnedLogicalKey((int)gameItemId);
                }
                else if (gameItemId >= 1 && gameItemId <= 80)
                {
                    GameStateManager.PendingItems.Enqueue((int)gameItemId);
                    inventoryCount++;
                }
            }

            Mod.Context.Logger.Log($"Archipelago: item resync - queued {inventoryCount} inventory items");
        }

        private static void OnMessageReceived(APMessageLog message)
        {
            switch (message)
            {
                case ItemSendLogMessage
                {
                    IsReceiverTheActivePlayer: false,
                    IsSenderTheActivePlayer: true
                } sendLogMessage:
                {
                    GameStateManager.EnqueueToast("", $"{sendLogMessage.Item.ItemDisplayName}\nwas sent to\n{sendLogMessage.Receiver.Alias}");
                    break;
                }
            }
            GameStateManager.PendingChat.Enqueue(message.ToString());
        }

        private static void OnCheckedLocationsUpdated(
            System.Collections.ObjectModel.ReadOnlyCollection<long> newChecked)
        {
            GameStateManager.PendingLocationRefresh = true;
        }

        public static void SendLocationCheck(long locationId)
        {
            if (!Connected) return;
            Session!.Locations.CompleteLocationChecks(locationId);
        }

        private static ArchipelagoSession? _goalSentSession;

        public static void SendGoalCompletion()
        {
            var session = Session;
            if (session == null || !session.Socket.Connected || session == _goalSentSession)
                return;

            session.Socket.SendPacket(new StatusUpdatePacket
            {
                Status = ArchipelagoClientState.ClientGoal
            });
            _goalSentSession = session;
            Mod.Context.Logger.Log("Archipelago: Sent goal completion.");
            APClientWindow.AddMessage("[Goal] Completed!");
        }

        /// <summary>Returns all missing (unchecked) location names sorted alphabetically.</summary>
        public static List<string> GetMissingLocationNames()
        {
            if (Session == null) return new List<string>();
            var result = new List<string>();
            foreach (long locId in Session.Locations.AllMissingLocations)
            {
                string name = Session.Locations.GetLocationNameFromId(locId)
                              ?? $"Location {locId}";
                result.Add(name);
            }

            result.Sort();
            return result;
        }

        /// <summary>Send a chat message to the AP server.</summary>
        public static void SendChatMessage(string message)
        {
            if (!Connected || string.IsNullOrWhiteSpace(message)) return;
            Session!.Socket.SendPacket(new SayPacket { Text = message });
        }

        public static void Disconnect()
        {
            if (Session != null)
            {
                Session.Items.ItemReceived -= OnItemReceived;
                Session.MessageLog.OnMessageReceived -= OnMessageReceived;
                Session.Locations.CheckedLocationsUpdated -= OnCheckedLocationsUpdated;
                if (Connected) Session.Socket.DisconnectAsync();
            }

            Session = null;
            _goalSentSession = null;
            SlotData = null;
        }

        public static bool IncludeCrafts()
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