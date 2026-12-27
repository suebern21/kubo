using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kubo.Models;
using Kubo.Services;

namespace Kubo.UI
{
    // Hold an icon and drag it to change the order of the folder.
    public partial class PopupWindow
    {
        private const double DragStartDistance = 10.0;
        private static readonly TimeSpan HoldDelay = TimeSpan.FromMilliseconds(300);

        private sealed record TileInfo(AppEntry App, ScaleTransform Scale, TranslateTransform Translate);

        private sealed class TileDrag
        {
            public required FrameworkElement Handle { get; init; }
            public required Grid Tile { get; init; }
            public required Panel Host { get; init; }
            public required Point Start { get; init; }
            public required List<Grid> Original { get; init; }
            public required List<Grid> Order { get; init; }
            public required DispatcherTimer HoldTimer { get; init; }
            public List<Point> Slots { get; set; } = new();
            public bool IsActive { get; set; }
            public bool HasMoved { get; set; }
        }

        private TileDrag? _drag;

        public bool IsReordering => _drag != null;

        private void EnableClickAndReorder(FrameworkElement handle, Grid tile, TileInfo info, Action onClick)
        {
            tile.Tag = info;

            handle.MouseLeftButtonDown += (_, e) =>
            {
                CancelReorder();
                if (VisualTreeHelper.GetParent(tile) is not Panel host) return;

                var tiles = host.Children.OfType<Grid>().ToList();
                var drag = new TileDrag
                {
                    Handle = handle,
                    Tile = tile,
                    Host = host,
                    Start = e.GetPosition(host),
                    Original = tiles,
                    Order = new List<Grid>(tiles),
                    HoldTimer = new DispatcherTimer { Interval = HoldDelay }
                };
                drag.HoldTimer.Tick += (_, _) => LiftTile(drag);
                _drag = drag;
                if (!handle.CaptureMouse())
                {
                    _drag = null;
                    return;
                }
                drag.HoldTimer.Start();
            };

            handle.MouseMove += (_, e) =>
            {
                if (_drag is not { } drag || drag.Handle != handle) return;

                Vector delta = e.GetPosition(drag.Host) - drag.Start;
                if (delta.Length >= DragStartDistance)
                {
                    drag.HasMoved = true;
                    LiftTile(drag);
                }
                if (drag.IsActive) MoveTile(drag, delta);
            };

            handle.MouseLeftButtonUp += (_, _) =>
            {
                if (_drag is not { } drag || drag.Handle != handle) return;

                FinishReorder(drag, keep: true);
                if (!drag.HasMoved) onClick();
            };

            handle.LostMouseCapture += (_, _) =>
            {
                if (_drag?.Handle == handle) CancelReorder();
            };
        }

        private static void LiftTile(TileDrag drag)
        {
            drag.HoldTimer.Stop();
            if (drag.IsActive || drag.Original.Count < 2) return;

            drag.IsActive = true;
            drag.Slots = drag.Original.Select(t => (Point)VisualTreeHelper.GetOffset(t)).ToList();
            foreach (var tile in drag.Original)
            {
                SetOffset(tile, default);
            }

            Panel.SetZIndex(drag.Tile, 1);
            drag.Handle.Cursor = Cursors.SizeAll;
            AnimateScale(drag.Tile, 1.1);
        }

        private static void MoveTile(TileDrag drag, Vector delta)
        {
            SetOffset(drag.Tile, delta);

            Point home = drag.Slots[drag.Original.IndexOf(drag.Tile)];
            int target = NearestSlot(drag.Slots, home + delta);
            if (drag.Order.IndexOf(drag.Tile) == target) return;

            drag.Order.Remove(drag.Tile);
            drag.Order.Insert(target, drag.Tile);
            for (int i = 0; i < drag.Order.Count; i++)
            {
                var tile = drag.Order[i];
                if (tile == drag.Tile) continue;
                AnimateOffset(tile, null, drag.Slots[i] - drag.Slots[drag.Original.IndexOf(tile)]);
            }
        }

        public static int NearestSlot(IReadOnlyList<Point> slots, Point position)
        {
            int best = 0;
            for (int i = 1; i < slots.Count; i++)
            {
                if ((slots[i] - position).LengthSquared < (slots[best] - position).LengthSquared) best = i;
            }
            return best;
        }

        private void CancelReorder()
        {
            if (_drag != null) FinishReorder(_drag, keep: false);
        }

        private void FinishReorder(TileDrag drag, bool keep)
        {
            _drag = null;
            drag.HoldTimer.Stop();
            drag.Handle.ReleaseMouseCapture();
            if (!drag.IsActive) return;

            drag.Handle.Cursor = Cursors.Hand;
            Panel.SetZIndex(drag.Tile, 0);
            AnimateScale(drag.Tile, 1.0);

            var order = keep ? drag.Order : drag.Original;
            bool changed = !order.SequenceEqual(drag.Original);
            var visible = order.Select(t => drag.Slots[drag.Original.IndexOf(t)] + GetOffset(t)).ToList();

            if (changed)
            {
                drag.Host.Children.Clear();
                order.ForEach(t => drag.Host.Children.Add(t));
            }
            for (int i = 0; i < order.Count; i++)
            {
                AnimateOffset(order[i], visible[i] - drag.Slots[i], default);
            }

            if (changed && _currentGroup is { } group)
            {
                var before = group.Apps;
                // A new list, because background tasks may be reading the old one.
                group.Apps = order.Select(t => ((TileInfo)t.Tag).App).ToList();
                bool iconChanged = !before.Take(4).SequenceEqual(group.Apps.Take(4));
                _onAppsReordered(group, iconChanged);
            }
        }

        private static Vector GetOffset(Grid tile)
        {
            var translate = ((TileInfo)tile.Tag).Translate;
            return new Vector(translate.X, translate.Y);
        }

        private static void SetOffset(Grid tile, Vector offset)
        {
            var translate = ((TileInfo)tile.Tag).Translate;
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.X = offset.X;
            translate.Y = offset.Y;
        }

        private static void AnimateOffset(Grid tile, Vector? from, Vector to)
        {
            var translate = ((TileInfo)tile.Tag).Translate;
            var duration = TimeSpan.FromMilliseconds(170);
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation { From = from?.X, To = to.X, Duration = duration, EasingFunction = EaseOut });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation { From = from?.Y, To = to.Y, Duration = duration, EasingFunction = EaseOut });
        }

        private static void AnimateScale(Grid tile, double to)
        {
            var scale = ((TileInfo)tile.Tag).Scale;
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }
    }
}
