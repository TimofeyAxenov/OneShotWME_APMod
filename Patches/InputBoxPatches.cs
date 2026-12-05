using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Xna.Framework.Input;
using WorldMachineLoader.API.Core;
using WorldMachineLoader.API.UI.Controls;

namespace OneShot.Archipelago.Patches
{
    /// <summary>
    /// WML's InputBox maps keys with a hard-coded US layout: the numpad decimal key
    /// (Keys.Decimal) returns nothing, and on a Russian layout the '.' key is the
    /// physical US '/' key (Keys.OemQuestion), so it produced '/' or nothing.
    /// This postfix lets the OS keyboard layout supply the period (and the numpad
    /// decimal always gives '.').
    /// </summary>
    public static class InputBoxPatches
    {
        [GamePatch(typeof(InputBox), "KeyToChar", PatchType.Postfix, typeof(Keys), typeof(bool), typeof(bool))]
        public static void KeyToChar_Postfix(Keys key, bool shift, bool capsLock, ref char? __result)
        {
            if (key == Keys.Decimal)
            {
                __result = '.';
                return;
            }

            if (key == Keys.OemQuestion)
            {
                char? layoutChar = LayoutChar(key, shift, capsLock);
                if (layoutChar == '.')
                    __result = '.';
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool GetKeyboardState(byte[] lpKeyState);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);

        private static char? LayoutChar(Keys key, bool shift, bool capsLock)
        {
            try
            {
                byte[] state = new byte[256];
                GetKeyboardState(state);
                state[0x10] = shift ? (byte)0x80 : (byte)0;   // VK_SHIFT
                state[0x14] = capsLock ? (byte)1 : (byte)0;   // VK_CAPITAL (toggle state)

                uint threadId = GetWindowThreadProcessId(GetForegroundWindow(), out _);
                IntPtr layout = GetKeyboardLayout(threadId);

                var buffer = new StringBuilder(8);
                uint vk = (uint)key;
                uint scan = MapVirtualKey(vk, 0);
                int count = ToUnicodeEx(vk, scan, state, buffer, buffer.Capacity, 0, layout);
                return count > 0 && buffer.Length > 0 ? buffer[0] : (char?)null;
            }
            catch
            {
                return null;
            }
        }
    }
}
