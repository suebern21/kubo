using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Kubo.Models;
using Kubo.Native;

namespace Kubo.Services
{
    public sealed class TrayIconService : IDisposable
    {
        private const uint CallbackMessage = 0x8000 + 42; // WM_APP + 42
        private const uint TrayIconId = 1;

        private readonly HwndSource _messageWindow;
        private readonly uint _taskbarCreatedMsg;
        private readonly Icon _icon;
        private readonly Action _onOpenStudio;
        private readonly Action _onOpenShortcuts;
        private readonly Action<string> _onOpenGroup;
        private readonly Action _onExit;
        private readonly Action _onTaskbarRecreated;

        private ContextMenu? _contextMenu;
        private bool _added;
        private bool _disposed;

        public TrayIconService(
            Icon icon,
            string tooltip,
            Action onOpenStudio,
            Action onOpenShortcuts,
            Action<string> onOpenGroup,
            Action onExit,
            Action onTaskbarRecreated)
        {
            _icon = icon;
            _onOpenStudio = onOpenStudio;
            _onOpenShortcuts = onOpenShortcuts;
            _onOpenGroup = onOpenGroup;
            _onExit = onExit;
            _onTaskbarRecreated = onTaskbarRecreated;

            _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");

            var parameters = new HwndSourceParameters("KuboTrayMessageWindow")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0
            };
            _messageWindow = new HwndSource(parameters);
            _messageWindow.AddHook(WndProc);

            AddTrayIcon(tooltip);
        }

        private void AddTrayIcon(string tooltip)
        {
            var data = new NativeMethods.NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
                hWnd = _messageWindow.Handle,
                uID = TrayIconId,
                uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
                uCallbackMessage = CallbackMessage,
                hIcon = _icon.Handle,
                szTip = tooltip
            };

            _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref data);
        }

        public void RebuildMenu(IReadOnlyList<GroupConfig> groups)
        {
            var menu = new ContextMenu
            {
                Style = (Style)Application.Current.FindResource("TrayContextMenuStyle")
            };

            var itemStyle = (Style)Application.Current.FindResource("TrayMenuItemStyle");
            var sepStyle = (Style)Application.Current.FindResource("TrayMenuSeparatorStyle");

            AddMenuItem(menu, "Abrir Kubo Studio", itemStyle, _onOpenStudio);
            AddMenuItem(menu, "Carpeta de accesos (.lnk)", itemStyle, _onOpenShortcuts);

            menu.Items.Add(new Separator { Style = sepStyle });

            foreach (var group in groups)
            {
                string gid = group.Id;
                AddMenuItem(menu, group.Name, itemStyle, () => _onOpenGroup(gid));
            }

            menu.Items.Add(new Separator { Style = sepStyle });
            AddMenuItem(menu, "Salir de Kubo", itemStyle, _onExit);

            _contextMenu = menu;
        }

        private static void AddMenuItem(ContextMenu menu, string header, Style style, Action onClick)
        {
            var item = new MenuItem { Header = header, Style = style };
            item.Click += (_, _) => onClick();
            menu.Items.Add(item);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if ((uint)msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
            {
                AddTrayIcon("Kubo");
                _onTaskbarRecreated();
                return IntPtr.Zero;
            }

            if ((uint)msg == CallbackMessage)
            {
                uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
                if (mouseMsg == NativeMethods.WM_LBUTTONUP)
                {
                    _onOpenStudio();
                    handled = true;
                }
                else if (mouseMsg == NativeMethods.WM_RBUTTONUP || mouseMsg == NativeMethods.WM_CONTEXTMENU)
                {
                    ShowContextMenu();
                    handled = true;
                }
            }

            return IntPtr.Zero;
        }

        private void ShowContextMenu()
        {
            if (_contextMenu == null) return;

            // Foregrounding the hidden owner window ensures clicking anywhere else dismisses the popup menu.
            NativeMethods.SetForegroundWindow(_messageWindow.Handle);
            _contextMenu.Placement = PlacementMode.MousePoint;
            _contextMenu.IsOpen = true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_added)
            {
                var data = new NativeMethods.NOTIFYICONDATA
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
                    hWnd = _messageWindow.Handle,
                    uID = TrayIconId
                };
                NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref data);
                _added = false;
            }

            _messageWindow.RemoveHook(WndProc);
            _messageWindow.Dispose();
            _icon.Dispose();
        }
    }
}
