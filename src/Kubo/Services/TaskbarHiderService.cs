using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Kubo.Models;
using Kubo.Native;

namespace Kubo.Services
{
    public sealed class TaskbarHiderService : IDisposable
    {
        private const int VK_MENU = 0x12;

        private readonly Func<KuboConfig> _getConfig;
        private readonly Dispatcher _dispatcher;
        private readonly HashSet<IntPtr> _hiddenHandles = new HashSet<IntPtr>();
        private readonly DispatcherTimer _fallbackTimer;
        private readonly DispatcherTimer _eventDebounceTimer;
        private readonly DispatcherTimer _altSafetyTimer;
        private readonly NativeMethods.WinEventDelegate _winEventProc;

        private IntPtr _winEventHook = IntPtr.Zero;
        private bool _altTabTempVisible;
        private bool _syncInFlight;
        private bool _disposed;

        public TaskbarHiderService(Func<KuboConfig> getConfig, Dispatcher dispatcher)
        {
            _getConfig = getConfig;
            _dispatcher = dispatcher;
            _winEventProc = OnWinEvent;

            _eventDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            _eventDebounceTimer.Tick += (_, _) =>
            {
                _eventDebounceTimer.Stop();
                TriggerSyncAsync();
            };

            _fallbackTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromSeconds(8)
            };
            _fallbackTimer.Tick += (_, _) => TriggerSyncAsync();

            _altSafetyTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(450)
            };
            _altSafetyTimer.Tick += AltSafetyTimer_Tick;
        }

        private static string HiddenWindowsPath => Path.Combine(KuboConfig.DataDir, "hidden-windows.txt");

        // Windows keeps a tab deleted after Kubo is killed, so the next start must be able to bring it back.
        private void RememberHiddenWindows()
        {
            try
            {
                if (_hiddenHandles.Count == 0)
                {
                    File.Delete(HiddenWindowsPath);
                    return;
                }
                File.WriteAllLines(HiddenWindowsPath, _hiddenHandles.Select(h => $"{h.ToInt64()} {GetProcessId(h)}"));
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("TaskbarHiderService.RememberHiddenWindows", ex);
            }
        }

        private static void RestoreWindowsFromPreviousRun()
        {
            try
            {
                if (!File.Exists(HiddenWindowsPath)) return;
                foreach (string line in File.ReadAllLines(HiddenWindowsPath))
                {
                    string[] parts = line.Split(' ');
                    if (parts.Length == 2 && long.TryParse(parts[0], out long handle) && uint.TryParse(parts[1], out uint pid) &&
                        pid != 0 && GetProcessId(new IntPtr(handle)) == pid)
                    {
                        WindowService.ShowWindowInTaskbar(new IntPtr(handle));
                    }
                }
                File.Delete(HiddenWindowsPath);
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("TaskbarHiderService.RestoreWindowsFromPreviousRun", ex);
            }
        }

        private static uint GetProcessId(IntPtr hWnd)
        {
            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            return pid;
        }

        // A restarted Explorer shows every window again.
        public void OnTaskbarRecreated()
        {
            _hiddenHandles.Clear();
            TriggerSyncAsync();
        }

        public void Start()
        {
            RestoreWindowsFromPreviousRun();
            if (_winEventHook == IntPtr.Zero)
            {
                _winEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_OBJECT_DESTROY,
                    NativeMethods.EVENT_OBJECT_SHOW,
                    IntPtr.Zero,
                    _winEventProc,
                    0,
                    0,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
            }

            TriggerSyncAsync();
            _fallbackTimer.Start();
        }

        private void OnWinEvent(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (_disposed || _altTabTempVisible || idObject != NativeMethods.OBJID_WINDOW || hwnd == IntPtr.Zero)
                return;

            if (eventType == NativeMethods.EVENT_OBJECT_SHOW ||
                (eventType == NativeMethods.EVENT_OBJECT_DESTROY && _hiddenHandles.Contains(hwnd)))
            {
                if (!_eventDebounceTimer.IsEnabled)
                {
                    _eventDebounceTimer.Start();
                }
            }
        }

        public void StopAndRestoreAll()
        {
            _fallbackTimer.Stop();
            _eventDebounceTimer.Stop();
            _altSafetyTimer.Stop();
            _altTabTempVisible = false;

            if (_winEventHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_winEventHook);
                _winEventHook = IntPtr.Zero;
            }

            foreach (IntPtr hWnd in _hiddenHandles.ToList())
            {
                WindowService.ShowWindowInTaskbar(hWnd);
            }
            _hiddenHandles.Clear();
            RememberHiddenWindows();
        }

        public void BeginAltTabTemporaryShow()
        {
            var cfg = _getConfig();
            if (!cfg.KeepVisibleInAltTab || _hiddenHandles.Count == 0) return;

            _altTabTempVisible = true;
            foreach (IntPtr hWnd in _hiddenHandles)
            {
                WindowService.ShowWindowInTaskbar(hWnd);
            }
            // Forgetting them is what lets the sync after Alt+Tab hide them again.
            _hiddenHandles.Clear();
            RememberHiddenWindows();
            _altSafetyTimer.Start();
        }

        public async void EndAltTabTemporaryShow()
        {
            try
            {
                if (!_altTabTempVisible) return;
                _altSafetyTimer.Stop();

                await Task.Delay(170);

                if ((NativeMethods.GetAsyncKeyState(VK_MENU) & 0x8000) != 0)
                {
                    _altSafetyTimer.Start();
                    return;
                }

                _altTabTempVisible = false;
                TriggerSyncAsync();
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("TaskbarHiderService.EndAltTabTemporaryShow", ex);
            }
        }

        private void AltSafetyTimer_Tick(object? sender, EventArgs e)
        {
            if (!_altTabTempVisible)
            {
                _altSafetyTimer.Stop();
                return;
            }

            if ((NativeMethods.GetAsyncKeyState(VK_MENU) & 0x8000) == 0)
            {
                _altSafetyTimer.Stop();
                _altTabTempVisible = false;
                TriggerSyncAsync();
            }
        }

        public async void ScheduleBurstSync()
        {
            try
            {
                await Task.Delay(260);
                TriggerSyncAsync();
                await Task.Delay(600);
                TriggerSyncAsync();
                await Task.Delay(1000);
                TriggerSyncAsync();
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("TaskbarHiderService.ScheduleBurstSync", ex);
            }
        }

        public void SyncHiddenWindows()
        {
            TriggerSyncAsync();
        }

        private async void TriggerSyncAsync()
        {
            if (_disposed || _altTabTempVisible || _syncInFlight) return;

            var config = _getConfig();
            var hiddenApps = config.Groups
                .Where(g => g.HideFromTaskbarWhenOpen)
                .SelectMany(g => g.Apps)
                .Where(a => !WindowService.IsWebEntry(a))
                .ToList();

            if (hiddenApps.Count == 0)
            {
                if (_hiddenHandles.Count > 0)
                {
                    foreach (IntPtr h in _hiddenHandles.ToList())
                    {
                        WindowService.ShowWindowInTaskbar(h);
                    }
                    _hiddenHandles.Clear();
                    RememberHiddenWindows();
                }
                return;
            }

            _syncInFlight = true;
            try
            {
                var shouldBeHidden = await Task.Run(() =>
                {
                    var openWindows = WindowService.GetOpenWindows();
                    var matched = new HashSet<IntPtr>();
                    var single = new List<RunningWindowInfo>(1);

                    foreach (var win in openWindows)
                    {
                        single.Clear();
                        single.Add(win);
                        foreach (var app in hiddenApps)
                        {
                            if (WindowService.FindRunningWindow(app, single) != null)
                            {
                                matched.Add(win.Handle);
                                break;
                            }
                        }
                    }

                    return matched;
                });

                if (_disposed || _altTabTempVisible) return;

                bool changed = false;
                foreach (IntPtr hWnd in shouldBeHidden)
                {
                    // Repeated on purpose: Explorer adds the button again when an app returns from the tray.
                    if (WindowService.HideWindowFromTaskbar(hWnd) && _hiddenHandles.Add(hWnd))
                    {
                        changed = true;
                    }
                }

                foreach (IntPtr prev in _hiddenHandles.ToList())
                {
                    if (!NativeMethods.IsWindow(prev))
                    {
                        _hiddenHandles.Remove(prev);
                        changed = true;
                    }
                    else if (!shouldBeHidden.Contains(prev))
                    {
                        WindowService.ShowWindowInTaskbar(prev);
                        _hiddenHandles.Remove(prev);
                        changed = true;
                    }
                }

                if (changed) RememberHiddenWindows();
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("TaskbarHiderService.TriggerSyncAsync", ex);
            }
            finally
            {
                _syncInFlight = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopAndRestoreAll();
        }
    }
}
