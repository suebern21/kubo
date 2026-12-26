using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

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
