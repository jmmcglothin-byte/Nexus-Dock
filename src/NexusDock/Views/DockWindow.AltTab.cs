using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using NexusDock.Services;

namespace NexusDock.Views
{
    /// <summary>
    /// Shows the dock while the Alt+Tab switcher is open. A low-level keyboard hook watches only for Tab pressed
    /// with Alt held and for Alt being released; no other keys are looked at or recorded.
    /// When Alt is let go, the dock goes back to how it was: behind the app you picked (behind-windows mode), or
    /// hidden again if a full-screen game is still in front.
    /// </summary>
    public partial class DockWindow
    {
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        private const uint VK_TAB = 0x09, VK_MENU = 0x12, VK_LMENU = 0xA4, VK_RMENU = 0xA5, LLKHF_ALTDOWN = 0x20;
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

        private IntPtr _kbHook;
        private LowLevelKeyboardProc _kbProc;   // kept in a field so it isn't garbage-collected while hooked
        private bool _altTabOn, _altTabShowedDock;

        private void ApplyAltTab()
        {
            if (S.ShowOnAltTab && _kbHook == IntPtr.Zero)
            {
                _kbProc = KeyboardProc;
                _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, GetModuleHandle(null), 0);
                if (_kbHook == IntPtr.Zero) Log.Info("Alt+Tab: couldn't watch the keyboard (error " + Marshal.GetLastWin32Error() + ")");
            }
            else if (!S.ShowOnAltTab && _kbHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_kbHook);
                _kbHook = IntPtr.Zero;
            }
        }

        private void RemoveAltTabHook()
        {
            if (_kbHook != IntPtr.Zero) { UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
        }

        private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            // Must return quickly: Windows drops slow hooks. Only Tab-with-Alt and Alt-up matter; work is queued.
            if (nCode >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int msg = (int)wParam;
                if (k.vkCode == VK_TAB && (msg == WM_SYSKEYDOWN || msg == WM_KEYDOWN) && (k.flags & LLKHF_ALTDOWN) != 0)
                {
                    if (!_altTabOn) { _altTabOn = true; Dispatcher.BeginInvoke(new Action(BeginAltTab)); }
                }
                else if (_altTabOn && (k.vkCode == VK_MENU || k.vkCode == VK_LMENU || k.vkCode == VK_RMENU) && (msg == WM_KEYUP || msg == WM_SYSKEYUP))
                {
                    _altTabOn = false;
                    Dispatcher.BeginInvoke(new Action(() => _ = EndAltTabAsync()));
                }
            }
            return CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private void BeginAltTab()
        {
            if (_hiddenByUser || _editMode) return; // you hid it on purpose: leave it hidden
            bool needed = !S.DockOnTop || !IsVisible;
            if (!needed) return;
            _altTabShowedDock = true;
            if (!IsVisible && S.Panels.First(p => p.IsMain).Modules.Count > 0) Show();
            SetFloatsVisible(true);
            Topmost = true;
            foreach (var f in FloatingPanels) f.Topmost = true;
        }

        private async Task EndAltTabAsync()
        {
            if (!_altTabShowedDock) return;
            _altTabShowedDock = false;
            await Task.Delay(250); // let Windows bring the chosen app forward first
            if (_altTabOn) return;  // Alt+Tab started again meanwhile

            if (S.DockOnTop)
            {
                // Only here because game mode had hidden it: hide again if the game is still in front.
                if (_game.Active) { Hide(); SetFloatsVisible(false); }
                return;
            }
            // Behind-windows mode: tuck the dock (and floating panels) just behind the app you switched to.
            Topmost = false;
            foreach (var f in FloatingPanels) f.Topmost = false;
            IntPtr fg = GetForegroundWindow();
            bool dockPicked = fg == _hwnd || FloatingPanels.Any(f => f.Handle == fg);
            if (fg == IntPtr.Zero || dockPicked) return;
            SetWindowPos(_hwnd, fg, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            foreach (var f in FloatingPanels.Where(f => f.IsVisible))
                SetWindowPos(f.Handle, fg, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }
}
