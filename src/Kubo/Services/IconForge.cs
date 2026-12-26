using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kubo.Models;
using Kubo.Native;

namespace Kubo.Services
{
    public static class IconForge
    {
        private static readonly ConcurrentDictionary<string, ImageSource> _wpfIconCache =
            new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        private const long MaxImagePixels = 100_000_000;

        private static readonly int[] MultiResIcoSizes = { 16, 24, 32, 48, 256 };

        public static void ClearCache()
        {
            _wpfIconCache.Clear();
        }

        public static void PruneCacheKeeping(IEnumerable<AppEntry> activeApps)
        {
            var keepKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in activeApps)
            {
                keepKeys.Add(BuildCacheKey(app));
            }

            foreach (var key in _wpfIconCache.Keys)
            {
                if (!keepKeys.Contains(key))
                {
                    _wpfIconCache.TryRemove(key, out _);
                }
            }
        }

        private static string BuildCacheKey(AppEntry app) =>
            $"{app.Path}|{app.CustomIconPath}|{app.Name}|{app.BadgeColor}";

        public static ImageSource? LoadThumbnailSource(string imagePath, int targetSize = 96)
        {
            string resolved = KuboConfig.ResolveImagePath(imagePath);
            if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
                return null;

            try
            {
                if (resolved.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    using var bmp = LoadImageFile(resolved);
                    using var scaled = ResizeHighQuality(bmp, targetSize, targetSize);
                    return BitmapToWpfSource(scaled);
                }

                byte[] bytes = File.ReadAllBytes(resolved);
                using var ms = new MemoryStream(bytes);
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = targetSize;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch
            {
                return null;
            }
        }

        // Reads through memory so the user's image file is never left locked.
        private static Bitmap LoadImageFile(string path)
        {
            using var ms = new MemoryStream(File.ReadAllBytes(path));
            if (path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                using var ico = new Icon(ms, 256, 256);
                return ico.ToBitmap();
            }

            // Shrinking while drawing avoids a second full-size copy of large photos.
            using var img = System.Drawing.Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: false);
            if ((long)img.Width * img.Height > MaxImagePixels)
                throw new InvalidDataException($"Imagen demasiado grande: {img.Width}x{img.Height}");

            double scale = Math.Min(1.0, 512.0 / Math.Min(img.Width, img.Height));
            int width = Math.Clamp((int)(img.Width * scale), 1, 4096);
            int height = Math.Clamp((int)(img.Height * scale), 1, 4096);
            var result = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(result);
            ConfigureHighQuality(g);
            g.DrawImage(img, new Rectangle(0, 0, width, height));
            return result;
        }

        public static string BuildGroupIcon(GroupConfig group, string iconsDir)
        {
            Directory.CreateDirectory(iconsDir);

            string outputIco = Path.Combine(iconsDir, $"{group.Id}_v{group.IconVersion}.ico");

            using var masterCanvas = RenderGroupCanvas256(group);
            SaveMultiResolutionIco(masterCanvas, outputIco);

            try
            {
                foreach (var old in Directory.GetFiles(iconsDir, $"{group.Id}_v*.ico"))
                {
                    if (!old.Equals(outputIco, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(old); } catch { }
                    }
                }
            }
            catch
            {
            }

            return outputIco;
        }

        public static ImageSource LoadGroupPreviewImage(GroupConfig group)
        {
            using var masterCanvas = RenderGroupCanvas256(group);
            using var preview = ResizeHighQuality(masterCanvas, 72, 72);
            return BitmapToWpfSource(preview);
        }

        private static Bitmap RenderGroupCanvas256(GroupConfig group)
        {
            var canvas = new Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(canvas);
            ConfigureHighQuality(g);
            g.Clear(System.Drawing.Color.Transparent);

            string resolvedImg = KuboConfig.ResolveImagePath(group.CustomIconPath);
            bool useImage = group.IconMode.Equals("Image", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(resolvedImg) &&
                            File.Exists(resolvedImg);

            if (useImage)
            {
                try
                {
                    DrawCustomImageSmooth(g, resolvedImg, new Rectangle(8, 8, 240, 240), 54);
                    return canvas;
                }
                catch (Exception ex)
                {
                    KuboConfig.LogError($"IconForge.RenderGroupCanvas256({Path.GetFileName(resolvedImg)})", ex);
                    g.Clear(System.Drawing.Color.Transparent);
                }
            }

            DrawMosaic256(g, group);
            return canvas;
        }

        private static void ConfigureHighQuality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
        }

        private static void DrawRoundedBitmapSmooth(Graphics g, Bitmap source, Rectangle destRect, int radius)
        {
            using var resized = ResizeHighQuality(source, destRect.Width, destRect.Height);
            using var path = CreateRoundedRect(destRect, radius);
            using var brush = new TextureBrush(resized, WrapMode.Clamp);
            brush.TranslateTransform(destRect.X, destRect.Y);
            g.FillPath(brush, path);
        }

        private static void DrawCustomImageSmooth(Graphics g, string imagePath, Rectangle destRect, int radius)
        {
            using var srcBmp = LoadImageFile(imagePath);
            if (imagePath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                using var scaled = ResizeHighQuality(srcBmp, destRect.Width, destRect.Height);
                g.DrawImage(scaled, destRect);
                return;
            }

            DrawRoundedBitmapSmooth(g, srcBmp, destRect, radius);
        }

        private static void DrawMosaic256(Graphics g, GroupConfig group)
        {
            var outerRect = new Rectangle(10, 10, 236, 236);
            using (var bgPath = CreateRoundedRect(outerRect, 56))
            using (var bgBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                outerRect,
                System.Drawing.Color.FromArgb(242, 34, 38, 52),
                System.Drawing.Color.FromArgb(245, 22, 24, 34),
                LinearGradientMode.Vertical))
            using (var borderPen = new System.Drawing.Pen(ParseDrawingColor(group.AccentColor, 225), 6f))
            {
                borderPen.LineJoin = LineJoin.Round;
                g.FillPath(bgBrush, bgPath);
                g.DrawPath(borderPen, bgPath);
            }

            int count = Math.Min(group.Apps.Count, 4);
            if (count == 0) return;

            var slots = GetMosaicSlots256(count);
            for (int i = 0; i < count; i++)
            {
                var app = group.Apps[i];
                var rect = slots[i];
                using var appBmp = GetAppBitmap(app, 128);
                using var scaled = ResizeHighQuality(appBmp, rect.Width, rect.Height);
                g.DrawImage(scaled, rect);
            }
        }

        private static Rectangle[] GetMosaicSlots256(int count)
        {
            return count switch
            {
                1 => new[] { new Rectangle(64, 64, 128, 128) },
                2 => new[] { new Rectangle(34, 84, 88, 88), new Rectangle(134, 84, 88, 88) },
                3 => new[] { new Rectangle(84, 34, 88, 88), new Rectangle(34, 134, 88, 88), new Rectangle(134, 134, 88, 88) },
                _ => new[]
                {
                    new Rectangle(36, 36, 84, 84),
                    new Rectangle(136, 36, 84, 84),
                    new Rectangle(36, 136, 84, 84),
                    new Rectangle(136, 136, 84, 84)
                }
            };
        }

        private static Bitmap GetAppBitmap(AppEntry app, int size)
        {
            try
            {
                string customIcon = KuboConfig.ResolveImagePath(app.CustomIconPath);
                if (!string.IsNullOrWhiteSpace(customIcon) && File.Exists(customIcon))
                {
                    if (customIcon.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    {
                        using var icoBmp = LoadImageFile(customIcon);
                        return ResizeHighQuality(icoBmp, size, size);
                    }
                    if (customIcon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        var hdExe = ExtractHighResIconBitmap(customIcon, size);
                        if (hdExe != null) return hdExe;
                    }
                    else
                    {
                        using var customBmp = LoadImageFile(customIcon);
                        var rounded = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using var rg = Graphics.FromImage(rounded);
                        ConfigureHighQuality(rg);
                        rg.Clear(System.Drawing.Color.Transparent);
                        DrawRoundedBitmapSmooth(rg, customBmp, new Rectangle(0, 0, size, size), size / 4);
                        return rounded;
                    }
                }

                if (app.Path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
                {
                    var storeBmp = ExtractShellItemTopDownArgb(app.Path, size);
                    if (storeBmp != null) return storeBmp;
                }

                string resolved = WindowService.ResolveExecutablePath(app.Path);
                if (File.Exists(resolved))
                {
                    var hdBmp = ExtractHighResIconBitmap(resolved, size);
                    if (hdBmp != null) return hdBmp;
                }
            }
            catch
            {
            }

            var fallback = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(fallback);
            ConfigureHighQuality(g);
            g.Clear(System.Drawing.Color.Transparent);

            using var badgePath = CreateRoundedRect(new Rectangle(2, 2, size - 4, size - 4), size / 4);
            using var brush = new SolidBrush(ParseDrawingColor(app.BadgeColor, 255));
            g.FillPath(brush, badgePath);

            string letter = string.IsNullOrWhiteSpace(app.Name) ? "?" : app.Name.Substring(0, 1).ToUpperInvariant();
            using var font = new Font("Segoe UI", size * 0.44f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.DrawString(letter, font, System.Drawing.Brushes.White, new RectangleF(0, 0, size, size), sf);

            return fallback;
        }

        public static ImageSource GetWpfAppIcon(AppEntry app)
        {
            if (_wpfIconCache.Count > 160)
            {
                _wpfIconCache.Clear();
            }

            string cacheKey = BuildCacheKey(app);
            return _wpfIconCache.GetOrAdd(cacheKey, _ => LoadWpfAppIconUncached(app));
        }

        private static ImageSource LoadWpfAppIconUncached(AppEntry app)
        {
            try
            {
                using var hdBmp = GetAppBitmap(app, 64);
                return BitmapToWpfSource(hdBmp);
            }
            catch
            {
                using var fallback = new Bitmap(48, 48, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                return BitmapToWpfSource(fallback);
            }
        }

        private static Bitmap? ExtractHighResIconBitmap(string filePath, int targetSize)
        {
            var shellHd = ExtractShellItemTopDownArgb(filePath, Math.Max(64, targetSize));
            if (shellHd != null)
            {
                if (shellHd.Width == targetSize && shellHd.Height == targetSize) return shellHd;
                var scaled = ResizeHighQuality(shellHd, targetSize, targetSize);
                shellHd.Dispose();
                return scaled;
            }

            using var ico = ExtractClassicShellIcon(filePath);
            if (ico != null)
            {
                using var icoBmp = ico.ToBitmap();
                return ResizeHighQuality(icoBmp, targetSize, targetSize);
            }
            return null;
        }

        private static Bitmap? ExtractShellItemTopDownArgb(string path, int size)
        {
            NativeMethods.IShellItemImageFactory? factory = null;
            IntPtr hbm = IntPtr.Zero;
            IntPtr hdc = IntPtr.Zero;
            try
            {
                Guid iid = NativeMethods.IID_IShellItemImageFactory;
                int hr = NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
                if (hr != 0 || factory == null) return null;

                int flags = path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) ? 0x00 : 0x04;
                int hrImg = factory.GetImage(new NativeMethods.SIZE { cx = size, cy = size }, flags, out hbm);
                if (hrImg != 0 || hbm == IntPtr.Zero)
                {
                    hrImg = factory.GetImage(new NativeMethods.SIZE { cx = size, cy = size }, 0x00, out hbm);
                }
                if (hrImg != 0 || hbm == IntPtr.Zero) return null;

                if (NativeMethods.GetObject(hbm, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bm) == 0 ||
                    bm.bmWidth <= 0 || bm.bmHeight <= 0)
                {
                    return null;
                }

                int w = bm.bmWidth;
                int h = bm.bmHeight;

                var bmi = new NativeMethods.BITMAPINFO
                {
                    bmiHeader = new NativeMethods.BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                        biWidth = w,
                        biHeight = -h,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    }
                };

                byte[] pixels = new byte[w * h * 4];
                hdc = NativeMethods.GetDC(IntPtr.Zero);
                int lines = NativeMethods.GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bmi, 0);
                if (lines == 0) return null;

                bool hasAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    if (pixels[i] != 0)
                    {
                        hasAlpha = true;
                        break;
                    }
                }
                if (!hasAlpha) return null;

                var result = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var lockData = result.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        byte a = pixels[i + 3];
                        if (a == 0)
                        {
                            pixels[i] = 0;
                            pixels[i + 1] = 0;
                            pixels[i + 2] = 0;
                        }
                        else if (a < 255)
                        {
                            int b = pixels[i];
                            int gVal = pixels[i + 1];
                            int r = pixels[i + 2];
                            if (b <= a && gVal <= a && r <= a)
                            {
                                pixels[i] = (byte)Math.Min(255, (b * 255 + (a / 2)) / a);
                                pixels[i + 1] = (byte)Math.Min(255, (gVal * 255 + (a / 2)) / a);
                                pixels[i + 2] = (byte)Math.Min(255, (r * 255 + (a / 2)) / a);
                            }
                        }
                    }

                    Marshal.Copy(pixels, 0, lockData.Scan0, pixels.Length);
                }
                finally
                {
                    result.UnlockBits(lockData);
                }

                return result;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hdc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
                if (hbm != IntPtr.Zero) NativeMethods.DeleteObject(hbm);
                if (factory != null && Marshal.IsComObject(factory))
                    Marshal.ReleaseComObject(factory);
            }
        }

        private static Bitmap ResizeHighQuality(Bitmap source, int width, int height)
        {
            var dest = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            dest.SetResolution(source.HorizontalResolution, source.VerticalResolution);

            using var g = Graphics.FromImage(dest);
            ConfigureHighQuality(g);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.Clear(System.Drawing.Color.Transparent);

            using var wrapMode = new ImageAttributes();
            wrapMode.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrapMode);

            return dest;
        }

        private static ImageSource BitmapToWpfSource(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            var rect = new Rectangle(0, 0, w, h);
            var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                wb.WritePixels(new Int32Rect(0, 0, w, h), data.Scan0, data.Stride * h, data.Stride);
                wb.Freeze();
                return wb;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static Icon? ExtractClassicShellIcon(string path)
        {
            try
            {
                var shfi = new NativeMethods.SHFILEINFO();
                IntPtr res = NativeMethods.SHGetFileInfo(
                    path, 0, ref shfi, (uint)Marshal.SizeOf(shfi),
                    NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);
                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        using var temp = Icon.FromHandle(shfi.hIcon);
                        return (Icon)temp.Clone();
                    }
                    finally
                    {
                        NativeMethods.DestroyIcon(shfi.hIcon);
                    }
                }
            }
            catch
            {
            }

            try
            {
                return Icon.ExtractAssociatedIcon(path);
            }
            catch
            {
                return null;
            }
        }

        private static void SaveMultiResolutionIco(Bitmap master256, string outputPath)
        {
            var frames = new List<(int Dim, byte[] PngBytes)>();
            foreach (int sz in MultiResIcoSizes)
            {
                using var resized = sz == master256.Width ? new Bitmap(master256) : ResizeHighQuality(master256, sz, sz);
                using var ms = new MemoryStream();
                resized.Save(ms, ImageFormat.Png);
                frames.Add((sz, ms.ToArray()));
            }

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);

            bw.Write((short)0);
            bw.Write((short)1);
            bw.Write((short)frames.Count);

            int offset = 6 + (16 * frames.Count);
            foreach (var frame in frames)
            {
                bw.Write(frame.Dim >= 256 ? (byte)0 : (byte)frame.Dim);
                bw.Write(frame.Dim >= 256 ? (byte)0 : (byte)frame.Dim);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((short)1);
                bw.Write((short)32);
                bw.Write(frame.PngBytes.Length);
                bw.Write(offset);
                offset += frame.PngBytes.Length;
            }

            foreach (var frame in frames)
            {
                bw.Write(frame.PngBytes);
            }
        }

        private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static System.Drawing.Color ParseDrawingColor(string hex, int alpha)
        {
            try
            {
                var c = ColorTranslator.FromHtml(hex);
                return System.Drawing.Color.FromArgb(alpha, c.R, c.G, c.B);
            }
            catch
            {
                return System.Drawing.Color.FromArgb(alpha, 139, 92, 246);
            }
        }
    }
}
