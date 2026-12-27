using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using Kubo.Models;
using Kubo.Native;
using Microsoft.Win32;

namespace Kubo.Services
{
    public sealed class RunningWindowInfo
    {
        public IntPtr Handle { get; set; }
        public string ProcessName { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public string AppUserModelId { get; set; } = string.Empty;
        public bool IsMinimized { get; set; }
    }

    public sealed class TaskbarButtonHit
    {
        public string Name { get; set; } = string.Empty;
        public string AutomationId { get; set; } = string.Empty;
        public Rect Bounds { get; set; }
        public double CenterX => Bounds.Left + (Bounds.Width / 2.0);
    }

    public static class WindowService
    {
        private const string StartupRegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "KuboTaskbar";
        private const string PersonalizeRegKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string AppPathsRegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";

        private const string AppsFolderPrefix = "shell:AppsFolder\\";

        private static readonly string ExplorerPath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "msedge", "chrome", "chromium", "brave", "firefox", "librewolf", "waterfox", "zen", "opera", "vivaldi", "arc"
        };

        private static NativeMethods.ITaskbarList? _taskbarList;

        private static NativeMethods.ITaskbarList? GetTaskbarList()
        {
            if (_taskbarList == null)
            {
                try
                {
                    _taskbarList = (NativeMethods.ITaskbarList)new NativeMethods.TaskbarListCom();
                    _taskbarList.HrInit();
                }
                catch
                {
                    _taskbarList = null;
                }
            }
            return _taskbarList;
        }

        public static bool IsWebEntry(AppEntry app)
        {
            return app.Path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   app.Path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        public static string ResolveExecutablePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            // A bare name must never pick up a file planted in the current directory.
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;

            string fileName = Path.GetFileName(path);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                string? regPath = TryResolveAppPaths(Registry.CurrentUser, fileName)
                    ?? TryResolveAppPaths(Registry.LocalMachine, fileName);
                if (!string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath))
                    return regPath;
            }

            string sysPath = Path.Combine(Environment.SystemDirectory, path);
            if (File.Exists(sysPath)) return sysPath;

            string winPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path);
            if (File.Exists(winPath)) return winPath;

            return path;
        }

        private static string? TryResolveAppPaths(RegistryKey root, string exeName)
        {
            try
            {
                using var key = root.OpenSubKey($@"{AppPathsRegKey}\{exeName}", false);
                string? raw = key?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(raw)) return null;
                return Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            }
            catch
            {
                return null;
            }
        }

        public static void TrimWorkingSet(bool collectGc = true)
        {
            try
            {
                if (collectGc)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                }
                NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
            catch
            {
            }
        }

        public static bool IsSystemLightTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeRegKey, false);
                if (key != null)
                {
                    object? appsVal = key.GetValue("AppsUseLightTheme");
                    if (appsVal is int i) return i == 1;
                    object? sysVal = key.GetValue("SystemUsesLightTheme");
                    if (sysVal is int s) return s == 1;
                }
            }
            catch
            {
            }
            return false;
        }

        public static (double ScaleX, double ScaleY) GetMonitorDpiScaleAt(int screenX, int screenY)
        {
            try
            {
                IntPtr hMon = NativeMethods.MonitorFromPoint(
                    new NativeMethods.POINT { X = screenX, Y = screenY },
                    NativeMethods.MONITOR_DEFAULTTONEAREST);

                if (hMon != IntPtr.Zero &&
                    NativeMethods.GetDpiForMonitor(hMon, NativeMethods.MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0 &&
                    dx > 0 && dy > 0)
                {
                    return (dx / 96.0, dy / 96.0);
                }
            }
            catch
            {
            }

            return (1.0, 1.0);
        }

        public static void GetMonitorBoundsAt(int screenX, int screenY, out Rect fullBounds, out Rect workArea)
        {
            try
            {
                IntPtr hMon = NativeMethods.MonitorFromPoint(
                    new NativeMethods.POINT { X = screenX, Y = screenY },
                    NativeMethods.MONITOR_DEFAULTTONEAREST);

                var mi = new NativeMethods.MONITORINFO
                {
                    cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>()
                };

                if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref mi))
                {
                    fullBounds = new Rect(
                        mi.rcMonitor.Left,
                        mi.rcMonitor.Top,
                        Math.Max(1, mi.rcMonitor.Right - mi.rcMonitor.Left),
                        Math.Max(1, mi.rcMonitor.Bottom - mi.rcMonitor.Top));

                    workArea = new Rect(
                        mi.rcWork.Left,
                        mi.rcWork.Top,
                        Math.Max(1, mi.rcWork.Right - mi.rcWork.Left),
                        Math.Max(1, mi.rcWork.Bottom - mi.rcWork.Top));
                    return;
                }
            }
            catch
            {
            }

            fullBounds = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            workArea = SystemParameters.WorkArea;
        }

        public static bool IsPointNearTaskbarBand(NativeMethods.POINT pt)
        {
            GetMonitorBoundsAt(pt.X, pt.Y, out var full, out var work);
            // Bottom, top, left, or right taskbar edge
            return pt.Y >= work.Bottom - 6 ||
                   pt.Y <= work.Top + 6 ||
                   pt.X <= work.Left + 6 ||
                   pt.X >= work.Right - 6 ||
                   !work.Contains(pt.X, pt.Y) && full.Contains(pt.X, pt.Y);
        }

        public static IntPtr GetRootWindowAtPoint(NativeMethods.POINT pt)
        {
            try
            {
                IntPtr hwnd = NativeMethods.WindowFromPoint(pt);
                if (hwnd == IntPtr.Zero) return IntPtr.Zero;
                IntPtr root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
                return root != IntPtr.Zero ? root : hwnd;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        public static bool IsPointOnTaskbar(NativeMethods.POINT pt)
        {
            try
            {
                IntPtr root = GetRootWindowAtPoint(pt);
                if (root == IntPtr.Zero) return false;

                var sb = new StringBuilder(64);
                NativeMethods.GetClassName(root, sb, sb.Capacity);
                string cls = sb.ToString();
                return cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                       cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool HideWindowFromTaskbar(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd)) return false;
            try
            {
                var tl = GetTaskbarList();
                if (tl == null) return false;
                tl.DeleteTab(hWnd);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ShowWindowInTaskbar(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd)) return;
            try
            {
                GetTaskbarList()?.AddTab(hWnd);
            }
            catch
            {
            }
        }

        public static void ApplyDarkTitleBar(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            int dark = 1;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }

        public static void DismissTaskbarTooltipNear(Rect iconBounds)
        {
            if (iconBounds.IsEmpty) return;

            var searchArea = new Rect(
                iconBounds.Left - 140,
                iconBounds.Top - 100,
                iconBounds.Width + 280,
                110);

            int myPid = Environment.ProcessId;
            var sb = new StringBuilder(64);

            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                if (!NativeMethods.IsWindowVisible(hWnd)) return true;

                NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == myPid) return true;

                sb.Clear();
                NativeMethods.GetClassName(hWnd, sb, sb.Capacity);
                string cls = sb.ToString();

                bool isTooltipCandidate =
                    cls.Equals("tooltips_class32", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("Xaml_WindowedPopupClass", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("TaskListThumbnailWnd", StringComparison.OrdinalIgnoreCase);

                if (!isTooltipCandidate) return true;

                if (NativeMethods.GetWindowRect(hWnd, out var r))
                {
                    int w = r.Right - r.Left;
                    int h = r.Bottom - r.Top;
                    if (w > 12 && w < 300 && h > 12 && h < 70)
                    {
                        var winRect = new Rect(r.Left, r.Top, w, h);
                        if (searchArea.IntersectsWith(winRect))
                        {
                            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_HIDE);
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);
        }

        public static List<TaskbarButtonHit> ScanTaskbarButtons()
        {
            var results = new List<TaskbarButtonHit>();
            var trayHandles = new List<IntPtr>();

            IntPtr mainTray = NativeMethods.FindWindow("Shell_TrayWnd", null);
            if (mainTray != IntPtr.Zero) trayHandles.Add(mainTray);

            var sb = new StringBuilder(64);
            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                sb.Clear();
                NativeMethods.GetClassName(hWnd, sb, sb.Capacity);
                if (sb.ToString().Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                {
                    trayHandles.Add(hWnd);
                }
                return true;
            }, IntPtr.Zero);

            foreach (IntPtr tray in trayHandles)
            {
                try
                {
                    var root = AutomationElement.FromHandle(tray);
                    if (root == null) continue;

                    var buttons = root.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                    if (buttons == null) continue;

                    foreach (AutomationElement btn in buttons)
                    {
                        try
                        {
                            var rect = btn.Current.BoundingRectangle;
                            if (rect.IsEmpty || rect.Width < 16 || rect.Width > 220 || rect.Height < 16)
                                continue;

                            results.Add(new TaskbarButtonHit
                            {
                                Name = btn.Current.Name ?? string.Empty,
                                AutomationId = btn.Current.AutomationId ?? string.Empty,
                                Bounds = rect
                            });
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }

            return results;
        }

        public static TaskbarButtonHit? GetTaskbarButtonAtPoint(NativeMethods.POINT pt)
        {
            try
            {
                if (!IsPointOnTaskbar(pt)) return null;

                var el = AutomationElement.FromPoint(new Point(pt.X, pt.Y));
                if (el == null) return null;

                AutomationElement? current = el;
                for (int depth = 0; depth < 6 && current != null; depth++)
                {
                    try
                    {
                        if (current.Current.ControlType == ControlType.Button)
                        {
                            var rect = current.Current.BoundingRectangle;
                            if (!rect.IsEmpty && rect.Width >= 16 && rect.Width <= 220 && rect.Height >= 16)
                            {
                                return new TaskbarButtonHit
                                {
                                    Name = current.Current.Name ?? string.Empty,
                                    AutomationId = current.Current.AutomationId ?? string.Empty,
                                    Bounds = rect
                                };
                            }
                        }
                        current = TreeWalker.ControlViewWalker.GetParent(current);
                    }
                    catch
                    {
                        break;
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        public static bool TaskbarButtonMatchesGroupExactId(TaskbarButtonHit hit, GroupConfig group)
        {
            string expected = $"Kubo.TaskbarGroup.{group.Id}";
            int start = hit.AutomationId.IndexOf(expected, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return false;

            // "ia" must not match the button of "ia2".
            int end = start + expected.Length;
            return end == hit.AutomationId.Length || !(char.IsLetterOrDigit(hit.AutomationId[end]) || hit.AutomationId[end] is '_' or '-' or '.');
        }

        public static bool TaskbarButtonMatchesGroupName(TaskbarButtonHit hit, GroupConfig group)
        {
            if (string.IsNullOrWhiteSpace(hit.Name) || string.IsNullOrWhiteSpace(group.Name))
                return false;

            string b = hit.Name.Trim();
            string g = group.Name.Trim();
            return b.Equals(g, StringComparison.OrdinalIgnoreCase) ||
                   b.StartsWith(g + " -", StringComparison.OrdinalIgnoreCase) ||
                   b.StartsWith(g + " (", StringComparison.OrdinalIgnoreCase);
        }

        private static (string ProcessName, string ExePath, string AppUserModelId) QueryProcessInfo(uint pid)
        {
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return (string.Empty, string.Empty, string.Empty);

            try
            {
                string exePath = string.Empty;
                uint capacity = 1024;
                var sb = new StringBuilder((int)capacity);
                if (NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref capacity))
                {
                    exePath = sb.ToString();
                }

                uint idLength = 256;
                var id = new StringBuilder((int)idLength);
                string appId = NativeMethods.GetApplicationUserModelId(hProc, ref idLength, id) == 0 ? id.ToString() : string.Empty;

                return (Path.GetFileNameWithoutExtension(exePath), exePath, appId);
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        // UWP windows belong to ApplicationFrameHost and installed web apps to the browser; both label the window itself.
        private static string GetWindowAppUserModelId(IntPtr hWnd)
        {
            Guid iid = NativeMethods.IID_IPropertyStore;
            if (NativeMethods.SHGetPropertyStoreForWindow(hWnd, ref iid, out var store) != 0 || store == null)
                return string.Empty;

            try
            {
                var key = NativeMethods.PKEY_AppUserModel_ID;
                if (store.GetValue(ref key, out var value) != 0) return string.Empty;
                try
                {
                    return value.vt == 31 ? Marshal.PtrToStringUni(value.ptr) ?? string.Empty : string.Empty;
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref value);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        public static List<RunningWindowInfo> GetOpenWindows()
        {
            var result = new List<RunningWindowInfo>();
            int myPid = Environment.ProcessId;

            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                if (!NativeMethods.IsWindowVisible(hWnd)) return true;

                int len = NativeMethods.GetWindowTextLength(hWnd);
                if (len == 0) return true;

                NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int));
                if (cloaked != 0) return true;

                NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == myPid) return true;

                var sb = new StringBuilder(len + 1);
                NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString();

                var info = QueryProcessInfo(pid);
                string windowAppId = GetWindowAppUserModelId(hWnd);

                result.Add(new RunningWindowInfo
                {
                    Handle = hWnd,
                    ProcessName = info.ProcessName,
                    Title = title,
                    ExecutablePath = info.ExePath,
                    AppUserModelId = windowAppId.Length > 0 ? windowAppId : info.AppUserModelId,
                    IsMinimized = NativeMethods.IsIconic(hWnd)
                });

                return true;
            }, IntPtr.Zero);

            return result;
        }

        // Whole words only: "Raft" is not "Minecraft".
        private static bool TitleMentions(string title, string name) =>
            Regex.IsMatch(title, $@"(?<!\w){Regex.Escape(name.Trim())}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static RunningWindowInfo? FindRunningWindow(AppEntry app, List<RunningWindowInfo> openWindows)
        {
            string expectedProc = app.ProcessName;
            if (string.IsNullOrWhiteSpace(expectedProc) &&
                !IsWebEntry(app) &&
                !app.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                !app.Path.Contains("://"))
            {
                expectedProc = Path.GetFileNameWithoutExtension(app.Path);
            }

            bool isWeb = IsWebEntry(app);
            string expectedAppId = app.Path.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase)
                ? app.Path.Substring(AppsFolderPrefix.Length)
                : string.Empty;
            // Packaged apps ("Family!App") always report their id, so a title that merely mentions them is not a match.
            bool matchByTitle = !expectedAppId.Contains('!') && (expectedAppId.Length > 0 || app.Path.Contains("://"));

            string fallbackToken = !string.IsNullOrWhiteSpace(app.WindowTitleContains)
                ? app.WindowTitleContains
                : (!string.IsNullOrWhiteSpace(app.OriginalName) ? app.OriginalName : app.Name);

            foreach (var win in openWindows)
            {
                if (isWeb)
                {
                    if (!string.IsNullOrWhiteSpace(fallbackToken) &&
                        BrowserProcesses.Contains(win.ProcessName) &&
                        TitleMentions(win.Title, fallbackToken))
                    {
                        return win;
                    }
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(expectedProc) &&
                    win.ProcessName.Equals(expectedProc, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(app.WindowTitleContains) ||
                        win.Title.Contains(app.WindowTitleContains, StringComparison.OrdinalIgnoreCase))
                    {
                        return win;
                    }
                }

                if (expectedAppId.Length > 0 && win.AppUserModelId.Equals(expectedAppId, StringComparison.OrdinalIgnoreCase))
                {
                    return win;
                }

                if (matchByTitle && !BrowserProcesses.Contains(win.ProcessName))
                {
                    if (!string.IsNullOrWhiteSpace(fallbackToken) &&
                        (TitleMentions(win.Title, fallbackToken) ||
                         win.ProcessName.Equals(fallbackToken.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase)))
                    {
                        return win;
                    }
                }
            }

            return null;
        }

        public static bool LaunchAppEntry(AppEntry app, out string? errorReason)
        {
            errorReason = null;
            try
            {
                if (string.IsNullOrWhiteSpace(app.Path))
                {
                    errorReason = "El acceso directo no tiene una ruta configurada.";
                    return false;
                }

                if (app.Path.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = ExplorerPath,
                        Arguments = app.Path,
                        UseShellExecute = true
                    });
                    return true;
                }

                if (IsWebEntry(app) || app.Path.Contains("://"))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = app.Path,
                        Arguments = app.Arguments,
                        UseShellExecute = true
                    });
                    return true;
                }

                string resolved = ResolveExecutablePath(app.Path);
                if (!Path.IsPathFullyQualified(resolved) || !File.Exists(resolved))
                {
                    errorReason = $"No se encontró el archivo:\n{app.Path}";
                    return false;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = resolved,
                    Arguments = app.Arguments,
                    WorkingDirectory = Path.GetDirectoryName(resolved) ?? string.Empty,
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                errorReason = $"No se pudo iniciar {app.Name}: {ex.Message}";
                return false;
            }
        }

        public static void FocusOrToggleWindow(IntPtr hWnd)
        {
            if (NativeMethods.GetForegroundWindow() == hWnd)
            {
                NativeMethods.ShowWindow(hWnd, NativeMethods.SW_MINIMIZE);
                return;
            }

            if (NativeMethods.IsIconic(hWnd))
            {
                NativeMethods.ShowWindow(hWnd, NativeMethods.SW_RESTORE);
            }
            NativeMethods.SetForegroundWindow(hWnd);
        }

        public static void CloseWindow(IntPtr hWnd)
        {
            NativeMethods.PostMessage(hWnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        public static bool IsStartupEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, false);
                return key?.GetValue(StartupValueName) != null;
            }
            catch
            {
                return false;
            }
        }

        // Kubo may have been moved or reinstalled elsewhere since "Iniciar con Windows" was enabled.
        public static void RepairStartupEntry(string exePath)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, false);
                if (key?.GetValue(StartupValueName) is not string command) return;

                string[] parts = command.Split('"');
                string registeredExe = parts.Length > 2 ? parts[1] : command;
                if (!File.Exists(registeredExe))
                {
                    SetStartupEnabled(true, exePath);
                }
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("WindowService.RepairStartupEntry", ex);
            }
        }

        public static void SetStartupEnabled(bool enable, string exePath)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, true);
                if (key == null) return;
                if (enable)
                {
                    key.SetValue(StartupValueName, $"\"{exePath}\" --silent");
                }
                else
                {
                    key.DeleteValue(StartupValueName, false);
                }
            }
            catch
            {
            }
        }

        public static void RevealFileInExplorer(string filePath)
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = ExplorerPath,
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = dir,
                        UseShellExecute = true
                    });
                }
            }
        }
    }
}
