using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Kubo.UI
{
    public partial class AddWebDialog : Window
    {
        public string WebName { get; private set; } = string.Empty;
        public string WebUrl { get; private set; } = string.Empty;

        public AddWebDialog()
        {
            InitializeComponent();
            Loaded += AddWebDialog_Loaded;
        }

        private void AddWebDialog_Loaded(object sender, RoutedEventArgs e)
        {
            NameBox.Focus();
            DialogAnimations.PlayEntrance(CardContainer, CardScale);
        }

        private void Inputs_TextChanged(object sender, TextChangedEventArgs e)
        {
            NamePlaceholder.Visibility = string.IsNullOrEmpty(NameBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            UrlPlaceholder.Visibility = string.IsNullOrEmpty(UrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddBtn_Click(object sender, RoutedEventArgs e)
        {
            string rawUrl = UrlBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                UrlBox.Focus();
                return;
            }

            if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                rawUrl = "https://" + rawUrl;
            }

            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
            {
                UrlBox.Focus();
                UrlBox.SelectAll();
                return;
            }

            string rawName = NameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(rawName))
            {
                string host = uri.Host.Replace("www.", string.Empty);
                int dot = host.IndexOf('.');
                rawName = dot > 0 ? host.Substring(0, dot) : host;
                rawName = rawName.Length > 0 ? char.ToUpperInvariant(rawName[0]) + rawName.Substring(1) : "Web";
            }

            WebName = rawName;
            WebUrl = rawUrl;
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
                AddBtn_Click(sender, e);
            }
        }
    }
}
