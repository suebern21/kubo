using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Kubo.Models;
using Kubo.Services;

namespace Kubo.UI
{
    public partial class EditAppDialog : Window
    {
        private readonly KuboConfig _config;
        private readonly AppEntry _originalApp;
        private readonly Action<string>? _onImageDeleted;
        private readonly Action<string, string>? _onImageRenamed;
        private string _workingIconPath;

        public string UpdatedName { get; private set; }
        public string UpdatedIconPath { get; private set; }

        public EditAppDialog(
            KuboConfig config,
            AppEntry app,
            Action<string>? onImageDeleted = null,
            Action<string, string>? onImageRenamed = null)
        {
            _config = config;
            _originalApp = app;
            _onImageDeleted = onImageDeleted;
            _onImageRenamed = onImageRenamed;
            _workingIconPath = app.CustomIconPath;
            UpdatedName = app.Name;
            UpdatedIconPath = app.CustomIconPath;

            InitializeComponent();

            string origName = string.IsNullOrWhiteSpace(app.OriginalName) ? app.Name : app.OriginalName;
            OriginalNameText.Text = $"Original: {origName}";
            NameBox.Text = app.Name;
            PathInfoText.Text = app.Path;
            RefreshIconPreview();

            Loaded += EditAppDialog_Loaded;
        }

        private void EditAppDialog_Loaded(object sender, RoutedEventArgs e)
        {
            NameBox.Focus();
            NameBox.SelectAll();

            CardContainer.Opacity = 0;
            CardContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
        }

        private void RefreshIconPreview()
        {
            var previewEntry = new AppEntry
            {
                Name = string.IsNullOrWhiteSpace(NameBox.Text) ? _originalApp.Name : NameBox.Text.Trim(),
                Path = _originalApp.Path,
                CustomIconPath = _workingIconPath,
                BadgeColor = _originalApp.BadgeColor
            };
            AppIconPreview.Source = IconForge.GetWpfAppIcon(previewEntry);
        }

        private void PickIconBtn_Click(object sender, RoutedEventArgs e)
        {
            var gallery = new ImageGalleryDialog(
                _config,
                _workingIconPath,
                deletedPath =>
                {
                    string resolvedWork = KuboConfig.ResolveImagePath(_workingIconPath);
                    if (!string.IsNullOrWhiteSpace(resolvedWork))
                    {
                        try
                        {
                            if (Path.GetFullPath(resolvedWork).Equals(Path.GetFullPath(deletedPath), StringComparison.OrdinalIgnoreCase))
                            {
                                _workingIconPath = string.Empty;
                            }
                        }
                        catch
                        {
                        }
                    }
                    _onImageDeleted?.Invoke(deletedPath);
                },
                (oldPath, newPath) =>
                {
                    string resolvedWork = KuboConfig.ResolveImagePath(_workingIconPath);
                    if (!string.IsNullOrWhiteSpace(resolvedWork))
                    {
                        try
                        {
                            if (Path.GetFullPath(resolvedWork).Equals(Path.GetFullPath(oldPath), StringComparison.OrdinalIgnoreCase))
                            {
                                _workingIconPath = KuboConfig.ToStoredImagePath(newPath);
                            }
                        }
                        catch
                        {
                        }
                    }
                    _onImageRenamed?.Invoke(oldPath, newPath);
                })
            {
                Owner = this
            };

            if (gallery.ShowDialog() == true && !string.IsNullOrWhiteSpace(gallery.SelectedImagePath))
            {
                _workingIconPath = KuboConfig.ToStoredImagePath(gallery.SelectedImagePath);
                IconForge.ClearCache();
                RefreshIconPreview();
            }
            else if (gallery.ModifiedAnyImage)
            {
                IconForge.ClearCache();
                RefreshIconPreview();
            }
        }

        private void ResetIconBtn_Click(object sender, RoutedEventArgs e)
        {
            _workingIconPath = string.Empty;
            IconForge.ClearCache();
            RefreshIconPreview();
        }

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            UpdatedName = string.IsNullOrWhiteSpace(NameBox.Text) ? _originalApp.Name : NameBox.Text.Trim();
            UpdatedIconPath = _workingIconPath;
            DialogResult = true;
            Close();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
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
                SaveBtn_Click(sender, e);
            }
        }
    }
}
