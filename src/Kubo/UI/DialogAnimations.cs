using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Kubo.UI
{
    internal static class DialogAnimations
    {
        public static void PlayEntrance(UIElement card, ScaleTransform scale)
        {
            card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            var grow = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
    }
}
