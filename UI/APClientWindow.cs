using System.Collections.Generic;
using OneShotMG;
using OneShotMG.src.TWM;
using OneShotMG.src.Util;
using WorldMachineLoader.API.Core;
using WorldMachineLoader.API.UI;
using WorldMachineLoader.API.UI.Controls;

namespace OneShot.Archipelago.UI
{
    public class APClientWindow : ModWindow
    {
        private static APClientWindow? _instance;

        // Chat history is shared by all instances: the game/WML recreate mod windows
        // from scratch when the desktop shortcut is used, so an instance-owned log
        // would be lost (and messages delivered while the window is closed too).
        //
        // It is a fixed-size ring buffer rather than a List: the history must never be
        // able to grow (a game crash was caused by the backing array growing past the
        // .NET 2 GB array limit while the server flooded item-send messages), and it is
        // touched from the network thread as well, so every access is locked.
        private static readonly object _sync = new object();
        private static readonly string[] _lines = new string[MAX_MSGS];
        private static int _lineStart;   // index of the oldest line
        private static int _lineCount;
        private static int _historyRevision;
        private static bool _chatErrorLogged;

        private const int W        = 340;
        private const int H        = 260;
        private const int PAD      = 6;
        private const int ROW_H    = 12;  // pixels per text row
        private const int VISIBLE  = 9;   // visible chat rows
        private const int MAX_MSGS = 200;
        private const int MAX_LINE = 46;

        private int _scroll = 0;
        private int _shownRevision = -1;

        // One Label per visible row — fixed set, text swapped on scroll
        private readonly Label[] _rowLabels = new Label[VISIBLE];
        private InputBox _inputBox;

        public static void Initialize()
        {
            if (_instance != null) return;
            _instance = new APClientWindow();
            Game1.windowMan.AddWindow(_instance);
        }

        public static void Close() { _instance = null; }

        public static void AddMessage(string message)
        {
            try
            {
                Mod.Context.Logger.Log($"[AP] {message}");
                AppendWrapped(message);   // keep the line even if no window is open
            }
            catch (System.Exception ex)
            {
                // Chat is cosmetic. This used to be an unguarded list append that could
                // throw (e.g. OutOfMemoryException) inside a game event script - in
                // practice while sending a location check - and take the game down with
                // it. A chat failure must never crash the game.
                try
                {
                    if (!_chatErrorLogged)
                    {
                        _chatErrorLogged = true;
                        Mod.Context.Logger.Log($"[AP ERROR] chat append failed: {ex.GetType().Name}: {ex.Message}");
                    }
                }
                catch { }
            }
        }

        public APClientWindow()
            : base("AP Chat", "oneshot", W, H, WindowButtons.Minimize)
        {
            _instance = this;
            onClose += OnClosed;

            int y = PAD;

            for (int i = 0; i < VISIBLE; i++)
            {
                _rowLabels[i] = new Label("", new Vec2(PAD, y + i * ROW_H));
                AddControl(_rowLabels[i]);
            }

            // Scroll buttons
            AddControl(new Button("▲", new Vec2(W - 22, PAD),              OnScrollUp));
            AddControl(new Button("▼", new Vec2(W - 22, PAD + VISIBLE * ROW_H - 14), OnScrollDown));

            // Chat input
            y = H - 50;
            AddControl(new Label("Say:", new Vec2(PAD, y)));
            _inputBox = new InputBox(new Vec2(PAD + 30, y), W - PAD - 34, 200);
            _inputBox.Placeholder = "Type a message...";
            AddControl(_inputBox);

            y += 22;
            AddControl(new Button("Send", new Vec2(PAD, y), OnSend));

            _scroll = System.Math.Max(0, HistoryCount - VISIBLE);
            RedrawRows();
            _shownRevision = _historyRevision;
        }

        private static void OnClosed(TWMWindow window)
        {
            if (window is APClientWindow)
                _instance = null;
        }

        protected override void OnUpdate()
        {
            if (!Game1.windowMan.IsWindowFocused(this))
                _inputBox.IsFocused = false;

            if (_shownRevision != _historyRevision)
            {
                _shownRevision = _historyRevision;
                _scroll = System.Math.Max(0, HistoryCount - VISIBLE);
                RedrawRows();
            }
        }

        private void OnScrollUp()
        {
            if (_scroll > 0) { _scroll--; RedrawRows(); }
        }

        private void OnScrollDown()
        {
            int max = System.Math.Max(0, HistoryCount - VISIBLE);
            if (_scroll < max) { _scroll++; RedrawRows(); }
        }

        private void OnSend()
        {
            string text = _inputBox.Text.Trim();
            if (string.IsNullOrEmpty(text)) return;
            ArchipelagoClient.SendChatMessage(text);
            _inputBox.Text = "";
        }

        private static void AppendWrapped(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;

            // Cut absurdly long single messages first: wrapping happens before the
            // buffer rotates, so one giant message could otherwise flood a whole call.
            const int MAX_MESSAGE = MAX_LINE * MAX_MSGS;
            if (msg.Length > MAX_MESSAGE)
                msg = msg.Substring(0, MAX_MESSAGE) + "...";

            lock (_sync)
            {
                while (msg.Length > MAX_LINE)
                {
                    int cut = msg.LastIndexOf(' ', MAX_LINE);
                    if (cut <= 0) cut = MAX_LINE;
                    PushLine(msg.Substring(0, cut));
                    msg = "  " + msg.Substring(cut).TrimStart();
                }
                PushLine(msg);
                _historyRevision++;
            }
        }

        // Caller must hold _sync.
        private static void PushLine(string line)
        {
            if (_lineCount < MAX_MSGS)
            {
                _lines[(_lineStart + _lineCount) % MAX_MSGS] = line;
                _lineCount++;
            }
            else
            {
                _lines[_lineStart] = line;
                _lineStart = (_lineStart + 1) % MAX_MSGS;
            }
        }

        private static int HistoryCount
        {
            get { lock (_sync) return _lineCount; }
        }

        private static string LineAt(int index)
        {
            lock (_sync)
            {
                if (index < 0 || index >= _lineCount) return "";
                return _lines[(_lineStart + index) % MAX_MSGS];
            }
        }

        private void RedrawRows()
        {
            for (int i = 0; i < VISIBLE; i++)
                _rowLabels[i].Text = LineAt(_scroll + i);
        }
    }
}
