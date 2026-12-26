using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Kubo.Models;
using Kubo.Services;
using Microsoft.Win32;

namespace Kubo.UI
{
    public sealed class PickerItemViewModel : INotifyPropertyChanged
    {
        private bool _isSelected;
        private ImageSource? _icon;

        public DiscoveredApp Source { get; }
        public string Name => Source.Name;
        public string Path => Source.Path;
        public string Category => Source.Category;
        public string SearchIndex { get; }

        public string CategoryLabel => Source.Category switch
        {
            "Abierto" => "Abierto",
            "Escritorio" => "Escritorio",
            "AppsStore" => "App Windows",
            _ => "Programa"
        };

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    Source.IsSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public ImageSource? Icon
        {
            get
            {
                if (_icon == null)
                {
                    _icon = IconForge.GetWpfAppIcon(new AppEntry
                    {
                        Name = Source.Name,
                        Path = Source.Path,
                        CustomIconPath = Source.IconPath,
                        BadgeColor = "#7C3AED"
                    });
                }
                return _icon;
            }
        }

        public PickerItemViewModel(DiscoveredApp source)
        {
            Source = source;
            SearchIndex = InstalledAppsService.NormalizeSearch(
                $"{source.Name} {source.ProcessName} {source.WindowTitleContains} {source.Path}");
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public partial class AppPickerWindow : Window
    {
        private List<PickerItemViewModel> _allItems = new List<PickerItemViewModel>();
        private string _activeCategory = "All";

        public List<DiscoveredApp> SelectedApps { get; private set; } = new List<DiscoveredApp>();
        public List<string> ManualFiles { get; private set; } = new List<string>();

        public AppPickerWindow()
        {
            InitializeComponent();
            SourceInitialized += (_, _) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                WindowService.ApplyDarkTitleBar(hwnd);
            };

            UpdateFilterButtons();
            Loaded += AppPickerWindow_Loaded;
            Closed += (_, _) =>
            {
                AppsListBox.ItemsSource = null;
                _allItems.Clear();
            };
        }

        private async void AppPickerWindow_Loaded(object sender, RoutedEventArgs e)
        {
            SearchBox.Focus();
            var discovered = await Task.Run(InstalledAppsService.ScanInstalledApps);
            _allItems = discovered.Select(d => new PickerItemViewModel(d)).ToList();
            SubtitleText.Text = $"{_allItems.Count} encontrados";
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            string rawQ = SearchBox.Text.Trim();
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(rawQ) ? Visibility.Visible : Visibility.Collapsed;
            string q = InstalledAppsService.NormalizeSearch(rawQ);

            IEnumerable<PickerItemViewModel> filtered = _allItems;
            if (!_activeCategory.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(i => i.Category.Equals(_activeCategory, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                string[] terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                filtered = filtered.Where(i => terms.All(t => i.SearchIndex.Contains(t, StringComparison.Ordinal)));
            }

            AppsListBox.ItemsSource = filtered.ToList();
            UpdateSelectionCount();
        }

        private void UpdateSelectionCount()
        {
            int count = _allItems.Count(i => i.IsSelected);
            SelectionCountText.Text = count == 1 ? "1 seleccionado" : $"{count} seleccionados";
        }

        private void UpdateFilterButtons()
        {
            Button[] btns = { FilterAllBtn, FilterOpenBtn, FilterStoreBtn, FilterDesktopBtn, FilterStartBtn };
            foreach (var btn in btns)
            {
                bool active = (btn.Tag?.ToString() ?? string.Empty).Equals(_activeCategory, StringComparison.OrdinalIgnoreCase);
                btn.Background = active
                    ? new SolidColorBrush(Color.FromRgb(124, 58, 237))
                    : new SolidColorBrush(Color.FromRgb(30, 34, 48));
                btn.BorderBrush = active
                    ? new SolidColorBrush(Color.FromRgb(124, 58, 237))
                    : new SolidColorBrush(Color.FromRgb(45, 51, 71));
                btn.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(203, 213, 225));
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void FilterBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                _activeCategory = tag;
                UpdateFilterButtons();
                ApplyFilter();
            }
        }

        private void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is PickerItemViewModel vm)
            {
                vm.IsSelected = !vm.IsSelected;
                UpdateSelectionCount();
            }
        }

        private void CheckBox_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            UpdateSelectionCount();
        }

        private void BrowseManualBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Seleccionar archivo .exe o acceso directo",
                Filter = "Programas y accesos directos|*.exe;*.lnk;*.url;*.bat;*.cmd|Todos los archivos|*.*",
                Multiselect = true,
                DereferenceLinks = false
            };

            if (dlg.ShowDialog() == true)
            {
                ManualFiles = dlg.FileNames.ToList();
                SelectedApps = _allItems.Where(i => i.IsSelected).Select(i => i.Source).ToList();
                DialogResult = true;
                Close();
            }
        }

        private void ConfirmBtn_Click(object sender, RoutedEventArgs e)
        {
            SelectedApps = _allItems.Where(i => i.IsSelected).Select(i => i.Source).ToList();
            DialogResult = true;
            Close();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
