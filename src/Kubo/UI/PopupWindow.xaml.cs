using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kubo.Models;
using Kubo.Native;
using Kubo.Services;

namespace Kubo.UI
{
    public enum PopupPreviewMode
    {
        None,
        AutoLive,
        Manual
    }

    public partial class PopupWindow : Window
    {
        private const double SideShadowPadding = 18.0;
        private const double TopShadowPadding = 16.0;
        private const double BottomShadowPadding = 28.0;
        private const double TaskbarFloatingGap = 24.0;

        private static readonly CubicEase EaseIn = CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseIn });
        private static readonly CubicEase EaseOut = CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseOut });
        private static readonly CubicEase EaseInOut = CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseInOut });
        private static readonly BackEase OpenBackEase = CreateFrozenEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.40 });
        private static readonly BackEase TileBackEase = CreateFrozenEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 });
        private static readonly BackEase SettleBackEase = CreateFrozenEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 });
        private static readonly BackEase BadgeBackEase = CreateFrozenEase(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 });

        private static readonly SolidColorBrush LightForegroundBrush = CreateFrozenBrush(Color.FromRgb(18, 22, 34));
        private static readonly SolidColorBrush LightBadgeForegroundBrush = CreateFrozenBrush(Color.FromRgb(18, 20, 30));

        private readonly Action<string> _onOpenStudio;
        private readonly Action _onAppLaunched;
        private readonly Action _onHidden;
        private readonly Action<bool> _onVisibilityChanged;
        private readonly Func<bool> _isColorPickerActive;

        private GroupConfig? _currentGroup;
        private int _runningCount;
        private int _showSequence;
        private DateTime _lastShownAt = DateTime.MinValue;
        private DateTime _ignoreDeactivateUntil = DateTime.MinValue;
        private DateTime _lastClosedByDeactivationAt = DateTime.MinValue;
        private string _lastClosedGroupId = string.Empty;
        private bool _isHiding;
        private bool _openedByHover;
        private PopupPreviewMode _previewMode = PopupPreviewMode.None;
        private bool _autoCloseWhenCursorLeaves;
        private Rect _anchorButtonBounds = Rect.Empty;

        private readonly DispatcherTimer _cursorWatchTimer;
        private readonly DispatcherTimer _liveIdleTimer;
        private DateTime _cursorOutsideSince = DateTime.MinValue;
        private int _tooltipDismissTicks;

        private readonly List<(SolidColorBrush Bg, SolidColorBrush Border, Border Pill)> _activeTileThemeRefs = new();

        public string CurrentGroupId => _currentGroup?.Id ?? string.Empty;
        public bool IsShowingOrAnimating => IsVisible && !_isHiding;
        public PopupPreviewMode ActivePreviewMode => IsShowingOrAnimating ? _previewMode : PopupPreviewMode.None;

        public PopupWindow(
            Action<string> onOpenStudio,
            Action onAppLaunched,
            Action onHidden,
            Action<bool> onVisibilityChanged,
            Func<bool> isColorPickerActive)
        {
            _onOpenStudio = onOpenStudio;
            _onAppLaunched = onAppLaunched;
            _onHidden = onHidden;
            _onVisibilityChanged = onVisibilityChanged;
            _isColorPickerActive = isColorPickerActive;
            InitializeComponent();

            _cursorWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
            _cursorWatchTimer.Tick += CursorWatchTimer_Tick;

            _liveIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _liveIdleTimer.Tick += LiveIdleTimer_Tick;
        }

        private static T CreateFrozenEase<T>(T ease) where T : Freezable
        {
            ease.Freeze();
            return ease;
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void LiveIdleTimer_Tick(object? sender, EventArgs e)
        {
            if (_previewMode != PopupPreviewMode.AutoLive || !IsShowingOrAnimating)
            {
                _liveIdleTimer.Stop();
                return;
            }

            NativeMethods.GetCursorPos(out var pt);
            if (_isColorPickerActive() || IsPointInsideCard(pt))
            {
                return;
            }

            _liveIdleTimer.Stop();
            HideAnimated();
        }

        public void ResetLiveIdleTimer()
        {
            if (_previewMode != PopupPreviewMode.AutoLive)
            {
                _liveIdleTimer.Stop();
                return;
            }
            _liveIdleTimer.Stop();
            _liveIdleTimer.Interval = TimeSpan.FromSeconds(3);
            _liveIdleTimer.Start();
        }

        public bool IsPointInsideCard(NativeMethods.POINT pt)
        {
            if (!IsVisible) return false;
            var (dpiX, dpiY) = WindowService.GetMonitorDpiScaleAt(pt.X, pt.Y);
            var cardRect = new Rect(
                (Left + SideShadowPadding) * dpiX,
                (Top + TopShadowPadding) * dpiY,
                Math.Max(100, (Width - SideShadowPadding * 2) * dpiX),
                Math.Max(60, (Height - TopShadowPadding - BottomShadowPadding) * dpiY));
            cardRect.Inflate(6 * dpiX, 6 * dpiY);
            return cardRect.Contains(pt.X, pt.Y);
        }

        public bool WasJustClosedByDeactivation(string groupId, int withinMs = 280)
        {
            if (string.IsNullOrWhiteSpace(groupId)) return false;
            return _lastClosedGroupId.Equals(groupId, StringComparison.OrdinalIgnoreCase) &&
                   (DateTime.UtcNow - _lastClosedByDeactivationAt).TotalMilliseconds < withinMs;
        }

        public bool IsWithinHoverClickGracePeriod(int graceMs = 230)
        {
            return _openedByHover &&
                   IsShowingOrAnimating &&
                   (DateTime.UtcNow - _lastShownAt).TotalMilliseconds < graceMs;
        }

        public void MarkClickedFromHover()
        {
            _openedByHover = false;
            _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(200);
            _cursorOutsideSince = DateTime.MinValue;
            Activate();
        }

        public void UpdateColorOrTransparencyLive(
            GroupConfig group,
            double? fixedAnchorCenterX,
            Rect? anchorButtonBounds)
        {
            if (IsShowingOrAnimating && _currentGroup != null &&
                _currentGroup.Id.Equals(group.Id, StringComparison.OrdinalIgnoreCase))
            {
                _currentGroup = group;
                if (_previewMode == PopupPreviewMode.None)
                {
                    _previewMode = PopupPreviewMode.AutoLive;
                }
                ApplySurfaceColorsOnly(group);
                ResetLiveIdleTimer();
                return;
            }

            ShowGroup(
                group,
                fixedAnchorCenterX,
                anchorButtonBounds,
                openedByHover: false,
                autoCloseOnLeave: false,
                forceCenterIfNoAnchor: true,
                previewMode: PopupPreviewMode.AutoLive,
                animateTransitionIfOpen: false);
        }

        public async void ShowGroup(
            GroupConfig group,
            double? fixedAnchorCenterX,
            Rect? anchorButtonBounds = null,
            bool openedByHover = false,
            bool autoCloseOnLeave = true,
            bool forceCenterIfNoAnchor = false,
            PopupPreviewMode previewMode = PopupPreviewMode.None,
            bool animateTransitionIfOpen = true)
        {
            try
            {
                int seq = ++_showSequence;

                if (previewMode == PopupPreviewMode.AutoLive && _previewMode == PopupPreviewMode.Manual && IsShowingOrAnimating)
                {
                    previewMode = PopupPreviewMode.Manual;
                }

                if (animateTransitionIfOpen && IsVisible && !_isHiding)
                {
                    _cursorWatchTimer.Stop();
                    _liveIdleTimer.Stop();
                    _isHiding = true;

                    var closeDur = TimeSpan.FromMilliseconds(120);
                    CardContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(CardContainer.Opacity, 0, closeDur) { EasingFunction = EaseIn });
                    CardTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(CardTranslate.Y, 16, closeDur) { EasingFunction = EaseIn });
                    CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(CardScale.ScaleX, 0.94, closeDur) { EasingFunction = EaseIn });
                    CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(CardScale.ScaleY, 0.94, closeDur) { EasingFunction = EaseIn });

                    await Task.Delay(130);
                    if (seq != _showSequence) return;
                    Hide();
                }

                if (seq != _showSequence) return;

                _currentGroup = group;
                _isHiding = false;
                _openedByHover = openedByHover;
                _previewMode = previewMode;
                bool isAnyPreview = previewMode != PopupPreviewMode.None;
                _autoCloseWhenCursorLeaves = autoCloseOnLeave && !isAnyPreview;
                _anchorButtonBounds = anchorButtonBounds ?? Rect.Empty;
                _cursorOutsideSince = DateTime.MinValue;
                _tooltipDismissTicks = 0;
                _lastShownAt = DateTime.UtcNow;

                ConfigureScrollerForLayout(group, fixedAnchorCenterX);

                CardContainer.BeginAnimation(OpacityProperty, null);
                CardTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

                CardContainer.Opacity = 0;
                CardTranslate.Y = 22;
                CardScale.ScaleX = 0.94;
                CardScale.ScaleY = 0.94;

                ApplyVisualThemeAndContent(group, animateTiles: true);
                AppsScroller.ScrollToHome();

                // Reset previous window bounds before measuring so switching Vertical <-> Row never carries stale dimensions.
                MeasureAndApplyWindowBounds(out double exactW, out double exactH);
                PositionAboveTaskbar(group, fixedAnchorCenterX, exactW, exactH, forceCenterIfNoAnchor);

                ShowActivated = !openedByHover && !isAnyPreview;
                if (!IsVisible)
                {
                    Show();
                }

                UpdateLayout();
                MeasureAndApplyWindowBounds(out exactW, out exactH);
                PositionAboveTaskbar(group, fixedAnchorCenterX, exactW, exactH, forceCenterIfNoAnchor);
                AppsHost.InvalidateVisual();

                if (!_anchorButtonBounds.IsEmpty && !isAnyPreview)
                {
                    WindowService.DismissTaskbarTooltipNear(_anchorButtonBounds);
                }

                var durOpen = TimeSpan.FromMilliseconds(245);
                CardTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(22, 0, durOpen) { EasingFunction = OpenBackEase });
                CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, durOpen) { EasingFunction = EaseOut });
                CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, durOpen) { EasingFunction = EaseOut });
                CardContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseOut });

                _onVisibilityChanged(true);

                if (!openedByHover && !isAnyPreview)
                {
                    Activate();
                }

                if (previewMode == PopupPreviewMode.AutoLive)
                {
                    _cursorWatchTimer.Stop();
                    ResetLiveIdleTimer();
                }
                else if (previewMode == PopupPreviewMode.Manual)
                {
                    _liveIdleTimer.Stop();
                    _cursorWatchTimer.Stop();
                }
                else if (openedByHover || _autoCloseWhenCursorLeaves)
                {
                    _liveIdleTimer.Stop();
                    _cursorWatchTimer.Start();
                }
                else
                {
                    _liveIdleTimer.Stop();
                    _cursorWatchTimer.Stop();
                }
            }
            catch (Exception ex)
            {
                KuboConfig.LogError("PopupWindow.ShowGroup", ex);
            }
        }

        private void ConfigureScrollerForLayout(GroupConfig group, double? fixedAnchorCenterX)
        {
            NativeMethods.GetCursorPos(out var cursorPt);
            int refX = fixedAnchorCenterX.HasValue
                ? (int)Math.Round(fixedAnchorCenterX.Value)
                : (group.SavedAnchorCenterX.HasValue ? (int)Math.Round(group.SavedAnchorCenterX.Value) : cursorPt.X);
            int refY = group.SavedAnchorTop.HasValue
                ? (int)Math.Round(group.SavedAnchorTop.Value)
                : cursorPt.Y;

            WindowService.GetMonitorBoundsAt(refX, refY, out _, out var workArea);
            var (dpiX, dpiY) = WindowService.GetMonitorDpiScaleAt(refX, refY);
            double waW = workArea.Width / Math.Max(1.0, dpiX);
            double waH = workArea.Height / Math.Max(1.0, dpiY);

            AppsScroller.MaxWidth = Math.Max(320, Math.Floor(waW * 0.84));
            AppsScroller.MaxHeight = Math.Max(220, Math.Floor(waH * 0.68));

            bool isRow = group.Layout.Equals("Row", StringComparison.OrdinalIgnoreCase);
            AppsScroller.HorizontalScrollBarVisibility = isRow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            AppsScroller.VerticalScrollBarVisibility = isRow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        }

        private void MeasureAndApplyWindowBounds(out double exactW, out double exactH)
        {
            Width = double.NaN;
            Height = double.NaN;

            AppsHost.ApplyTemplate();
            AppsScroller.InvalidateMeasure();
            RootGrid.InvalidateMeasure();
            RootGrid.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size desired = RootGrid.DesiredSize;

            exactW = Math.Ceiling(Math.Max(284, desired.Width));
            exactH = Math.Ceiling(Math.Max(130, desired.Height));

            Width = exactW;
            Height = exactH;
        }

        private void ApplySurfaceColorsOnly(GroupConfig group)
        {
            string resolvedMode = group.GlassMode;
            if (resolvedMode.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                resolvedMode = WindowService.IsSystemLightTheme() ? "GlassLight" : "SlateGrey";
            }

            bool isLightGlass = resolvedMode.Equals("GlassLight", StringComparison.OrdinalIgnoreCase);
            bool isSlateGrey = resolvedMode.Equals("SlateGrey", StringComparison.OrdinalIgnoreCase);

            int transparency = Math.Clamp(group.Transparency, 0, 92);
            byte alpha = (byte)Math.Clamp((100 - transparency) * 255 / 100, 18, 250);

            Color baseRgb = isLightGlass
                ? Color.FromRgb(244, 247, 255)
                : (isSlateGrey ? Color.FromRgb(34, 38, 48) : Color.FromRgb(14, 16, 24));

            Color accent = ParseMediaColor(group.AccentColor);
            var accentBrush = CreateFrozenBrush(accent);
            RootCard.Background = CreateFrozenBrush(Color.FromArgb(alpha, baseRgb.R, baseRgb.G, baseRgb.B));
            RootCard.BorderBrush = CreateFrozenBrush(Color.FromArgb(145, accent.R, accent.G, accent.B));
            RunningBadge.Background = CreateFrozenBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));
            GroupTitleText.Text = group.Name;

            foreach (var tileRef in _activeTileThemeRefs)
            {
                tileRef.Bg.Color = Color.FromArgb(62, accent.R, accent.G, accent.B);
                tileRef.Border.Color = Color.FromArgb(175, accent.R, accent.G, accent.B);
                tileRef.Pill.Background = accentBrush;
            }
        }

        private void ApplyVisualThemeAndContent(GroupConfig group, bool animateTiles)
        {
            _activeTileThemeRefs.Clear();

            string resolvedMode = group.GlassMode;
            if (resolvedMode.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                resolvedMode = WindowService.IsSystemLightTheme() ? "GlassLight" : "SlateGrey";
            }

            bool isLightGlass = resolvedMode.Equals("GlassLight", StringComparison.OrdinalIgnoreCase);
            bool isSlateGrey = resolvedMode.Equals("SlateGrey", StringComparison.OrdinalIgnoreCase);

            Brush fgBrush = isLightGlass ? LightForegroundBrush : Brushes.White;

            GroupTitleText.Text = group.Name;
            GroupTitleText.Foreground = fgBrush;
            OpenAllBtn.Foreground = fgBrush;
            StudioBtn.Foreground = fgBrush;

            int transparency = Math.Clamp(group.Transparency, 0, 92);
            byte alpha = (byte)Math.Clamp((100 - transparency) * 255 / 100, 18, 250);

            Color baseRgb = isLightGlass
                ? Color.FromRgb(244, 247, 255)
                : (isSlateGrey ? Color.FromRgb(34, 38, 48) : Color.FromRgb(14, 16, 24));

            Color accent = ParseMediaColor(group.AccentColor);
            RootCard.Background = CreateFrozenBrush(Color.FromArgb(alpha, baseRgb.R, baseRgb.G, baseRgb.B));
            RootCard.BorderBrush = CreateFrozenBrush(Color.FromArgb(145, accent.R, accent.G, accent.B));
            GlassSheen.Visibility = isLightGlass ? Visibility.Collapsed : Visibility.Visible;

            RunningBadge.Background = CreateFrozenBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));
            RunningBadgeText.Foreground = isLightGlass ? LightBadgeForegroundBrush : Brushes.White;

            var openWindows = WindowService.GetOpenWindows();
            _runningCount = BuildAppTiles(group, openWindows, accent, isLightGlass, animateTiles);

            RunningBadge.BeginAnimation(OpacityProperty, null);
            BadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            BadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            RunningBadge.Opacity = 1;
            BadgeScale.ScaleX = 1;
            BadgeScale.ScaleY = 1;

            if (_runningCount > 0)
            {
                RunningBadgeText.Text = _runningCount == 1 ? "1 abierta" : $"{_runningCount} abiertas";
                RunningBadge.Visibility = Visibility.Visible;
            }
            else
            {
                RunningBadge.Visibility = Visibility.Collapsed;
            }
        }

        private void AnimateBadgeAfterClose()
        {
            _runningCount = Math.Max(0, _runningCount - 1);

            if (_runningCount > 0)
            {
                RunningBadgeText.Text = _runningCount == 1 ? "1 abierta" : $"{_runningCount} abiertas";
                var pop = new DoubleAnimation(1.16, 1.0, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = BadgeBackEase
                };
                BadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                BadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
            else
            {
                var dur = TimeSpan.FromMilliseconds(200);
                var shrink = new DoubleAnimation(1.0, 0.7, dur) { EasingFunction = EaseIn };
                var fade = new DoubleAnimation(1.0, 0.0, dur) { EasingFunction = EaseIn };
                fade.Completed += (_, _) =>
                {
                    if (_runningCount == 0)
                    {
                        RunningBadge.Visibility = Visibility.Collapsed;
                    }
                };
                BadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
                BadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
                RunningBadge.BeginAnimation(OpacityProperty, fade);
            }
        }

        private void CursorWatchTimer_Tick(object? sender, EventArgs e)
        {
            if (_isHiding || !IsVisible || _previewMode != PopupPreviewMode.None)
            {
                _cursorWatchTimer.Stop();
                return;
            }

            if (!_anchorButtonBounds.IsEmpty && _tooltipDismissTicks < 22)
            {
                _tooltipDismissTicks++;
                if (_tooltipDismissTicks % 3 == 0)
                {
                    WindowService.DismissTaskbarTooltipNear(_anchorButtonBounds);
                }
            }

            if (!_openedByHover && !_autoCloseWhenCursorLeaves)
            {
                return;
            }

            if ((DateTime.UtcNow - _lastShownAt).TotalMilliseconds < 260)
            {
                return;
            }

            NativeMethods.GetCursorPos(out var pt);
            var (dpiX, dpiY) = WindowService.GetMonitorDpiScaleAt(pt.X, pt.Y);

            var cardScreenRect = new Rect(
                (Left + SideShadowPadding) * dpiX,
                (Top + TopShadowPadding) * dpiY,
                Math.Max(100, (Width - SideShadowPadding * 2) * dpiX),
                Math.Max(60, (Height - TopShadowPadding - BottomShadowPadding) * dpiY));

            double cardMargin = _openedByHover ? 20.0 : 88.0;
            double iconMargin = _openedByHover ? 14.0 : 64.0;

            var safeCard = cardScreenRect;
            safeCard.Inflate(cardMargin * dpiX, cardMargin * dpiY);

            bool insidePopup = safeCard.Contains(pt.X, pt.Y);
            bool insideIcon = false;
            bool insideBridge = false;

            if (!_anchorButtonBounds.IsEmpty)
            {
                var safeIcon = _anchorButtonBounds;
                safeIcon.Inflate(iconMargin * dpiX, iconMargin * dpiY);
                insideIcon = safeIcon.Contains(pt.X, pt.Y);

                double bridgeLeft = Math.Min(safeCard.Left, safeIcon.Left);
                double bridgeRight = Math.Max(safeCard.Right, safeIcon.Right);
                double bridgeTop = cardScreenRect.Bottom - 10;
                double bridgeBottom = _anchorButtonBounds.Top + 14;
                if (bridgeBottom > bridgeTop)
                {
                    var bridge = new Rect(bridgeLeft, bridgeTop, bridgeRight - bridgeLeft, bridgeBottom - bridgeTop);
                    insideBridge = bridge.Contains(pt.X, pt.Y);
                }
            }

            if (insidePopup || insideIcon || insideBridge)
            {
                _cursorOutsideSince = DateTime.MinValue;
            }
            else
            {
                if (_cursorOutsideSince == DateTime.MinValue)
                {
                    _cursorOutsideSince = DateTime.UtcNow;
                }
                else if ((DateTime.UtcNow - _cursorOutsideSince).TotalMilliseconds >= 220)
                {
                    _cursorWatchTimer.Stop();
                    HideAnimated();
                }
            }
        }

        private int BuildAppTiles(GroupConfig group, List<RunningWindowInfo> openWindows, Color accent, bool isLightGlass, bool animateTiles)
        {
            if (group.Apps.Count == 0)
            {
                AppsHost.Content = new TextBlock
                {
                    Text = "Carpeta vacía",
                    Foreground = isLightGlass ? Brushes.DimGray : Brushes.LightGray,
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 12,
                    Margin = new Thickness(6, 12, 6, 12)
                };
                return 0;
            }

            bool isVertical = group.Layout.Equals("Vertical", StringComparison.OrdinalIgnoreCase);
            Panel container;
            if (isVertical)
            {
                container = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top
                };
            }
            else if (group.Layout.Equals("Grid", StringComparison.OrdinalIgnoreCase))
            {
                int cols = group.Apps.Count switch
                {
                    <= 2 => Math.Max(1, group.Apps.Count),
                    4 => 2,
                    <= 6 => 3,
                    _ => 4
                };
                container = new UniformGrid
                {
                    Columns = cols,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top
                };
            }
            else
            {
                container = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top
                };
            }

            var accentBrush = CreateFrozenBrush(accent);
            int runningCount = 0;

            for (int i = 0; i < group.Apps.Count; i++)
            {
                var app = group.Apps[i];
                var runningWin = WindowService.FindRunningWindow(app, openWindows);
                if (runningWin != null) runningCount++;

                var tile = CreateAppTile(app, runningWin, accent, accentBrush, group.ShowLabels, isLightGlass, isVertical, i, animateTiles);
                container.Children.Add(tile);
            }

            AppsHost.Content = container;
            return runningCount;
        }

        private UIElement CreateAppTile(
            AppEntry app,
            RunningWindowInfo? runningWin,
            Color accent,
            SolidColorBrush accentBrush,
            bool showLabel,
            bool isLightGlass,
            bool isVertical,
            int index,
            bool animateTile)
        {
            RunningWindowInfo? activeWin = runningWin;
            bool isRunning = activeWin != null;

            Color idleTint = isLightGlass ? Colors.Black : Colors.White;
            Color idleBgColor = Color.FromArgb(14, idleTint.R, idleTint.G, idleTint.B);
            Color idleHoverColor = Color.FromArgb(38, idleTint.R, idleTint.G, idleTint.B);
            Color idleBorderColor = Color.FromArgb(18, idleTint.R, idleTint.G, idleTint.B);

            Color activeBgColor = Color.FromArgb(62, accent.R, accent.G, accent.B);
            Color activeHoverColor = Color.FromArgb(100, accent.R, accent.G, accent.B);
            Color activeBorderColor = Color.FromArgb(175, accent.R, accent.G, accent.B);

            var bgBrush = new SolidColorBrush(isRunning ? activeBgColor : idleBgColor);
            var borderBrush = new SolidColorBrush(isRunning ? activeBorderColor : idleBorderColor);

            var wrapper = new Grid
            {
                Width = isVertical ? (showLabel ? 228 : 68) : 92,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = isVertical ? new Thickness(2, 3, 2, 3) : new Thickness(4),
                ClipToBounds = false,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };

            var translate = new TranslateTransform(0, animateTile ? 14 : 0);
            var scale = new ScaleTransform(1, 1);
            var tg = new TransformGroup();
            tg.Children.Add(scale);
            tg.Children.Add(translate);
            wrapper.RenderTransform = tg;
            wrapper.Opacity = animateTile ? 0 : 1;

            var tileBorder = new Border
            {
                Padding = isVertical ? new Thickness(10, 8, 10, 8) : new Thickness(6, 11, 6, 8),
                CornerRadius = new CornerRadius(12),
                Background = bgBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = false
            };

            Border pill;

            if (isVertical && showLabel)
            {
                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                pill = new Border
                {
                    Width = 3.5,
                    Height = isRunning ? 20 : 0,
                    CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = isRunning ? 1 : 0,
                    Background = accentBrush,
                    SnapsToDevicePixels = false
                };
                Grid.SetColumn(pill, 0);
                rowGrid.Children.Add(pill);

                var img = new Image
                {
                    Source = IconForge.GetWpfAppIcon(app),
                    Width = 28,
                    Height = 28,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    UseLayoutRounding = true
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Fant);
                Grid.SetColumn(img, 1);
                rowGrid.Children.Add(img);

                var nameTxt = new TextBlock
                {
                    Text = app.Name,
                    Foreground = isLightGlass ? LightForegroundBrush : Brushes.White,
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 26, 0)
                };
                Grid.SetColumn(nameTxt, 2);
                rowGrid.Children.Add(nameTxt);

                tileBorder.Child = rowGrid;
            }
            else
            {
                var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

                var img = new Image
                {
                    Source = IconForge.GetWpfAppIcon(app),
                    Width = 36,
                    Height = 36,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    UseLayoutRounding = true
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Fant);
                stack.Children.Add(img);

                if (showLabel)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = app.Name,
                        Foreground = isLightGlass ? LightForegroundBrush : Brushes.White,
                        FontFamily = new FontFamily("Segoe UI"),
                        FontSize = 11,
                        Margin = new Thickness(0, 6, 0, 0),
                        MaxWidth = 76,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        HorizontalAlignment = HorizontalAlignment.Center
                    });
                }

                pill = new Border
                {
                    Width = isRunning ? 22 : 0,
                    Height = 3.5,
                    CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(0, 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Opacity = isRunning ? 1 : 0,
                    Background = accentBrush,
                    SnapsToDevicePixels = false
                };
                stack.Children.Add(pill);
                tileBorder.Child = stack;
            }

            if (isRunning)
            {
                _activeTileThemeRefs.Add((bgBrush, borderBrush, pill));
            }

            wrapper.Children.Add(tileBorder);

            Button? closeBtn = null;
            ScaleTransform? closeBtnScale = null;
            if (isRunning && activeWin != null && !WindowService.IsWebEntry(app))
            {
                closeBtnScale = new ScaleTransform(1, 1);
                closeBtn = new Button
                {
                    Style = (Style)FindResource("ModernCloseTileBtn"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = (isVertical && showLabel) ? VerticalAlignment.Center : VerticalAlignment.Top,
                    Margin = (isVertical && showLabel) ? new Thickness(0, 0, 8, 0) : new Thickness(0, -4, -4, 0),
                    Opacity = 0,
                    IsHitTestVisible = false,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = closeBtnScale,
                    ToolTip = $"Cerrar {app.Name}"
                };

                closeBtn.Click += async (_, e) =>
                {
                    try
                    {
                        e.Handled = true;
                        if (activeWin == null) return;

                        var winToClose = activeWin;
                        activeWin = null;
                        isRunning = false;

                        _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(1100);
                        _openedByHover = false;
                        _cursorOutsideSince = DateTime.MinValue;

                        WindowService.CloseWindow(winToClose.Handle);

                        closeBtn.IsHitTestVisible = false;
                        closeBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(closeBtn.Opacity, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseIn });
                        closeBtnScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseIn });
                        closeBtnScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseIn });

                        if (isVertical && showLabel)
                        {
                            pill.BeginAnimation(HeightProperty, new DoubleAnimation(pill.ActualHeight > 0 ? pill.ActualHeight : 20, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = EaseInOut });
                        }
                        else
                        {
                            pill.BeginAnimation(WidthProperty, new DoubleAnimation(pill.ActualWidth > 0 ? pill.ActualWidth : 22, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = EaseInOut });
                        }
                        pill.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = EaseIn });

                        bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(idleHoverColor, TimeSpan.FromMilliseconds(280)) { EasingFunction = EaseInOut });
                        borderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(idleBorderColor, TimeSpan.FromMilliseconds(280)) { EasingFunction = EaseInOut });

                        var settleAnim = new DoubleAnimationUsingKeyFrames();
                        settleAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95)), EaseOut));
                        settleAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.02, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(210)), SettleBackEase));
                        settleAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280)), EaseOut));
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty, settleAnim);
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty, settleAnim);

                        AnimateBadgeAfterClose();

                        await Task.Delay(240);
                        if (IsShowingOrAnimating && !IsActive && _previewMode == PopupPreviewMode.None && DateTime.UtcNow < _ignoreDeactivateUntil)
                        {
                            Activate();
                        }
                    }
                    catch (Exception ex)
                    {
                        KuboConfig.LogError("PopupWindow.CloseTile", ex);
                    }
                };
                wrapper.Children.Add(closeBtn);
            }

            wrapper.MouseEnter += (_, _) =>
            {
                Color targetBg = isRunning ? activeHoverColor : idleHoverColor;
                bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetBg, TimeSpan.FromMilliseconds(120)));
                double hoverScale = (isVertical && showLabel) ? 1.02 : 1.05;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hoverScale, TimeSpan.FromMilliseconds(120)));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hoverScale, TimeSpan.FromMilliseconds(120)));
                if (closeBtn != null && isRunning)
                {
                    closeBtn.IsHitTestVisible = true;
                    closeBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
                    closeBtnScale?.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
                    closeBtnScale?.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
                }
            };

            wrapper.MouseLeave += (_, _) =>
            {
                Color targetBg = isRunning ? activeBgColor : idleBgColor;
                bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetBg, TimeSpan.FromMilliseconds(130)));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
                if (closeBtn != null && isRunning)
                {
                    closeBtn.IsHitTestVisible = false;
                    closeBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(110)));
                }
            };

            tileBorder.MouseLeftButtonUp += (_, _) =>
            {
                if (activeWin != null && NativeMethods.IsWindow(activeWin.Handle))
                {
                    WindowService.FocusOrToggleWindow(activeWin.Handle);
                    HideAnimated();
                    return;
                }

                HideAnimated();
                Task.Run(() =>
                {
                    if (!WindowService.LaunchAppEntry(app, out string? errorReason) && !string.IsNullOrWhiteSpace(errorReason))
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            ModernDialog.ShowConfirm(
                                null,
                                "Programa no disponible",
                                errorReason,
                                primaryText: "Aceptar",
                                secondaryText: null,
                                subtitle: app.Name,
                                iconKind: DialogIconKind.Warning,
                                accentHex: "#F59E0B");
                        }));
                    }
                    else
                    {
                        _onAppLaunched();
                    }
                });
            };

            if (animateTile)
            {
                TimeSpan delay = TimeSpan.FromMilliseconds(18 + Math.Min(index, 12) * 20);
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
                {
                    From = 14,
                    To = 0,
                    BeginTime = delay,
                    Duration = TimeSpan.FromMilliseconds(220),
                    EasingFunction = TileBackEase
                });
                wrapper.BeginAnimation(OpacityProperty, new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    BeginTime = delay,
                    Duration = TimeSpan.FromMilliseconds(150)
                });
            }

            return wrapper;
        }

        private void PositionAboveTaskbar(GroupConfig group, double? fixedAnchorCenterX, double exactW, double exactH, bool forceCenterIfNoAnchor)
        {
            NativeMethods.GetCursorPos(out var cursorPt);

            int refX = fixedAnchorCenterX.HasValue
                ? (int)Math.Round(fixedAnchorCenterX.Value)
                : (group.SavedAnchorCenterX.HasValue ? (int)Math.Round(group.SavedAnchorCenterX.Value) : cursorPt.X);
            int refY = group.SavedAnchorTop.HasValue
                ? (int)Math.Round(group.SavedAnchorTop.Value)
                : cursorPt.Y;

            WindowService.GetMonitorBoundsAt(refX, refY, out _, out var workArea);
            var (dpiX, dpiY) = WindowService.GetMonitorDpiScaleAt(refX, refY);
            if (dpiX <= 0.1 || dpiY <= 0.1)
            {
                var dpiInfo = VisualTreeHelper.GetDpi(this);
                dpiX = dpiInfo.DpiScaleX;
                dpiY = dpiInfo.DpiScaleY;
            }

            double waLeft = workArea.Left / dpiX;
            double waTop = workArea.Top / dpiY;
            double waRight = workArea.Right / dpiX;
            double waBottom = workArea.Bottom / dpiY;

            if (!_anchorButtonBounds.IsEmpty)
            {
                double iconTopDip = _anchorButtonBounds.Top / dpiY;
                if (iconTopDip > 100 && iconTopDip < waBottom)
                {
                    waBottom = iconTopDip;
                }
            }

            double centerX;
            if (group.PositionMode.Equals("CenterScreen", StringComparison.OrdinalIgnoreCase))
            {
                centerX = waLeft + ((waRight - waLeft) / 2.0);
            }
            else if (fixedAnchorCenterX.HasValue)
            {
                centerX = fixedAnchorCenterX.Value / dpiX;
            }
            else if (group.SavedAnchorCenterX.HasValue)
            {
                centerX = group.SavedAnchorCenterX.Value / dpiX;
            }
            else if (forceCenterIfNoAnchor)
            {
                centerX = waLeft + ((waRight - waLeft) / 2.0);
            }
            else
            {
                centerX = cursorPt.X / dpiX;
            }

            double left = centerX - (exactW / 2.0);
            if (left < waLeft - SideShadowPadding + 10) left = waLeft - SideShadowPadding + 10;
            if (left + exactW > waRight + SideShadowPadding - 10) left = waRight + SideShadowPadding - exactW - 10;

            double top = waBottom - exactH + BottomShadowPadding - TaskbarFloatingGap;
            if (top < waTop - TopShadowPadding + 8) top = waTop - TopShadowPadding + 8;

            Left = Math.Round(left);
            Top = Math.Round(top);
        }

        public void HideAnimated(bool fromDeactivation = false)
        {
            if (_isHiding || !IsVisible) return;
            int hideSeq = ++_showSequence;
            _isHiding = true;
            _openedByHover = false;
            _previewMode = PopupPreviewMode.None;
            _cursorWatchTimer.Stop();
            _liveIdleTimer.Stop();

            if (fromDeactivation && _currentGroup != null)
            {
                _lastClosedGroupId = _currentGroup.Id;
                _lastClosedByDeactivationAt = DateTime.UtcNow;
            }

            _onVisibilityChanged(false);

            var durClose = TimeSpan.FromMilliseconds(165);
            var slideDown = new DoubleAnimation(CardTranslate.Y, 18, durClose) { EasingFunction = EaseIn };
            var scaleXDown = new DoubleAnimation(CardScale.ScaleX, 0.94, durClose) { EasingFunction = EaseIn };
            var scaleYDown = new DoubleAnimation(CardScale.ScaleY, 0.94, durClose) { EasingFunction = EaseIn };
            var fadeOut = new DoubleAnimation(CardContainer.Opacity, 0, TimeSpan.FromMilliseconds(155)) { EasingFunction = EaseIn };

            fadeOut.Completed += (_, _) =>
            {
                // Guard with hideSeq so a superseded close animation can never hide a newly opened popup.
                if (_isHiding && hideSeq == _showSequence)
                {
                    Hide();
                    _onHidden();
                }
            };

            CardTranslate.BeginAnimation(TranslateTransform.YProperty, slideDown);
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXDown);
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYDown);
            CardContainer.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            if (_previewMode != PopupPreviewMode.None) return;
            if (DateTime.UtcNow < _ignoreDeactivateUntil) return;
            if ((DateTime.UtcNow - _lastShownAt).TotalMilliseconds < 150) return;
            HideAnimated(fromDeactivation: true);
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) HideAnimated();
        }

        private void OpenAllBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentGroup == null) return;
            var apps = new List<AppEntry>(_currentGroup.Apps);
            var openWindows = WindowService.GetOpenWindows();
            Task.Run(() =>
            {
                foreach (var app in apps)
                {
                    if (WindowService.FindRunningWindow(app, openWindows) == null)
                    {
                        WindowService.LaunchAppEntry(app, out _);
                    }
                }
            });
            _onAppLaunched();
            HideAnimated();
        }

        private void StudioBtn_Click(object sender, RoutedEventArgs e)
        {
            string id = _currentGroup?.Id ?? string.Empty;
            HideAnimated();
            _onOpenStudio(id);
        }

        private static Color ParseMediaColor(string hex)
        {
            try
            {
                return (Color)ColorConverter.ConvertFromString(hex);
            }
            catch
            {
                return Color.FromRgb(139, 92, 246);
            }
        }
    }
}
