using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Kubo.UI
{
    public partial class RenameImageDialog : Window
    {
        public string NewName { get; private set; }

        public RenameImageDialog(string currentName)
        {
            NewName = currentName;
            InitializeComponent();
            NameBox.Text = currentName;
            Loaded += RenameImageDialog_Loaded;
        }

        private void RenameImageDialog_Loaded(object sender, RoutedEventArgs e)
        {
            NameBox.Focus();
            NameBox.SelectAll();

            DialogAnimations.PlayEntrance(CardContainer, CardScale);
        }

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            string val = NameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(val))
            {
                NameBox.Focus();
                return;
            }
            NewName = val;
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
