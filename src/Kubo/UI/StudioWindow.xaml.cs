using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kubo.Models;
using Kubo.Native;
using Kubo.Services;
using Microsoft.Win32;

namespace Kubo.UI
{
    public partial class StudioWindow : Window
    {
        private readonly KuboConfig _config;
        private readonly Action<GroupConfig?, bool, bool> _onConfigUpdated;
        private readonly Action<GroupConfig> _onEnsureGroupShortcut;
        private readonly Action<GroupConfig, PopupPreviewMode> _onPreviewAnimated;
        private readonly Action<GroupConfig> _onLiveColorOrTransparency;
        private readonly Action _onHidePreview;
        private readonly Func<bool> _isPreviewVisible;
        private readonly Func<GroupConfig, string> _getShortcutPath;
        private readonly string _exePath;

        private readonly DispatcherTimer _saveDebounceTimer;
        private readonly HashSet<string> _dirtyIconGroupIds = new(StringComparer.OrdinalIgnoreCase);
        private GroupConfig? _selectedGroup;
        private ColorPickerWindow? _activeColorPicker;
        private DateTime _lastColorPickerClosedAt = DateTime.MinValue;
        private bool _isLoadingUi;
        private bool _hasPendingDebouncedSave;

        private readonly List<(string Hex, Border OuterRing)> _swatchRefs = new();

        private static readonly string[] SwatchColors =
        {
            "#8B5CF6", "#3B82F6", "#06B6D4", "#10B981", "#EC4899", "#F97316"
        };

        public bool IsColorPickerOpen => _activeColorPicker != null && _activeColorPicker.IsVisible;
        public IntPtr WindowHandle => new WindowInteropHelper(this).Handle;

        public StudioWindow(
            KuboConfig config,
            string exePath,
            Action<GroupConfig?, bool, bool> onConfigUpdated,
            Action<GroupConfig> onEnsureGroupShortcut,
            Action<GroupConfig, PopupPreviewMode> onPreviewAnimated,
            Action<GroupConfig> onLiveColorOrTransparency,
            Action onHidePreview,
            Func<bool> isPreviewVisible,
            Func<GroupConfig, string> getShortcutPath,
            string? initialGroupId = null)
        {
            _config = config;
            _exePath = exePath;
            _onConfigUpdated = onConfigUpdated;
            _onEnsureGroupShortcut = onEnsureGroupShortcut;
            _onPreviewAnimated = onPreviewAnimated;
            _onLiveColorOrTransparency = onLiveColorOrTransparency;
            _onHidePreview = onHidePreview;
            _isPreviewVisible = isPreviewVisible;
            _getShortcutPath = getShortcutPath;

            InitializeComponent();

            _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
            _saveDebounceTimer.Tick += (_, _) => FlushDebouncedSave();

            SourceInitialized += (_, _) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                WindowService.ApplyDarkTitleBar(hwnd);
            };
            Closed += (_, _) =>
            {
                CancelColorPickerIfOpen();
                FlushDebouncedSave();
                ApplyPendingIconChanges();
                _onHidePreview();
            };

            BuildColorSwatches();
            _isLoadingUi = true;
            HoverCheck.IsChecked = _config.HoverToOpen;
            AutoCloseCheck.IsChecked = _config.AutoCloseOnLeave;
            ShowLabelsCheck.IsChecked = _config.ShowLabels;
            AltTabCheck.IsChecked = _config.KeepVisibleInAltTab;
            StartupCheck.IsChecked = WindowService.IsStartupEnabled();
            _isLoadingUi = false;

            RefreshGroupsList(initialGroupId);
            UpdatePreviewButtonVisual(_isPreviewVisible());
        }

        private void ScheduleDebouncedSave()
        {
            _hasPendingDebouncedSave = true;
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }

        private void FlushDebouncedSave()
        {
            _saveDebounceTimer.Stop();
            if (!_hasPendingDebouncedSave) return;
            _hasPendingDebouncedSave = false;
            _config.Save();
            _onConfigUpdated(null, false, false);
        }

        // Accent color edits only redraw the taskbar icon here, not on every live preview step.
        private bool ApplyPendingIconChanges()
        {
            var pending = _config.Groups.FindAll(g => _dirtyIconGroupIds.Contains(g.Id));
            _dirtyIconGroupIds.Clear();
            if (pending.Count == 0) return false;

            pending.ForEach(g => g.IconVersion++);
            _config.Save();
            pending.ForEach(g => _onConfigUpdated(g, true, true));
            return true;
        }

        private void MarkSelectedIconDirtyAndSync(bool notifyShell)
        {
            if (_selectedGroup == null) return;
            _selectedGroup.IconVersion++;
            _dirtyIconGroupIds.Remove(_selectedGroup.Id);
            _config.Save();
            _onConfigUpdated(_selectedGroup, true, notifyShell);
        }

        public bool IsPointInsideColorPicker(NativeMethods.POINT pt)
        {
            return IsColorPickerOpen && _activeColorPicker != null && _activeColorPicker.IsPointInsideCard(pt);
        }

        public void CancelColorPickerIfOpen()
        {
            if (_activeColorPicker != null && _activeColorPicker.IsVisible)
            {
                var picker = _activeColorPicker;
                _activeColorPicker = null;
                _lastColorPickerClosedAt = DateTime.UtcNow;
                picker.CancelAndClose();
            }
        }

        public void UpdatePreviewButtonVisual(bool isOpen)
        {
            if (isOpen)
            {
                PreviewBtnText.Text = "Cerrar vista";
                PreviewBtnDot.Fill = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                PreviewBtn.Background = new SolidColorBrush(Color.FromRgb(42, 32, 76));
                PreviewBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(124, 58, 237));
                PreviewBtn.Foreground = Brushes.White;
            }
            else
            {
                PreviewBtnText.Text = "Probar";
                PreviewBtnDot.Fill = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                PreviewBtn.Background = new SolidColorBrush(Color.FromRgb(27, 31, 46));
                PreviewBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(42, 49, 71));
                PreviewBtn.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));
            }
        }

        public bool ShouldIgnoreGlobalOutsideClick(NativeMethods.POINT pt)
        {
            if (IsPointInsideColorPicker(pt))
                return true;

            if (!IsVisible) return false;

            if (IsPointInsideElement(PreviewBtn, pt)) return true;
            if (IsPointInsideElement(TransparencySlider, pt)) return true;
            if (IsPointInsideElement(TransparencyPresetsPanel, pt)) return true;
            if (IsPointInsideElement(ColorWheelBtn, pt)) return true;
            if (IsPointInsideElement(SwatchesPanel, pt)) return true;
            if (IsPointInsideElement(AccentBox, pt)) return true;
            if (IsPointInsideElement(LayoutSectionCard, pt)) return true;
            if (IsPointInsideElement(GlassCombo, pt)) return true;
            if (IsPointInsideElement(PositionCombo, pt)) return true;
            if (IsPointInsideElement(ShowLabelsCheck, pt)) return true;

            return false;
        }

        private static bool IsPointInsideElement(FrameworkElement? element, NativeMethods.POINT screenPt)
        {
            if (element == null || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;

            try
            {
                Point topLeft = element.PointToScreen(new Point(0, 0));
                Point bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
                return new Rect(topLeft, bottomRight).Contains(screenPt.X, screenPt.Y);
            }
            catch
            {
                return false;
            }
        }

        private void TriggerAnimatedLivePreview()
        {
            if (_isLoadingUi || _selectedGroup == null) return;
            ScheduleDebouncedSave();
            _onPreviewAnimated(_selectedGroup, PopupPreviewMode.AutoLive);
        }

        private void TriggerInPlaceColorPreview()
        {
            if (_isLoadingUi || _selectedGroup == null) return;
            ScheduleDebouncedSave();
            _onLiveColorOrTransparency(_selectedGroup);
        }

        private void BuildColorSwatches()
        {
            SwatchesPanel.Children.Clear();
            _swatchRefs.Clear();

            foreach (string hex in SwatchColors)
            {
                string c = hex;
                Color mediaCol = (Color)ColorConverter.ConvertFromString(hex);
                var scale = new ScaleTransform(1, 1);

                var outerRing = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(7),
                    Margin = new Thickness(1.5, 0, 1.5, 0),
                    Padding = new Thickness(2),
                    BorderThickness = new Thickness(1.5),
                    BorderBrush = Brushes.Transparent,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = hex,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = scale,
                    SnapsToDevicePixels = false
                };

                var innerChip = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(mediaCol),
                    BorderThickness = new Thickness(0),
                    SnapsToDevicePixels = false
                };
                outerRing.Child = innerChip;

                outerRing.MouseEnter += (_, _) =>
                {
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.12, TimeSpan.FromMilliseconds(100)));
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.12, TimeSpan.FromMilliseconds(100)));
                };
                outerRing.MouseLeave += (_, _) =>
                {
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(100)));
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(100)));
                };
                outerRing.MouseLeftButtonUp += (_, _) =>
                {
                    _config.AddRecentColor(c);
                    AccentBox.Text = c;
                    if (_selectedGroup != null && _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase))
                    {
                        _dirtyIconGroupIds.Add(_selectedGroup.Id);
                    }
                    TriggerInPlaceColorPreview();
                };

                _swatchRefs.Add((c, outerRing));
                SwatchesPanel.Children.Add(outerRing);
            }
        }

        private void UpdateSwatchSelectionVisuals(string activeHex)
        {
            foreach (var item in _swatchRefs)
            {
                bool selected = item.Hex.Equals(activeHex, StringComparison.OrdinalIgnoreCase);
                if (selected)
                {
                    try
                    {
                        Color col = (Color)ColorConverter.ConvertFromString(item.Hex);
                        item.OuterRing.BorderBrush = new SolidColorBrush(col);
                    }
                    catch
                    {
                        item.OuterRing.BorderBrush = new SolidColorBrush(Color.FromRgb(124, 58, 237));
                    }
                }
                else
                {
                    item.OuterRing.BorderBrush = Brushes.Transparent;
                }
            }
        }

        private void UpdateColorWheelButtonTint(string hex)
        {
            try
            {
                Color c = (Color)ColorConverter.ConvertFromString(hex);
                ColorWheelBtn.Background = new SolidColorBrush(c);
            }
            catch
            {
                ColorWheelBtn.Background = new SolidColorBrush(Color.FromRgb(139, 92, 246));
            }
            UpdateSwatchSelectionVisuals(hex);
        }

        private void OpenColorWheelBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;

            if (IsColorPickerOpen)
            {
                CancelColorPickerIfOpen();
                return;
            }
            if ((DateTime.UtcNow - _lastColorPickerClosedAt).TotalMilliseconds < 280)
            {
                return;
            }

            var targetGroup = _selectedGroup;
            string originalHex = targetGroup.AccentColor;

            var picker = new ColorPickerWindow(
                originalHex,
                _config.RecentColors,
                liveHex =>
                {
                    if (_selectedGroup != targetGroup) return;
                    _isLoadingUi = true;
                    targetGroup.AccentColor = liveHex;
                    AccentBox.Text = liveHex;
                    UpdateColorWheelButtonTint(liveHex);
                    RefreshGroupIconPreview();
                    _isLoadingUi = false;

                    _onLiveColorOrTransparency(targetGroup);
                },
                appliedHex =>
                {
                    _activeColorPicker = null;
                    _lastColorPickerClosedAt = DateTime.UtcNow;

                    _isLoadingUi = true;
                    targetGroup.AccentColor = appliedHex;
                    if (_selectedGroup == targetGroup)
                    {
                        AccentBox.Text = appliedHex;
                        UpdateColorWheelButtonTint(appliedHex);
                    }
                    _isLoadingUi = false;

                    _config.AddRecentColor(appliedHex);
                    bool mosaicIconChanged = targetGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase);
                    if (mosaicIconChanged)
                    {
                        targetGroup.IconVersion++;
                    }
                    RefreshGroupIconPreview();
                    _config.Save();
                    _onConfigUpdated(targetGroup, mosaicIconChanged, mosaicIconChanged);
                    _onLiveColorOrTransparency(targetGroup);
                    StatusText.Text = $"Color {appliedHex}";
                },
                restoredHex =>
                {
                    _activeColorPicker = null;
                    _lastColorPickerClosedAt = DateTime.UtcNow;

                    _isLoadingUi = true;
                    targetGroup.AccentColor = restoredHex;
                    if (_selectedGroup == targetGroup)
                    {
                        AccentBox.Text = restoredHex;
                        UpdateColorWheelButtonTint(restoredHex);
                        RefreshGroupIconPreview();
                    }
                    _isLoadingUi = false;

                    if (_isPreviewVisible())
                    {
                        _onLiveColorOrTransparency(targetGroup);
                    }
                });

            picker.Owner = this;
            picker.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _activeColorPicker = picker;

            _onLiveColorOrTransparency(targetGroup);
            picker.Show();
        }

        private void OnGalleryImageDeleted(string deletedPath)
        {
            bool changed = _config.CleanupDeletedImage(deletedPath);
            IconForge.ClearCache();
            if (changed)
            {
                _onConfigUpdated(null, true, true);
            }
            RefreshGroupIconPreview();
            RefreshAppsList();
        }

        private void OnGalleryImageRenamed(string oldPath, string newPath)
        {
            IconForge.ClearCache();
            RefreshGroupIconPreview();
            RefreshAppsList();
        }

        private void RefreshGroupsList(string? selectGroupId = null)
        {
            _isLoadingUi = true;
            GroupsList.Items.Clear();
            int idxToSelect = 0;

            for (int i = 0; i < _config.Groups.Count; i++)
            {
                var g = _config.Groups[i];
                var item = new ListBoxItem
                {
                    Tag = g,
                    Content = BuildGroupListItemContent(g)
                };
                GroupsList.Items.Add(item);

                if (!string.IsNullOrWhiteSpace(selectGroupId) && g.Id.Equals(selectGroupId, StringComparison.OrdinalIgnoreCase))
                {
                    idxToSelect = i;
                }
            }

            _isLoadingUi = false;

            if (GroupsList.Items.Count > 0)
            {
                GroupsList.SelectedIndex = idxToSelect;
            }
            else
            {
                _selectedGroup = null;
                EditorContent.IsEnabled = false;
            }
        }

        private UIElement BuildGroupListItemContent(GroupConfig g)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = g.Name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = g.Apps.Count == 1 ? "1 programa" : $"{g.Apps.Count} programas",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184))
            });
            return stack;
        }

        private void GroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            FlushDebouncedSave();
            CancelColorPickerIfOpen();
            if (GroupsList.SelectedItem is ListBoxItem item && item.Tag is GroupConfig g)
            {
                LoadGroupIntoEditor(g);
            }
        }

        private void LoadGroupIntoEditor(GroupConfig g)
        {
            _isLoadingUi = true;
            _selectedGroup = g;
            EditorContent.IsEnabled = true;

            EditorHeaderText.Text = g.Name;
            StatusText.Text = string.Empty;
            NameBox.Text = g.Name;
            AccentBox.Text = g.AccentColor;
            UpdateColorWheelButtonTint(g.AccentColor);
            HideTaskbarCheck.IsChecked = g.HideFromTaskbarWhenOpen;
            TransparencySlider.Value = Math.Clamp(g.Transparency, 0, 92);
            UpdateTransparencyLabel((int)TransparencySlider.Value);

            SelectComboByTag(GlassCombo, g.GlassMode);
            SelectComboByTag(PositionCombo, g.PositionMode);

            RefreshGroupIconPreview();
            RefreshLayoutCardsVisual();
            RefreshAppsList();

            _isLoadingUi = false;
        }

        private void UpdateTransparencyLabel(int val)
        {
            string desc = val == 0 ? "Sólido"
                        : val <= 28 ? "Sutil"
                        : val <= 58 ? "Traslúcido"
                        : "Cristal";
            TransparencyValueText.Text = $"{val}% — {desc}";
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if ((item.Tag?.ToString() ?? string.Empty).Equals(tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private void RefreshGroupIconPreview()
        {
            if (_selectedGroup == null) return;
            GroupIconPreview.Source = IconForge.LoadGroupPreviewImage(_selectedGroup);

            string resolvedImg = KuboConfig.ResolveImagePath(_selectedGroup.CustomIconPath);
            bool hasSavedImage = !string.IsNullOrWhiteSpace(resolvedImg) && File.Exists(resolvedImg);
            bool isImageMode = _selectedGroup.IconMode.Equals("Image", StringComparison.OrdinalIgnoreCase) && hasSavedImage;

            if (isImageMode)
            {
                IconModeTitleText.Text = "Imagen propia";
                IconStatusText.Text = Path.GetFileNameWithoutExtension(resolvedImg);
            }
            else
            {
                IconModeTitleText.Text = "Mosaico";
                IconStatusText.Text = "Automático";
            }

            StyleSegButton(ModeMosaicBtn, !isImageMode);
            StyleSegButton(ModeImageBtn, isImageMode);
        }

        private static void StyleSegButton(Button btn, bool active)
        {
            btn.Background = active
                ? new SolidColorBrush(Color.FromRgb(124, 58, 237))
                : new SolidColorBrush(Color.FromRgb(27, 31, 46));
            btn.BorderBrush = active
                ? new SolidColorBrush(Color.FromRgb(124, 58, 237))
                : new SolidColorBrush(Color.FromRgb(42, 49, 71));
            btn.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(203, 213, 225));
        }

        private void RefreshLayoutCardsVisual()
        {
            if (_selectedGroup == null) return;
            string layout = _selectedGroup.Layout ?? "Grid";

            StyleLayoutCard(LayoutGridCard, layout.Equals("Grid", StringComparison.OrdinalIgnoreCase));
            StyleLayoutCard(LayoutRowCard, layout.Equals("Row", StringComparison.OrdinalIgnoreCase));
            StyleLayoutCard(LayoutVerticalCard, layout.Equals("Vertical", StringComparison.OrdinalIgnoreCase));
        }

        private static void StyleLayoutCard(Border card, bool selected)
        {
            card.Background = selected
                ? new SolidColorBrush(Color.FromRgb(42, 32, 76))
                : new SolidColorBrush(Color.FromRgb(27, 31, 46));
            card.BorderBrush = selected
                ? new SolidColorBrush(Color.FromRgb(124, 58, 237))
                : new SolidColorBrush(Color.FromRgb(42, 49, 71));
        }

        private void LayoutGridCard_Click(object sender, MouseButtonEventArgs e) => SetLayoutMode("Grid");
        private void LayoutRowCard_Click(object sender, MouseButtonEventArgs e) => SetLayoutMode("Row");
        private void LayoutVerticalCard_Click(object sender, MouseButtonEventArgs e) => SetLayoutMode("Vertical");

        private void SetLayoutMode(string mode)
        {
            if (_selectedGroup == null) return;
            _selectedGroup.Layout = mode;
            RefreshLayoutCardsVisual();
            TriggerAnimatedLivePreview();
        }

        private void RefreshAppsList()
        {
            AppsListPanel.Children.Clear();
            if (_selectedGroup == null) return;

            if (_selectedGroup.Apps.Count == 0)
            {
                var emptyBorder = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(18, 21, 30)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(42, 49, 71)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(18),
                    Margin = new Thickness(0, 4, 0, 0)
                };
                emptyBorder.Child = new TextBlock
                {
                    Text = "Carpeta vacía",
                    Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    TextAlignment = TextAlignment.Center,
                    FontSize = 12.5
                };
                AppsListPanel.Children.Add(emptyBorder);
                return;
            }

            var rowActionStyle = (Style)Application.Current.FindResource("RowActionBtn");
            var rowDangerStyle = (Style)Application.Current.FindResource("RowDangerBtn");

            for (int i = 0; i < _selectedGroup.Apps.Count; i++)
            {
                var app = _selectedGroup.Apps[i];
                int idx = i;

                var rowBorder = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(21, 25, 36)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(38, 45, 64)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(11, 8, 10, 8),
                    Margin = new Thickness(0, 3.5, 0, 3.5)
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var iconImg = new Image
                {
                    Source = IconForge.GetWpfAppIcon(app),
                    Width = 30,
                    Height = 30,
                    Margin = new Thickness(0, 0, 12, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    UseLayoutRounding = true
                };
                RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.Fant);
                Grid.SetColumn(iconImg, 0);
                grid.Children.Add(iconImg);

                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

                var titleBlock = new TextBlock
                {
                    FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                titleBlock.Inlines.Add(new Run(app.Name)
                {
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White
                });
                if (!string.IsNullOrWhiteSpace(app.OriginalName) &&
                    !app.OriginalName.Equals(app.Name, StringComparison.OrdinalIgnoreCase))
                {
                    titleBlock.Inlines.Add(new Run($" ({app.OriginalName})")
                    {
                        FontWeight = FontWeights.Normal,
                        Foreground = new SolidColorBrush(Color.FromRgb(138, 150, 176))
                    });
                }

                textStack.Children.Add(titleBlock);
                textStack.Children.Add(new TextBlock
                {
                    Text = app.Path,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(118, 131, 158)),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(textStack, 1);
                grid.Children.Add(textStack);

                var actionsPill = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(16, 19, 28)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(36, 42, 60)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(3, 2, 3, 2),
                    VerticalAlignment = VerticalAlignment.Center
                };

                var actions = new StackPanel { Orientation = Orientation.Horizontal };

                var upBtn = MakeVectorActionBtn("M 1,6 L 5,2 L 9,6", "Mover arriba", rowActionStyle);
                upBtn.IsEnabled = idx > 0;
                upBtn.Click += (_, _) =>
                {
                    (_selectedGroup.Apps[idx - 1], _selectedGroup.Apps[idx]) = (_selectedGroup.Apps[idx], _selectedGroup.Apps[idx - 1]);
                    RefreshAppsList();
                    RefreshGroupIconPreview();
                    bool iconAffected = _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) && idx <= 4;
                    if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                    else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
                };

                var downBtn = MakeVectorActionBtn("M 1,2 L 5,6 L 9,2", "Mover abajo", rowActionStyle);
                downBtn.IsEnabled = idx < _selectedGroup.Apps.Count - 1;
                downBtn.Click += (_, _) =>
                {
                    (_selectedGroup.Apps[idx + 1], _selectedGroup.Apps[idx]) = (_selectedGroup.Apps[idx], _selectedGroup.Apps[idx + 1]);
                    RefreshAppsList();
                    RefreshGroupIconPreview();
                    bool iconAffected = _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) && idx < 4;
                    if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                    else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
                };

                var editBtn = MakeVectorActionBtn("M 1.5,9.5 L 2.2,6.8 L 7.5,1.5 L 9.5,3.5 L 4.2,8.8 Z", "Editar nombre e icono", rowActionStyle);
                editBtn.Click += (_, _) =>
                {
                    if (string.IsNullOrWhiteSpace(app.OriginalName))
                    {
                        app.OriginalName = app.Name;
                    }

                    string prevIcon = app.CustomIconPath;
                    var dlg = new EditAppDialog(_config, app, OnGalleryImageDeleted, OnGalleryImageRenamed) { Owner = this };
                    if (dlg.ShowDialog() == true)
                    {
                        app.Name = dlg.UpdatedName;
                        app.CustomIconPath = dlg.UpdatedIconPath;
                        IconForge.ClearCache();
                        RefreshAppsList();
                        RefreshGroupIconPreview();
                        bool iconAffected = !string.Equals(prevIcon, app.CustomIconPath, StringComparison.OrdinalIgnoreCase) &&
                                            _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) &&
                                            idx < 4;
                        if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                        else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
                    }
                };

                var delBtn = MakeVectorActionBtn("M 1.5,1.5 L 8.5,8.5 M 8.5,1.5 L 1.5,8.5", "Quitar", rowDangerStyle);
                delBtn.Click += (_, _) =>
                {
                    _selectedGroup.Apps.RemoveAt(idx);
                    RefreshAppsList();
                    RefreshGroupIconPreview();
                    RefreshSidebarLabels();
                    bool iconAffected = _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) && idx < 4;
                    if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                    else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
                };

                actions.Children.Add(upBtn);
                actions.Children.Add(downBtn);
                actions.Children.Add(editBtn);
                actions.Children.Add(delBtn);

                actionsPill.Child = actions;
                Grid.SetColumn(actionsPill, 2);
                grid.Children.Add(actionsPill);

                rowBorder.Child = grid;
                AppsListPanel.Children.Add(rowBorder);
            }
        }

        private static Button MakeVectorActionBtn(string pathData, string tooltip, Style style)
        {
            var iconPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                SnapsToDevicePixels = false
            };
            iconPath.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
            });

            return new Button
            {
                Style = style,
                Content = iconPath,
                ToolTip = tooltip
            };
        }

        private void FieldChanged(object sender, EventArgs e)
        {
            if (_isLoadingUi || _selectedGroup == null) return;

            _selectedGroup.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Mi Carpeta" : NameBox.Text.Trim();
            _selectedGroup.AccentColor = string.IsNullOrWhiteSpace(AccentBox.Text) ? "#8B5CF6" : AccentBox.Text.Trim();
            _selectedGroup.HideFromTaskbarWhenOpen = HideTaskbarCheck.IsChecked == true;

            EditorHeaderText.Text = _selectedGroup.Name;
            UpdateColorWheelButtonTint(_selectedGroup.AccentColor);
            RefreshGroupIconPreview();
            RefreshSidebarLabels();

            if (sender == AccentBox && _selectedGroup.AccentColor.StartsWith("#") && _selectedGroup.AccentColor.Length == 7)
            {
                if (_selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase))
                {
                    _dirtyIconGroupIds.Add(_selectedGroup.Id);
                }
                TriggerInPlaceColorPreview();
            }
            else if (sender == HideTaskbarCheck)
            {
                _config.Save();
                _onConfigUpdated(_selectedGroup, false, false);
            }
            else
            {
                ScheduleDebouncedSave();
            }
        }

        private void VisualComboChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi || _selectedGroup == null) return;

            if (GlassCombo.SelectedItem is ComboBoxItem gItem)
                _selectedGroup.GlassMode = gItem.Tag?.ToString() ?? "System";

            if (PositionCombo.SelectedItem is ComboBoxItem pItem)
                _selectedGroup.PositionMode = pItem.Tag?.ToString() ?? "FixedIcon";

            TriggerAnimatedLivePreview();
        }

        private void ShowLabels_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            bool show = ShowLabelsCheck.IsChecked == true;
            _config.ShowLabels = show;
            foreach (var g in _config.Groups)
            {
                g.ShowLabels = show;
            }
            _config.Save();
            _onConfigUpdated(null, false, false);
            TriggerAnimatedLivePreview();
        }

        private void TransparencySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isLoadingUi || _selectedGroup == null) return;
            int val = (int)TransparencySlider.Value;
            UpdateTransparencyLabel(val);
            _selectedGroup.Transparency = val;
            TriggerInPlaceColorPreview();
        }

        private void PresetSolid_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            TransparencySlider.Value = 0;
        }

        private void PresetSubtle_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            TransparencySlider.Value = 20;
        }

        private void PresetTranslucent_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            TransparencySlider.Value = 45;
        }

        private void PresetCrystal_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            TransparencySlider.Value = 75;
        }

        private void GlobalSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            _config.HoverToOpen = HoverCheck.IsChecked == true;
            _config.AutoCloseOnLeave = AutoCloseCheck.IsChecked == true;
            _config.KeepVisibleInAltTab = AltTabCheck.IsChecked == true;
            _config.Save();
            _onConfigUpdated(null, false, false);
        }

        private void RefreshSidebarLabels()
        {
            foreach (ListBoxItem item in GroupsList.Items)
            {
                if (item.Tag is GroupConfig g)
                {
                    item.Content = BuildGroupListItemContent(g);
                }
            }
        }

        private void AddGroupBtn_Click(object sender, RoutedEventArgs e)
        {
            string uniqueId = "g_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var newGroup = new GroupConfig
            {
                Id = uniqueId,
                Name = $"Carpeta {_config.Groups.Count + 1}",
                AccentColor = SwatchColors[_config.Groups.Count % SwatchColors.Length],
                Layout = "Grid",
                GlassMode = "System",
                Transparency = 20,
                PositionMode = "FixedIcon",
                HideFromTaskbarWhenOpen = true,
                ShowLabels = _config.ShowLabels,
                IconMode = "Mosaic"
            };
            _config.Groups.Add(newGroup);
            _config.Save();
            _onConfigUpdated(newGroup, true, false);
            RefreshGroupsList(newGroup.Id);
        }

        private void DeleteGroupBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            if (_config.Groups.Count <= 1)
            {
                ModernDialog.ShowConfirm(
                    this,
                    "No se puede eliminar",
                    "Debe quedar al menos una carpeta en Kubo.",
                    primaryText: "Aceptar",
                    secondaryText: null,
                    iconKind: DialogIconKind.Warning,
                    accentHex: "#F59E0B");
                return;
            }

            bool confirmed = ModernDialog.ShowConfirm(
                this,
                "Eliminar carpeta",
                $"¿Eliminar '{_selectedGroup.Name}'?",
                primaryText: "Eliminar",
                secondaryText: "Cancelar",
                iconKind: DialogIconKind.Delete,
                accentHex: "#EF4444");

            if (confirmed)
            {
                _dirtyIconGroupIds.Remove(_selectedGroup.Id);
                _config.Groups.Remove(_selectedGroup);
                _config.Save();
                RefreshGroupsList();
                _onConfigUpdated(null, false, false);
            }
        }

        private void OpenAppPickerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;

            var picker = new AppPickerWindow { Owner = this };
            if (picker.ShowDialog() == true)
            {
                int prevCount = _selectedGroup.Apps.Count;
                int added = 0;
                foreach (var app in picker.SelectedApps)
                {
                    string badge = SwatchColors[(_selectedGroup.Apps.Count + added) % SwatchColors.Length];
                    _selectedGroup.Apps.Add(app.ToAppEntry(badge));
                    added++;
                }
                foreach (string file in picker.ManualFiles)
                {
                    AddFileEntry(file);
                    added++;
                }

                if (added > 0)
                {
                    RefreshAppsList();
                    RefreshGroupIconPreview();
                    RefreshSidebarLabels();
                    bool iconAffected = _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) && prevCount < 4;
                    if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                    else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
                }
            }

            WindowService.TrimWorkingSet(collectGc: true);
        }

        private void AddAppBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            var dlg = new OpenFileDialog
            {
                Title = "Seleccionar archivo .exe o acceso directo",
                Filter = "Programas y accesos directos|*.exe;*.lnk;*.url;*.bat;*.cmd|Todos los archivos|*.*",
                Multiselect = true,
                DereferenceLinks = false
            };

            if (dlg.ShowDialog() == true)
            {
                int prevCount = _selectedGroup.Apps.Count;
                foreach (string file in dlg.FileNames)
                {
                    AddFileEntry(file);
                }
                RefreshAppsList();
                RefreshGroupIconPreview();
                RefreshSidebarLabels();
                bool iconAffected = _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) && prevCount < 4;
                if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
            }
        }

        private void AddWebBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;

            var dlg = new AddWebDialog { Owner = this };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.WebUrl))
            {
                int prevCount = _selectedGroup.Apps.Count;
                _selectedGroup.Apps.Add(new AppEntry
                {
                    Name = dlg.WebName,
                    OriginalName = dlg.WebName,
                    Path = dlg.WebUrl,
                    WindowTitleContains = dlg.WebName,
                    BadgeColor = SwatchColors[_selectedGroup.Apps.Count % SwatchColors.Length]
                });
                RefreshAppsList();
                RefreshGroupIconPreview();
                RefreshSidebarLabels();
                bool iconAffected = _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) && prevCount < 4;
                if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
            }
        }

        private void AddFileEntry(string filePath)
        {
            if (_selectedGroup == null || !File.Exists(filePath)) return;

            var resolved = ShortcutService.ResolveFileOrShortcut(filePath);
            string procName = string.Empty;
            if (resolved.TargetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                procName = Path.GetFileNameWithoutExtension(resolved.TargetPath);
            }

            _selectedGroup.Apps.Add(new AppEntry
            {
                Name = resolved.Name,
                OriginalName = resolved.Name,
                Path = resolved.TargetPath,
                Arguments = resolved.Arguments,
                ProcessName = procName,
                WindowTitleContains = resolved.TargetPath.Contains("://") ? resolved.Name : string.Empty,
                CustomIconPath = resolved.IconPath,
                BadgeColor = SwatchColors[_selectedGroup.Apps.Count % SwatchColors.Length]
            });
        }

        private void AppsDrop_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void AppsDrop_Drop(object sender, DragEventArgs e)
        {
            if (_selectedGroup == null) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] droppedFiles)
            {
                int prevCount = _selectedGroup.Apps.Count;
                foreach (string f in droppedFiles)
                {
                    AddFileEntry(f);
                }
                RefreshAppsList();
                RefreshGroupIconPreview();
                RefreshSidebarLabels();
                bool iconAffected = _selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase) && prevCount < 4;
                if (iconAffected) MarkSelectedIconDirtyAndSync(true);
                else { _config.Save(); _onConfigUpdated(_selectedGroup, false, false); }
            }
        }

        private void UseMosaicBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            if (_selectedGroup.IconMode.Equals("Mosaic", StringComparison.OrdinalIgnoreCase)) return;

            _selectedGroup.IconMode = "Mosaic";
            RefreshGroupIconPreview();
            MarkSelectedIconDirtyAndSync(true);
        }

        private void UseSavedImageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            string resolvedImg = KuboConfig.ResolveImagePath(_selectedGroup.CustomIconPath);
            if (!string.IsNullOrWhiteSpace(resolvedImg) && File.Exists(resolvedImg))
            {
                if (_selectedGroup.IconMode.Equals("Image", StringComparison.OrdinalIgnoreCase)) return;

                _selectedGroup.IconMode = "Image";
                RefreshGroupIconPreview();
                MarkSelectedIconDirtyAndSync(true);
            }
            else
            {
                OpenImageGalleryBtn_Click(sender, e);
            }
        }

        private void OpenImageGalleryBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;

            var gallery = new ImageGalleryDialog(_config, _selectedGroup.CustomIconPath, OnGalleryImageDeleted, OnGalleryImageRenamed)
            {
                Owner = this
            };

            if (gallery.ShowDialog() == true && !string.IsNullOrWhiteSpace(gallery.SelectedImagePath))
            {
                _selectedGroup.CustomIconPath = KuboConfig.ToStoredImagePath(gallery.SelectedImagePath);
                _selectedGroup.IconMode = "Image";
                RefreshGroupIconPreview();
                MarkSelectedIconDirtyAndSync(true);
            }
        }

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            _saveDebounceTimer.Stop();
            _hasPendingDebouncedSave = false;
            _config.Save();

            if (!ApplyPendingIconChanges())
            {
                _onConfigUpdated(_selectedGroup, false, false);
            }

            StatusText.Text = "Guardado";
        }

        private void PreviewBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;

            if (_isPreviewVisible())
            {
                _onHidePreview();
                return;
            }

            FlushDebouncedSave();
            _onPreviewAnimated(_selectedGroup, PopupPreviewMode.Manual);
        }

        private void PinGroupBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedGroup == null) return;
            FlushDebouncedSave();
            _onEnsureGroupShortcut(_selectedGroup);

            string shortcutPath = _getShortcutPath(_selectedGroup);
            string fileName = Path.GetFileName(shortcutPath);

            bool accept = ModernDialog.ShowConfirm(
                this,
                "Anclar a la barra de tareas",
                $"1. Se abrirá la carpeta con '{fileName}' seleccionado." + Environment.NewLine +
                "2. Haz clic derecho → Mostrar más opciones → Anclar a la barra de tareas." + Environment.NewLine +
                "3. Arrastra el icono al lugar que prefieras.",
                primaryText: "Abrir carpeta",
                secondaryText: "Cancelar",
                subtitle: _selectedGroup.Name,
                iconKind: DialogIconKind.Pin,
                accentHex: "#0F766E");

            if (accept)
            {
                WindowService.RevealFileInExplorer(shortcutPath);
            }
        }

        private void OpenShortcutsBtn_Click(object sender, RoutedEventArgs e)
        {
            FlushDebouncedSave();
            _onConfigUpdated(null, true, false);
            Process.Start(new ProcessStartInfo
            {
                FileName = KuboConfig.ShortcutsDir,
                UseShellExecute = true
            });
        }

        private void StartupCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            WindowService.SetStartupEnabled(StartupCheck.IsChecked == true, _exePath);
        }
    }
}
