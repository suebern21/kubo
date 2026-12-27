using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Kubo.Models;
using Kubo.Native;
using Kubo.Services;
using Kubo.UI;
using Microsoft.Win32;

namespace Kubo
{
    public partial class App : Application
    {
        private readonly string _initialGroup;
        private readonly bool _initialSilent;
        private readonly NativeMethods.POINT _initialCursorPt;
        private readonly CancellationTokenSource _pipeCts = new();
        private readonly object _shortcutSyncLock = new();

        private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Kubo.exe");

        private KuboConfig _config = new KuboConfig();
        private PopupWindow? _popup;
        private StudioWindow? _studio;
        private TrayIconService? _trayIcon;
        private TaskbarHiderService? _taskbarHider;
        private GlobalInputHooks? _inputHooks;

        private DispatcherTimer? _hoverTimer;
        private bool _taskbarScanInFlight;
        private DateTime _lastTaskbarScanAt = DateTime.MinValue;
        private string _hoverCandidateGroupId = string.Empty;
        private DateTime _hoverCandidateSince = DateTime.MinValue;
        private string _suppressHoverGroupId = string.Empty;
        private DateTime _lastDirectClickAt = DateTime.MinValue;
        private string _lastDirectClickGroupId = string.Empty;
        private readonly Dictionary<string, Rect> _groupTaskbarRects = new(StringComparer.OrdinalIgnoreCase);

        public App(string initialGroup, bool initialSilent, int cursorX, int cursorY)
        {
            _initialGroup = initialGroup;
            _initialSilent = initialSilent;
            _initialCursorPt = new NativeMethods.POINT { X = cursorX, Y = cursorY };
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            RegisterCrashSafetyHandlers();

            _config = KuboConfig.LoadOrCreateDefault();
            HydrateSavedAnchorRects();

            _popup = new PopupWindow(
                groupId => Dispatcher.Invoke(() => OpenStudio(groupId)),
                () => Dispatcher.BeginInvoke(new Action(() => _taskbarHider?.ScheduleBurstSync()), DispatcherPriority.Background),
                () =>
                {
                    _hoverCandidateGroupId = string.Empty;
                    _hoverCandidateSince = DateTime.MinValue;
                    if (_studio == null)
                    {
                        ScheduleMemoryTrim(600);
                    }
                },
                isOpen => Dispatcher.BeginInvoke(new Action(() => _studio?.UpdatePreviewButtonVisual(isOpen))),
                () => _studio != null && _studio.IsColorPickerOpen,
                OnAppsReordered);

            SetupTrayIcon();

            _taskbarHider = new TaskbarHiderService(() => _config, Dispatcher);
            _taskbarHider.Start();

            SetupGlobalHooks();
            SetupHoverEngine();
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            _ = Task.Run(() => ListenPipeLoopAsync(_pipeCts.Token));
            _ = Task.Run(() => SyncShortcutsAndIconsBackground(targetGroup: null, rebuildIcons: false, notifyShell: false));
            if (!KuboConfig.UsesCustomDataDir)
            {
                _ = Task.Run(() => WindowService.RepairStartupEntry(ExePath));
            }

            TriggerTaskbarRectsScan();

            if (!string.IsNullOrWhiteSpace(_initialGroup))
            {
                HandleGroupClick(_initialGroup, _initialCursorPt, isDirectHookClick: false);
            }
            else if (!_initialSilent)
            {
                OpenStudio(null);
            }
            else
            {
                ScheduleMemoryTrim(2200);
            }
        }

        private void RegisterCrashSafetyHandlers()
        {
            DispatcherUnhandledException += (_, args) =>
            {
                KuboConfig.LogError("DispatcherUnhandledException", args.Exception);
                RestoreAllHiddenWindowsSafe();
                args.Handled = false;
            };

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                KuboConfig.LogError("AppDomain.UnhandledException", args.ExceptionObject as Exception);
                RestoreAllHiddenWindowsSafe();
            };

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                KuboConfig.LogError("UnobservedTaskException", args.Exception);
                args.SetObserved();
            };

            AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreAllHiddenWindowsSafe();
        }

        private void RestoreAllHiddenWindowsSafe()
        {
            try
            {
                _taskbarHider?.StopAndRestoreAll();
            }
            catch
            {
            }
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _groupTaskbarRects.Clear();
                TriggerTaskbarRectsScan();
            }), DispatcherPriority.Background);
        }

        private void HydrateSavedAnchorRects()
        {
            foreach (var group in _config.Groups)
            {
                if (!_groupTaskbarRects.ContainsKey(group.Id) &&
                    group.SavedAnchorLeft.HasValue && group.SavedAnchorTop.HasValue &&
                    group.SavedAnchorWidth.HasValue && group.SavedAnchorHeight.HasValue)
                {
                    _groupTaskbarRects[group.Id] = new Rect(
                        group.SavedAnchorLeft.Value,
                        group.SavedAnchorTop.Value,
                        group.SavedAnchorWidth.Value,
                        group.SavedAnchorHeight.Value);
                }
            }
        }

        private async void ScheduleMemoryTrim(int delayMs)
        {
            try
            {
                await Task.Delay(delayMs);
                if (_studio == null && (_popup == null || !_popup.IsShowingOrAnimating))
                {
                    WindowService.TrimWorkingSet(collectGc: true);
                }
            }
            catch
            {
            }
        }

        private bool ShouldDispatchMouseClick(NativeMethods.POINT pt, bool isLeftButton)
        {
            // Fast path: ignore clicks across the rest of the desktop when neither popup nor color picker is open
            // and the pointer is outside the taskbar edge band.
            if (_popup != null && _popup.IsShowingOrAnimating)
                return true;

            if (_studio != null && _studio.IsColorPickerOpen)
                return true;

            if (isLeftButton && WindowService.IsPointNearTaskbarBand(pt))
                return true;

            return false;
        }

        private void SetupGlobalHooks()
        {
            _inputHooks = new GlobalInputHooks(ShouldDispatchMouseClick);

            _inputHooks.AltTabPressed += () =>
                Dispatcher.BeginInvoke(new Action(() => _taskbarHider?.BeginAltTabTemporaryShow()), DispatcherPriority.Send);

            _inputHooks.AltReleased += () =>
                Dispatcher.BeginInvoke(new Action(() => _taskbarHider?.EndAltTabTemporaryShow()), DispatcherPriority.Background);

            _inputHooks.LeftMouseDown += pt =>
                Dispatcher.BeginInvoke(new Action(() => HandleGlobalMouseClick(pt, isLeftButton: true)), DispatcherPriority.Send);

            _inputHooks.RightMouseDown += pt =>
                Dispatcher.BeginInvoke(new Action(() => HandleGlobalMouseClick(pt, isLeftButton: false)), DispatcherPriority.Send);

            _inputHooks.Start(ShouldEnableKeyboardHook());
        }

        private bool ShouldEnableKeyboardHook()
        {
            return _config.KeepVisibleInAltTab && _config.Groups.Any(g => g.HideFromTaskbarWhenOpen);
        }

        private void HandleGlobalMouseClick(NativeMethods.POINT pt, bool isLeftButton)
        {
            if (_studio != null && _studio.IsColorPickerOpen && !_studio.IsPointInsideColorPicker(pt))
            {
                IntPtr clickedRoot = WindowService.GetRootWindowAtPoint(pt);
                IntPtr studioHwnd = _studio.WindowHandle;
                if (studioHwnd != IntPtr.Zero && clickedRoot == studioHwnd)
                {
                    _studio.CancelColorPickerIfOpen();
                }
            }

            if (isLeftButton && WindowService.IsPointOnTaskbar(pt))
            {
                var matched = FindGroupAtTaskbarPoint(pt, out _);
                if (matched != null)
                {
                    _lastDirectClickAt = DateTime.UtcNow;
                    _lastDirectClickGroupId = matched.Id;
                    HandleGroupClick(matched.Id, pt, isDirectHookClick: true);
                    return;
                }
            }

            if (_popup != null && _popup.IsShowingOrAnimating)
            {
                if (_popup.IsPointInsideCard(pt)) return;
                if (_studio != null && _studio.ShouldIgnoreGlobalOutsideClick(pt)) return;

                _popup.HideAnimated();
            }
        }

        private GroupConfig? FindGroupAtTaskbarPoint(NativeMethods.POINT pt, out Rect matchedRect)
        {
            matchedRect = Rect.Empty;
            foreach (var group in _config.Groups)
            {
                if (_groupTaskbarRects.TryGetValue(group.Id, out var rect))
                {
                    var hitZone = rect;
                    hitZone.Inflate(2, 2);
                    if (hitZone.Contains(pt.X, pt.Y))
                    {
                        matchedRect = rect;
                        return group;
                    }
                }
            }
            return null;
        }

        private string GetShortcutPathForGroup(GroupConfig group) => ShortcutService.GetShortcutPath(group, _config.Groups);

        private void EnsureGroupShortcutNow(GroupConfig group)
        {
            lock (_shortcutSyncLock)
            {
                string icoPath = IconForge.BuildGroupIcon(group, KuboConfig.IconsDir);
                ShortcutService.CreateGroupShortcut(GetShortcutPathForGroup(group), ExePath, group.Id, icoPath);
            }
        }

        private void OnAppsReordered(GroupConfig group, bool firstAppsChanged)
        {
            bool iconChanged = firstAppsChanged && group.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase);
            if (iconChanged) group.IconVersion++;
            _config.Save();
            OnConfigUpdated(group, iconChanged, iconChanged);
            _studio?.RefreshAppsOf(group);
        }

        private void OnConfigUpdated(GroupConfig? targetGroup, bool iconChanged, bool notifyShell)
        {
            _inputHooks?.SetKeyboardHookEnabled(ShouldEnableKeyboardHook());
            if (_hoverTimer != null) _hoverTimer.IsEnabled = _config.HoverToOpen;
            _taskbarHider?.SyncHiddenWindows();
            _trayIcon?.RebuildMenu(_config.Groups);

            _ = Task.Run(() => SyncShortcutsAndIconsBackground(targetGroup, iconChanged, notifyShell));
            TriggerTaskbarRectsScan();
        }

        private void SyncShortcutsAndIconsBackground(GroupConfig? targetGroup, bool rebuildIcons, bool notifyShell)
        {
            lock (_shortcutSyncLock)
            {
                SyncShortcutsAndIcons(targetGroup, rebuildIcons, notifyShell);
            }
        }

        private void SyncShortcutsAndIcons(GroupConfig? targetGroup, bool rebuildIcons, bool notifyShell)
        {
            try
            {
                string exePath = ExePath;
                var groupsSnapshot = _config.Groups.ToList();
                var validShortcutPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var group in groupsSnapshot)
                {
                    string shortcutPath = ShortcutService.GetShortcutPath(group, groupsSnapshot);
                    validShortcutPaths.Add(shortcutPath);

                    try
                    {
                        string expectedIco = Path.Combine(KuboConfig.IconsDir, $"{group.Id}_v{group.IconVersion}.ico");
                        bool shouldBuild = !File.Exists(expectedIco) ||
                                           (rebuildIcons && (targetGroup == null || targetGroup.Id.Equals(group.Id, StringComparison.OrdinalIgnoreCase)));

                        string icoPath = shouldBuild
                            ? IconForge.BuildGroupIcon(group, KuboConfig.IconsDir)
                            : expectedIco;

                        if (shouldBuild || !ShortcutService.IsGroupShortcutValid(shortcutPath, group.Id))
                        {
                            ShortcutService.CreateGroupShortcut(shortcutPath, exePath, group.Id, icoPath);
                            ShortcutService.SyncPinnedTaskbarShortcutIcon(group.Id, group.Name, exePath, icoPath, notifyShell);
                        }
                    }
                    catch (Exception ex)
                    {
                        // One broken folder must not leave the others without an icon.
                        KuboConfig.LogError($"App.SyncShortcutsAndIcons({group.Id})", ex);
                    }
                }

                foreach (var file in Directory.GetFiles(KuboConfig.ShortcutsDir, "*.lnk"))
                {
                    if (!validShortcutPaths.Contains(file))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("App.SyncShortcutsAndIconsBackground", ex);
            }
        }

        private void SaveGroupAnchorRect(GroupConfig group, Rect rect)
        {
            _groupTaskbarRects[group.Id] = rect;
            double centerX = rect.Left + (rect.Width / 2.0);
            if (!group.SavedAnchorCenterX.HasValue || Math.Abs(group.SavedAnchorCenterX.Value - centerX) > 2.0 ||
                !group.SavedAnchorLeft.HasValue)
            {
                group.SavedAnchorCenterX = centerX;
                group.SavedAnchorLeft = rect.Left;
                group.SavedAnchorTop = rect.Top;
                group.SavedAnchorWidth = rect.Width;
                group.SavedAnchorHeight = rect.Height;
                _config.Save();
            }
        }

        private void HandleGroupClick(string groupId, NativeMethods.POINT clickPt, bool isDirectHookClick)
        {
            if (_popup == null || _config.Groups.Count == 0) return;

            var group = string.IsNullOrWhiteSpace(groupId)
                ? _config.Groups[0]
                : _config.Groups.FirstOrDefault(g => g.Id.Equals(groupId, StringComparison.OrdinalIgnoreCase))
                  ?? _config.Groups[0];

            if (!isDirectHookClick &&
                _lastDirectClickGroupId.Equals(group.Id, StringComparison.OrdinalIgnoreCase) &&
                (DateTime.UtcNow - _lastDirectClickAt).TotalMilliseconds < 340)
            {
                return;
            }

            if (_popup.IsShowingOrAnimating && _popup.CurrentGroupId.Equals(group.Id, StringComparison.OrdinalIgnoreCase))
            {
                if (_popup.IsWithinHoverClickGracePeriod(230))
                {
                    _popup.MarkClickedFromHover();
                    return;
                }

                _suppressHoverGroupId = group.Id;
                _popup.HideAnimated();
                return;
            }

            if (_popup.WasJustClosedByDeactivation(group.Id, withinMs: 280))
            {
                _suppressHoverGroupId = group.Id;
                return;
            }

            _suppressHoverGroupId = string.Empty;

            double? fixedCenterX = group.SavedAnchorCenterX;
            Rect? buttonBounds = _groupTaskbarRects.TryGetValue(group.Id, out var cachedRect) ? cachedRect : null;

            if (WindowService.IsPointOnTaskbar(clickPt))
            {
                var hit = WindowService.GetTaskbarButtonAtPoint(clickPt);
                if (hit != null)
                {
                    fixedCenterX = hit.CenterX;
                    buttonBounds = hit.Bounds;
                    SaveGroupAnchorRect(group, hit.Bounds);
                }
                else if (!buttonBounds.HasValue || !buttonBounds.Value.Contains(clickPt.X, clickPt.Y))
                {
                    WindowService.GetMonitorBoundsAt(clickPt.X, clickPt.Y, out var full, out var work);
                    double barTop = work.Bottom;
                    double barHeight = Math.Max(40, full.Bottom - barTop);
                    var fallbackRect = new Rect(clickPt.X - 22, barTop, 44, barHeight);
                    fixedCenterX = clickPt.X;
                    buttonBounds = fallbackRect;
                    SaveGroupAnchorRect(group, fallbackRect);
                }
            }
            else if (!fixedCenterX.HasValue)
            {
                fixedCenterX = clickPt.X;
            }

            _popup.ShowGroup(
                group,
                fixedCenterX,
                buttonBounds,
                openedByHover: false,
                autoCloseOnLeave: _config.AutoCloseOnLeave,
                previewMode: PopupPreviewMode.None,
                animateTransitionIfOpen: true);

            TriggerTaskbarRectsScan();
        }

        private void SetupHoverEngine()
        {
            _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
            _hoverTimer.Tick += HoverTimer_Tick;
            _hoverTimer.IsEnabled = _config.HoverToOpen;
        }

        private void TriggerTaskbarRectsScan()
        {
            if (_taskbarScanInFlight) return;
            _taskbarScanInFlight = true;
            _lastTaskbarScanAt = DateTime.UtcNow;

            var groupsSnapshot = _config.Groups.ToList();
            Task.Run(() =>
            {
                try
                {
                    var buttons = WindowService.ScanTaskbarButtons();
                    var foundMap = new Dictionary<string, Rect>(StringComparer.OrdinalIgnoreCase);
                    var claimedButtonIndices = new HashSet<int>();

                    foreach (var group in groupsSnapshot)
                    {
                        for (int i = 0; i < buttons.Count; i++)
                        {
                            if (claimedButtonIndices.Contains(i)) continue;
                            if (WindowService.TaskbarButtonMatchesGroupExactId(buttons[i], group))
                            {
                                foundMap[group.Id] = buttons[i].Bounds;
                                claimedButtonIndices.Add(i);
                                break;
                            }
                        }
                    }

                    foreach (var group in groupsSnapshot)
                    {
                        if (foundMap.ContainsKey(group.Id)) continue;
                        for (int i = 0; i < buttons.Count; i++)
                        {
                            if (claimedButtonIndices.Contains(i)) continue;
                            if (WindowService.TaskbarButtonMatchesGroupName(buttons[i], group))
                            {
                                foundMap[group.Id] = buttons[i].Bounds;
                                claimedButtonIndices.Add(i);
                                break;
                            }
                        }
                    }

                    if (foundMap.Count > 0)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            foreach (var kvp in foundMap)
                            {
                                var g = _config.Groups.FirstOrDefault(x => x.Id.Equals(kvp.Key, StringComparison.OrdinalIgnoreCase));
                                if (g != null)
                                {
                                    SaveGroupAnchorRect(g, kvp.Value);
                                }
                            }
                        }));
                    }
                }
                catch
                {
                }
                finally
                {
                    _taskbarScanInFlight = false;
                }
            });
        }

        private void HoverTimer_Tick(object? sender, EventArgs e)
        {
            if (!_config.HoverToOpen || _popup == null) return;
            if (_studio != null && _studio.IsActive) return;
            if (_popup.IsReordering) return;

            NativeMethods.GetCursorPos(out var pt);

            // Fast numeric edge check avoids Win32 window queries when the pointer is away from the taskbar.
            if (!WindowService.IsPointNearTaskbarBand(pt))
            {
                _hoverCandidateGroupId = string.Empty;
                _hoverCandidateSince = DateTime.MinValue;
                _suppressHoverGroupId = string.Empty;
                return;
            }

            if (!WindowService.IsPointOnTaskbar(pt))
            {
                _hoverCandidateGroupId = string.Empty;
                _hoverCandidateSince = DateTime.MinValue;
                _suppressHoverGroupId = string.Empty;
                return;
            }

            var hoveredGroup = FindGroupAtTaskbarPoint(pt, out Rect hoveredRect);

            if (hoveredGroup == null)
            {
                _hoverCandidateGroupId = string.Empty;
                _hoverCandidateSince = DateTime.MinValue;
                _suppressHoverGroupId = string.Empty;

                if ((DateTime.UtcNow - _lastTaskbarScanAt).TotalMilliseconds > 5000)
                {
                    TriggerTaskbarRectsScan();
                }
                return;
            }

            if (_suppressHoverGroupId.Equals(hoveredGroup.Id, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_popup.IsShowingOrAnimating && _popup.CurrentGroupId.Equals(hoveredGroup.Id, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!_hoverCandidateGroupId.Equals(hoveredGroup.Id, StringComparison.OrdinalIgnoreCase))
            {
                _hoverCandidateGroupId = hoveredGroup.Id;
                _hoverCandidateSince = DateTime.UtcNow;
                return;
            }

            int delay = Math.Clamp(_config.HoverDelayMs, 80, 900);
            if ((DateTime.UtcNow - _hoverCandidateSince).TotalMilliseconds >= delay)
            {
                _hoverCandidateSince = DateTime.UtcNow;
                double centerX = hoveredRect.Left + (hoveredRect.Width / 2.0);
                _popup.ShowGroup(hoveredGroup, centerX, hoveredRect, openedByHover: true, autoCloseOnLeave: true, previewMode: PopupPreviewMode.None, animateTransitionIfOpen: true);
            }
        }

        private void OpenStudio(string? initialGroupId)
        {
            if (_studio != null && _studio.IsLoaded)
            {
                if (_studio.WindowState == WindowState.Minimized)
                {
                    _studio.WindowState = WindowState.Normal;
                }
                _studio.SelectGroup(initialGroupId);
                _studio.Activate();
                return;
            }

            _studio = new StudioWindow(
                _config,
                ExePath,
                OnConfigUpdated,
                EnsureGroupShortcutNow,
                (group, previewMode) =>
                {
                    Rect? rect = _groupTaskbarRects.TryGetValue(group.Id, out var r) ? r : null;
                    double? anchorX = rect.HasValue ? rect.Value.Left + (rect.Value.Width / 2.0) : group.SavedAnchorCenterX;
                    _popup?.ShowGroup(
                        group,
                        anchorX,
                        rect,
                        openedByHover: false,
                        autoCloseOnLeave: false,
                        forceCenterIfNoAnchor: true,
                        previewMode: previewMode,
                        animateTransitionIfOpen: true);
                },
                group =>
                {
                    Rect? rect = _groupTaskbarRects.TryGetValue(group.Id, out var r) ? r : null;
                    double? anchorX = rect.HasValue ? rect.Value.Left + (rect.Value.Width / 2.0) : group.SavedAnchorCenterX;
                    _popup?.UpdateColorOrTransparencyLive(group, anchorX, rect);
                },
                () => _popup?.HideAnimated(),
                () => _popup != null && _popup.IsShowingOrAnimating,
                GetShortcutPathForGroup,
                initialGroupId);

            _studio.Closed += (_, _) =>
            {
                _studio = null;
                IconForge.PruneCacheKeeping(_config.Groups.SelectMany(g => g.Apps));
                ScheduleMemoryTrim(400);
            };
            _studio.Show();
            _studio.Activate();
        }

        private Icon LoadEmbeddedKuboIcon()
        {
            try
            {
                var uri = new Uri("pack://application:,,,/Assets/kubo.ico", UriKind.Absolute);
                var sri = GetResourceStream(uri);
                if (sri != null)
                {
                    using var stream = sri.Stream;
                    return new Icon(stream);
                }
            }
            catch
            {
            }

            try
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                {
                    var extracted = Icon.ExtractAssociatedIcon(exePath);
                    if (extracted != null) return extracted;
                }
            }
            catch
            {
            }

            return SystemIcons.Application;
        }

        private void SetupTrayIcon()
        {
            _trayIcon = new TrayIconService(
                LoadEmbeddedKuboIcon(),
                "Kubo",
                () => Dispatcher.Invoke(() => OpenStudio(null)),
                () => Process.Start(new ProcessStartInfo { FileName = KuboConfig.ShortcutsDir, UseShellExecute = true }),
                gid => Dispatcher.Invoke(() =>
                {
                    NativeMethods.GetCursorPos(out var pt);
                    HandleGroupClick(gid, pt, isDirectHookClick: false);
                }),
                () => Dispatcher.Invoke(Shutdown),
                () =>
                {
                    _taskbarHider?.OnTaskbarRecreated();
                    TriggerTaskbarRectsScan();
                });

            _trayIcon.RebuildMenu(_config.Groups);
        }

        private async Task ListenPipeLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        Program.PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(ct);
                    // A client that connects and stays silent must not block the taskbar clicks behind it.
                    using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readTimeout.CancelAfter(2000);
                    using var reader = new StreamReader(server);
                    string? msg = await reader.ReadLineAsync(readTimeout.Token);
                    if (string.IsNullOrWhiteSpace(msg)) continue;

                    Dispatcher.Invoke(() =>
                    {
                        if (msg.Equals("EXIT", StringComparison.OrdinalIgnoreCase))
                        {
                            Shutdown();
                        }
                        else if (msg.StartsWith("GROUP:", StringComparison.OrdinalIgnoreCase))
                        {
                            string payload = msg.Substring(6);
                            string[] parts = payload.Split('|');
                            string gid = parts[0];

                            NativeMethods.POINT pt;
                            if (parts.Length >= 3 && int.TryParse(parts[1], out int px) && int.TryParse(parts[2], out int py))
                            {
                                pt = new NativeMethods.POINT { X = px, Y = py };
                            }
                            else
                            {
                                NativeMethods.GetCursorPos(out pt);
                            }

                            HandleGroupClick(gid, pt, isDirectHookClick: false);
                        }
                        else if (msg.Equals("STUDIO", StringComparison.OrdinalIgnoreCase))
                        {
                            OpenStudio(null);
                        }
                    });
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(150, ct); } catch { break; }
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _pipeCts.Cancel();
            _pipeCts.Dispose();

            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _hoverTimer?.Stop();
            _inputHooks?.Dispose();
            _taskbarHider?.Dispose();
            _trayIcon?.Dispose();

            base.OnExit(e);
        }
    }
}
