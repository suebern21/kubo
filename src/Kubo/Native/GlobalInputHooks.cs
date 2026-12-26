using System;
using System.Runtime.InteropServices;

namespace Kubo.Native
{
    public sealed class GlobalInputHooks : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;

        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;

        private const uint VK_TAB = 0x09;
        private const uint VK_MENU = 0x12;
        private const uint VK_LMENU = 0xA4;
        private const uint VK_RMENU = 0xA5;
        private const uint LLKHF_ALTDOWN = 0x20;

        private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public NativeMethods.POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        private readonly LowLevelHookProc _kbProc;
        private readonly LowLevelHookProc _mouseProc;
        private readonly Func<NativeMethods.POINT, bool, bool> _mouseFilter;
        private IntPtr _kbHookId = IntPtr.Zero;
        private IntPtr _mouseHookId = IntPtr.Zero;
        private bool _altTabEngaged;

        public event Action? AltTabPressed;
        public event Action? AltReleased;
        public event Action<NativeMethods.POINT>? LeftMouseDown;
        public event Action<NativeMethods.POINT>? RightMouseDown;

        public GlobalInputHooks(Func<NativeMethods.POINT, bool, bool> mouseFilter)
        {
            _mouseFilter = mouseFilter;
            _kbProc = KeyboardHookCallback;
            _mouseProc = MouseHookCallback;
        }

        public void Start(bool enableKeyboardHook)
        {
            IntPtr hMod = GetModuleHandle(null);
            if (_mouseHookId == IntPtr.Zero)
            {
                _mouseHookId = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
            }
            SetKeyboardHookEnabled(enableKeyboardHook);
        }

        public void SetKeyboardHookEnabled(bool enable)
        {
            if (enable && _kbHookId == IntPtr.Zero)
            {
                IntPtr hMod = GetModuleHandle(null);
                _kbHookId = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, hMod, 0);
            }
            else if (!enable && _kbHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_kbHookId);
                _kbHookId = IntPtr.Zero;
                _altTabEngaged = false;
            }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_SYSKEYDOWN || msg == WM_KEYDOWN)
                {
                    var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if (kb.vkCode == VK_TAB && (kb.flags & LLKHF_ALTDOWN) != 0)
                    {
                        _altTabEngaged = true;
                        AltTabPressed?.Invoke();
                    }
                }
                else if (_altTabEngaged && (msg == WM_KEYUP || msg == WM_SYSKEYUP))
                {
                    var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if (kb.vkCode == VK_LMENU || kb.vkCode == VK_RMENU || kb.vkCode == VK_MENU)
                    {
                        _altTabEngaged = false;
                        AltReleased?.Invoke();
                    }
                }
            }
            return CallNextHookEx(_kbHookId, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN)
                {
                    var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (_mouseFilter(ms.pt, true))
                    {
                        LeftMouseDown?.Invoke(ms.pt);
                    }
                }
                else if (msg == WM_RBUTTONDOWN)
                {
                    var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (_mouseFilter(ms.pt, false))
                    {
                        RightMouseDown?.Invoke(ms.pt);
                    }
                }
            }
            return CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_kbHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_kbHookId);
                _kbHookId = IntPtr.Zero;
            }
            if (_mouseHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_mouseHookId);
                _mouseHookId = IntPtr.Zero;
            }
        }
    }
}
