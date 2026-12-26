using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Kubo.UI
{
    public enum DialogIconKind
    {
        Info,
        Warning,
        Delete,
        Pin
    }

    public partial class ModernDialog : Window
    {
        public ModernDialog(
            string title,
            string message,
            string primaryText = "Aceptar",
            string? secondaryText = null,
            string? subtitle = null,
            DialogIconKind iconKind = DialogIconKind.Info,
            string accentHex = "#7C3AED")
        {
            InitializeComponent();

            TitleText.Text = title;
            MessageText.Text = message;
            PrimaryBtn.Content = primaryText;

            IconPath.Data = Geometry.Parse(iconKind switch
            {
                DialogIconKind.Warning => "M 9,2 L 16.5,15.5 L 1.5,15.5 Z M 9,7 L 9,10.8 M 9,13.2 L 9,13.5",
                DialogIconKind.Delete => "M 4,4 L 14,14 M 14,4 L 4,14",
                DialogIconKind.Pin => "M 6,3 L 12,3 L 11,8 L 14,10.5 L 4,10.5 L 7,8 Z M 9,10.5 L 9,16",
                _ => "M 9,2 A 7,7 0 1 0 9,16 A 7,7 0 1 0 9,2 M 9,8 L 9,12.5 M 9,5.5 L 9,5.8"
            });

            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                SubtitleText.Text = subtitle;
                SubtitleText.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(secondaryText))
            {
                SecondaryBtn.Content = secondaryText;
                SecondaryBtn.Visibility = Visibility.Visible;
            }

            Color accent = Color.FromRgb(124, 58, 237);
            try { accent = (Color)ColorConverter.ConvertFromString(accentHex); } catch { }

            PrimaryBtn.Background = new SolidColorBrush(accent);
            IconBadge.Background = new SolidColorBrush(Color.FromArgb(42, accent.R, accent.G, accent.B));
            IconBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(110, accent.R, accent.G, accent.B));
            IconPath.Stroke = new SolidColorBrush(Color.FromRgb(
                (byte)Math.Min(255, accent.R + 70),
                (byte)Math.Min(255, accent.G + 70),
                (byte)Math.Min(255, accent.B + 70)));
            Card.BorderBrush = new SolidColorBrush(Color.FromArgb(95, accent.R, accent.G, accent.B));

            Loaded += ModernDialog_Loaded;
        }

        private void ModernDialog_Loaded(object sender, RoutedEventArgs e)
        {
            CardContainer.Opacity = 0;
            CardContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
        }

        private void PrimaryBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void SecondaryBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
            }
            else if (e.Key == Key.Enter)
            {
                DialogResult = true;
                Close();
            }
        }

        public static bool ShowConfirm(
            Window? owner,
            string title,
            string message,
            string primaryText = "Aceptar",
            string? secondaryText = "Cancelar",
            string? subtitle = null,
            DialogIconKind iconKind = DialogIconKind.Info,
            string accentHex = "#7C3AED")
        {
            var dlg = new ModernDialog(title, message, primaryText, secondaryText, subtitle, iconKind, accentHex);
            if (owner != null && owner.IsLoaded)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            return dlg.ShowDialog() == true;
        }
    }
}
