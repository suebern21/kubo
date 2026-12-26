using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Kubo.Models;
using Kubo.Services;
using Microsoft.Win32;

namespace Kubo.UI
{
    public partial class ImageGalleryDialog : Window
    {
        private static readonly string[] AllowedExts = { ".png", ".jpg", ".jpeg", ".ico", ".bmp" };

        private readonly KuboConfig _config;
        private readonly Action<string>? _onImageDeleted;
        private readonly Action<string, string>? _onImageRenamed;
        private readonly Dictionary<string, Border> _cardMap = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);

        public string SelectedImagePath { get; private set; } = string.Empty;
        public bool ModifiedAnyImage { get; private set; }

        public ImageGalleryDialog(
            KuboConfig config,
            string? currentSelectedPath,
            Action<string>? onImageDeleted = null,
            Action<string, string>? onImageRenamed = null)
        {
            _config = config;
            _onImageDeleted = onImageDeleted;
            _onImageRenamed = onImageRenamed;

            string resolved = KuboConfig.ResolveImagePath(currentSelectedPath);
            if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
            {
                SelectedImagePath = Path.GetFullPath(resolved);
            }

            InitializeComponent();

            Loaded += ImageGalleryDialog_Loaded;
            Closed += (_, _) =>
            {
                GalleryPanel.Children.Clear();
                _cardMap.Clear();
                WindowService.TrimWorkingSet(collectGc: true);
            };

            RefreshGallery();
        }

        private void ImageGalleryDialog_Loaded(object sender, RoutedEventArgs e)
        {
            CardContainer.Opacity = 0;
            CardContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145)));
            CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(185))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
            CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(185))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            });
        }

        private void RefreshGallery()
        {
            GalleryPanel.Children.Clear();
            _cardMap.Clear();

            var images = KuboConfig.GetSavedImages();
            int count = images.Count;
            CountText.Text = count == 1 ? "1 imagen" : $"{count} imágenes";
            EmptyStatePanel.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (!string.IsNullOrWhiteSpace(SelectedImagePath) &&
                !images.Any(p => Path.GetFullPath(p).Equals(SelectedImagePath, StringComparison.OrdinalIgnoreCase)))
            {
                SelectedImagePath = string.Empty;
            }

            var delStyle = (Style)FindResource("GalleryDeleteBtn");
            var renameStyle = (Style)FindResource("GalleryRenameBtn");

            foreach (string imgPath in images)
            {
                string fullPath = Path.GetFullPath(imgPath);
                var thumbSource = IconForge.LoadThumbnailSource(fullPath, 96);
                if (thumbSource == null) continue;

                var wrapper = new Grid
                {
                    Width = 94,
                    Height = 98,
                    Margin = new Thickness(5, 6, 5, 6),
                    ClipToBounds = false
                };

                var tileCard = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(Color.FromRgb(23, 27, 40)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(40, 47, 68)),
                    Padding = new Thickness(6),
                    Cursor = Cursors.Hand,
                    ToolTip = Path.GetFileName(fullPath)
                };

                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

                var imgBrush = new ImageBrush(thumbSource) { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(imgBrush, BitmapScalingMode.Fant);

                var thumbRect = new System.Windows.Shapes.Rectangle
                {
                    Width = 54,
                    Height = 54,
                    RadiusX = 11,
                    RadiusY = 11,
                    Fill = imgBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    SnapsToDevicePixels = false
                };
                stack.Children.Add(thumbRect);

                stack.Children.Add(new TextBlock
                {
                    Text = Path.GetFileNameWithoutExtension(fullPath),
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(176, 186, 206)),
                    MaxWidth = 78,
                    Margin = new Thickness(0, 5, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center
                });

                tileCard.Child = stack;
                wrapper.Children.Add(tileCard);

                var renameBtn = new Button
                {
                    Style = renameStyle,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(-4, -4, 0, 0),
                    Opacity = 0,
                    IsHitTestVisible = false,
                    ToolTip = "Renombrar"
                };

                renameBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    RenameSavedImage(fullPath);
                };

                var deleteBtn = new Button
                {
                    Style = delStyle,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -4, -4, 0),
                    Opacity = 0,
                    IsHitTestVisible = false,
                    ToolTip = "Eliminar"
                };

                deleteBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    DeleteSavedImage(fullPath);
                };

                wrapper.Children.Add(renameBtn);
                wrapper.Children.Add(deleteBtn);

                wrapper.MouseEnter += (_, _) =>
                {
                    if (!IsSelectedPath(fullPath))
                    {
                        tileCard.BorderBrush = new SolidColorBrush(Color.FromRgb(108, 72, 196));
                    }
                    renameBtn.IsHitTestVisible = true;
                    deleteBtn.IsHitTestVisible = true;
                    renameBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
                    deleteBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
                };

                wrapper.MouseLeave += (_, _) =>
                {
                    if (!IsSelectedPath(fullPath))
                    {
                        tileCard.BorderBrush = new SolidColorBrush(Color.FromRgb(40, 47, 68));
                    }
                    renameBtn.IsHitTestVisible = false;
                    deleteBtn.IsHitTestVisible = false;
                    renameBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(100)));
                    deleteBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(100)));
                };

                tileCard.MouseLeftButtonDown += (_, e) =>
                {
                    SelectedImagePath = fullPath;
                    UpdateSelectionVisuals();
                    if (e.ClickCount == 2)
                    {
                        DialogResult = true;
                        Close();
                    }
                };

                _cardMap[fullPath] = tileCard;
                GalleryPanel.Children.Add(wrapper);
            }

            UpdateSelectionVisuals();
        }

        private bool IsSelectedPath(string fullPath)
        {
            return !string.IsNullOrWhiteSpace(SelectedImagePath) &&
                   SelectedImagePath.Equals(fullPath, StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateSelectionVisuals()
        {
            foreach (var kvp in _cardMap)
            {
                bool selected = IsSelectedPath(kvp.Key);
                kvp.Value.Background = selected
                    ? new SolidColorBrush(Color.FromRgb(42, 32, 76))
                    : new SolidColorBrush(Color.FromRgb(23, 27, 40));
                kvp.Value.BorderBrush = selected
                    ? new SolidColorBrush(Color.FromRgb(124, 58, 237))
                    : new SolidColorBrush(Color.FromRgb(40, 47, 68));
            }
            UseBtn.IsEnabled = !string.IsNullOrWhiteSpace(SelectedImagePath) && File.Exists(SelectedImagePath);
        }

        private void RenameSavedImage(string fullPath)
        {
            string currentName = Path.GetFileNameWithoutExtension(fullPath);
            var dlg = new RenameImageDialog(currentName) { Owner = this };
            if (dlg.ShowDialog() != true) return;

            string? renamedPath = _config.RenameSavedImage(fullPath, dlg.NewName, out _);
            if (!string.IsNullOrWhiteSpace(renamedPath) && !renamedPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase))
            {
                ModifiedAnyImage = true;
                if (IsSelectedPath(fullPath))
                {
                    SelectedImagePath = Path.GetFullPath(renamedPath);
                }
                _onImageRenamed?.Invoke(fullPath, renamedPath);
                RefreshGallery();
            }
        }

        private void DeleteSavedImage(string fullPath)
        {
            try
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
                ModifiedAnyImage = true;
                if (IsSelectedPath(fullPath))
                {
                    SelectedImagePath = string.Empty;
                }
                _onImageDeleted?.Invoke(fullPath);
                RefreshGallery();
            }
            catch
            {
            }
        }

        private void ImportFiles(IEnumerable<string> paths)
        {
            string? lastImported = null;
            foreach (string path in paths)
            {
                if (!File.Exists(path)) continue;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (!AllowedExts.Contains(ext)) continue;

                string stored = KuboConfig.SavePersistentImage(path, "img");
                string resolved = KuboConfig.ResolveImagePath(stored);
                if (File.Exists(resolved))
                {
                    lastImported = Path.GetFullPath(resolved);
                }
            }

            if (lastImported != null)
            {
                SelectedImagePath = lastImported;
                RefreshGallery();
            }
        }

        private void ImportBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Importar imágenes",
                Filter = "Imágenes e Iconos|*.png;*.jpg;*.jpeg;*.ico;*.bmp",
                Multiselect = true
            };
            if (dlg.ShowDialog() == true)
            {
                ImportFiles(dlg.FileNames);
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
            {
                ImportFiles(dropped);
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        private void UseBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SelectedImagePath) || !File.Exists(SelectedImagePath))
                return;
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
            else if (e.Key == Key.Enter && UseBtn.IsEnabled)
            {
                DialogResult = true;
                Close();
            }
        }
    }
}
