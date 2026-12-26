using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Kubo.Native;

namespace Kubo.UI
{
    public partial class ColorPickerWindow : Window
    {
        private const int WheelSize = 210;
        private const double WheelRadius = WheelSize / 2.0;

        private readonly Action<string> _onLiveColorChanged;
        private readonly Action<string> _onApplied;
        private readonly Action<string> _onCancelled;
        private readonly string _initialHex;

        private double _hue;
        private double _saturation;
        private double _value = 1;
        private bool _isDraggingWheel;
        private bool _isDraggingBrightness;
        private bool _updatingText;
        private bool _completed;

        private readonly List<(string Hex, Border OuterRing)> _recentSwatchRefs = new();

        public string SelectedHex { get; private set; }

        public ColorPickerWindow(
            string initialHex,
            List<string> recentColors,
            Action<string> onLiveColorChanged,
            Action<string> onApplied,
            Action<string> onCancelled)
        {
            _initialHex = string.IsNullOrWhiteSpace(initialHex) ? "#8B5CF6" : initialHex;
            SelectedHex = _initialHex;
            _onLiveColorChanged = onLiveColorChanged;
            _onApplied = onApplied;
            _onCancelled = onCancelled;

            InitializeComponent();

            WheelImage.Source = CreateColorWheelBitmap();
            BuildRecentSwatches(recentColors);
            LoadFromHex(_initialHex, notifyLive: false, updateHexBox: true);

            Loaded += ColorPickerWindow_Loaded;
            Closed += (_, _) =>
            {
                WheelImage.Source = null;
                if (!_completed)
                {
                    _completed = true;
                    _onCancelled(_initialHex);
                }
            };
        }

        public bool IsPointInsideCard(NativeMethods.POINT pt)
        {
            if (!IsVisible || Card.ActualWidth <= 0 || Card.ActualHeight <= 0) return false;
            try
            {
                Point tl = Card.PointToScreen(new Point(0, 0));
                Point br = Card.PointToScreen(new Point(Card.ActualWidth, Card.ActualHeight));
                return new Rect(tl, br).Contains(pt.X, pt.Y);
            }
            catch
            {
                return false;
            }
        }

        public void CancelAndClose()
        {
            if (_completed) return;
            _completed = true;
            _onCancelled(_initialHex);
            Close();
        }

        private void ColorPickerWindow_Loaded(object sender, RoutedEventArgs e)
        {
            CardContainer.Opacity = 0;
            CardContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(175))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(175))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
        }

        private static BitmapSource CreateColorWheelBitmap()
        {
            const int size = 420;
            double cx = size / 2.0;
            double cy = size / 2.0;
            double radius = (size / 2.0) - 2.0;

            byte[] pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    double dx = x - cx;
                    double dy = y - cy;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    int idx = (y * size + x) * 4;

                    if (dist <= radius + 1.0)
                    {
                        double sat = Math.Clamp(dist / radius, 0.0, 1.0);
                        double angle = Math.Atan2(dy, dx) * (180.0 / Math.PI);
                        if (angle < 0) angle += 360.0;

                        Color c = HsvToRgb(angle, sat, 1.0);
                        double alphaFactor = dist > radius - 1.0 ? Math.Clamp(radius + 1.0 - dist, 0.0, 1.0) : 1.0;
                        byte a = (byte)(alphaFactor * 255);

                        pixels[idx] = c.B;
                        pixels[idx + 1] = c.G;
                        pixels[idx + 2] = c.R;
                        pixels[idx + 3] = a;
                    }
                }
            }

            var wb = new WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
            wb.Freeze();
            return wb;
        }

        private void BuildRecentSwatches(List<string> recentColors)
        {
            RecentSwatchesPanel.Children.Clear();
            _recentSwatchRefs.Clear();

            if (recentColors == null || recentColors.Count == 0)
            {
                RecentSection.Visibility = Visibility.Collapsed;
                return;
            }

            RecentSection.Visibility = Visibility.Visible;
            foreach (string hex in recentColors)
            {
                Color c;
                try { c = (Color)ColorConverter.ConvertFromString(hex); }
                catch { continue; }

                string capturedHex = hex;
                var scale = new ScaleTransform(1, 1);

                var outerRing = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(7),
                    Margin = new Thickness(0, 0, 5, 5),
                    Padding = new Thickness(2),
                    BorderThickness = new Thickness(1.5),
                    BorderBrush = Brushes.Transparent,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = capturedHex,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = scale,
                    SnapsToDevicePixels = false
                };

                var innerChip = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(c),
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
                outerRing.MouseLeftButtonUp += (_, _) => LoadFromHex(capturedHex, notifyLive: true, updateHexBox: true);

                _recentSwatchRefs.Add((capturedHex, outerRing));
                RecentSwatchesPanel.Children.Add(outerRing);
            }
        }

        private void UpdateRecentSwatchSelection(string activeHex)
        {
            foreach (var item in _recentSwatchRefs)
            {
                bool isMatch = item.Hex.Equals(activeHex, StringComparison.OrdinalIgnoreCase);
                if (isMatch)
                {
                    try
                    {
                        Color c = (Color)ColorConverter.ConvertFromString(item.Hex);
                        item.OuterRing.BorderBrush = new SolidColorBrush(c);
                    }
                    catch
                    {
                        item.OuterRing.BorderBrush = new SolidColorBrush(Color.FromRgb(139, 92, 246));
                    }
                }
                else
                {
                    item.OuterRing.BorderBrush = Brushes.Transparent;
                }
            }
        }

        private void LoadFromHex(string hex, bool notifyLive, bool updateHexBox)
        {
            try
            {
                Color c = (Color)ColorConverter.ConvertFromString(hex);
                RgbToHsv(c, out _hue, out _saturation, out _value);
                UpdateUiFromHsv(notifyLive, updateHexBox);
            }
            catch
            {
            }
        }

        private void UpdateUiFromHsv(bool notifyLive, bool updateHexBox)
        {
            Color fullBrightColor = HsvToRgb(_hue, _saturation, 1.0);
            Color finalColor = HsvToRgb(_hue, _saturation, _value);

            BrightnessTopStop.Color = fullBrightColor;
            WheelImage.Opacity = 0.25 + (0.75 * _value);

            double rad = _hue * (Math.PI / 180.0);
            double dist = _saturation * (WheelRadius - 2.0);
            double px = WheelRadius + Math.Cos(rad) * dist;
            double py = WheelRadius + Math.Sin(rad) * dist;
            Canvas.SetLeft(WheelThumbContainer, px - (WheelThumbContainer.Width / 2.0));
            Canvas.SetTop(WheelThumbContainer, py - (WheelThumbContainer.Height / 2.0));
            WheelThumb.Fill = new SolidColorBrush(finalColor);

            double barY = (1.0 - _value) * (BrightnessHost.Height - BrightnessThumb.Height);
            Canvas.SetTop(BrightnessThumb, Math.Clamp(barY, 0, BrightnessHost.Height - BrightnessThumb.Height));

            string hex = $"#{finalColor.R:X2}{finalColor.G:X2}{finalColor.B:X2}";
            SelectedHex = hex;
            CurrentColorSwatch.Background = new SolidColorBrush(finalColor);
            Card.BorderBrush = new SolidColorBrush(Color.FromArgb(115, finalColor.R, finalColor.G, finalColor.B));

            if (updateHexBox)
            {
                _updatingText = true;
                HexBox.Text = hex;
                HexBox.CaretIndex = hex.Length;
                _updatingText = false;
            }

            UpdateRecentSwatchSelection(hex);

            if (notifyLive)
            {
                _onLiveColorChanged(hex);
            }
        }

        private void UpdateWheelFromPoint(Point pt)
        {
            double dx = pt.X - WheelRadius;
            double dy = pt.Y - WheelRadius;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double maxR = WheelRadius - 2.0;

            _saturation = Math.Clamp(dist / maxR, 0.0, 1.0);
            double angle = Math.Atan2(dy, dx) * (180.0 / Math.PI);
            if (angle < 0) angle += 360.0;
            _hue = angle;

            UpdateUiFromHsv(notifyLive: true, updateHexBox: true);
        }

        private void UpdateBrightnessFromPoint(Point pt)
        {
            double ratio = Math.Clamp(pt.Y / BrightnessHost.Height, 0.0, 1.0);
            _value = 1.0 - ratio;
            UpdateUiFromHsv(notifyLive: true, updateHexBox: true);
        }

        private void WheelHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDraggingWheel = true;
            WheelHost.CaptureMouse();
            UpdateWheelFromPoint(e.GetPosition(WheelHost));
        }

        private void WheelHost_MouseMove(object sender, MouseEventArgs e)
        {
            if (_isDraggingWheel)
            {
                UpdateWheelFromPoint(e.GetPosition(WheelHost));
            }
        }

        private void WheelHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDraggingWheel)
            {
                _isDraggingWheel = false;
                WheelHost.ReleaseMouseCapture();
            }
        }

        private void BrightnessHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDraggingBrightness = true;
            BrightnessHost.CaptureMouse();
            UpdateBrightnessFromPoint(e.GetPosition(BrightnessHost));
        }

        private void BrightnessHost_MouseMove(object sender, MouseEventArgs e)
        {
            if (_isDraggingBrightness)
            {
                UpdateBrightnessFromPoint(e.GetPosition(BrightnessHost));
            }
        }

        private void BrightnessHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDraggingBrightness)
            {
                _isDraggingBrightness = false;
                BrightnessHost.ReleaseMouseCapture();
            }
        }

        private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_updatingText) return;
            string txt = HexBox.Text.Trim();
            if (!txt.StartsWith("#")) txt = "#" + txt;
            if (txt.Length == 7)
            {
                LoadFromHex(txt, notifyLive: true, updateHexBox: false);
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        private void ApplyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_completed) return;
            _completed = true;
            _onApplied(SelectedHex);
            Close();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            CancelAndClose();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelAndClose();
            }
            else if (e.Key == Key.Enter)
            {
                ApplyBtn_Click(sender, e);
            }
        }

        private static Color HsvToRgb(double h, double s, double v)
        {
            double c = v * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = v - c;

            double r1, g1, b1;
            if (h < 60) { r1 = c; g1 = x; b1 = 0; }
            else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
            else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
            else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
            else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
            else { r1 = c; g1 = 0; b1 = x; }

            return Color.FromRgb(
                (byte)Math.Clamp(Math.Round((r1 + m) * 255), 0, 255),
                (byte)Math.Clamp(Math.Round((g1 + m) * 255), 0, 255),
                (byte)Math.Clamp(Math.Round((b1 + m) * 255), 0, 255));
        }

        private static void RgbToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0;
            double g = c.G / 255.0;
            double b = c.B / 255.0;

            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double delta = max - min;

            v = max;
            s = max <= 0.0001 ? 0.0 : delta / max;

            if (delta <= 0.0001) h = 0;
            else if (Math.Abs(max - r) < 0.0001) h = 60.0 * (((g - b) / delta) % 6.0);
            else if (Math.Abs(max - g) < 0.0001) h = 60.0 * (((b - r) / delta) + 2.0);
            else h = 60.0 * (((r - g) / delta) + 4.0);

            if (h < 0) h += 360.0;
        }
    }
}
