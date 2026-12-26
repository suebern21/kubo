using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Kubo.Services;

namespace Kubo.Models
{
    public class KuboConfig
    {
        private static readonly string[] AllowedImageExts = { ".png", ".jpg", ".jpeg", ".ico", ".bmp" };
        private static readonly object _saveLock = new object();
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public bool HoverToOpen { get; set; } = true;
        public int HoverDelayMs { get; set; } = 150;
        public bool KeepVisibleInAltTab { get; set; } = true;
        public bool AutoCloseOnLeave { get; set; } = true;
        public bool ShowLabels { get; set; } = true;
        public List<string> RecentColors { get; set; } = new List<string>();
        public List<GroupConfig> Groups { get; set; } = new List<GroupConfig>();

        // KUBO_DATA_DIR keeps tests and development runs away from the user's real folders.
        private static readonly string? CustomDataDir = Environment.GetEnvironmentVariable("KUBO_DATA_DIR");

        public static bool UsesCustomDataDir => !string.IsNullOrWhiteSpace(CustomDataDir);

        public static string DataDir { get; } = UsesCustomDataDir
            ? Path.GetFullPath(CustomDataDir!)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kubo");

        public static string ConfigPath => Path.Combine(DataDir, "grupos.json");
        public static string BackupPath => Path.Combine(DataDir, "grupos.bak.json");
        public static string IconsDir => Path.Combine(DataDir, "Icons");
        public static string SavedImagesDir => Path.Combine(DataDir, "SavedImages");
        public static string ShortcutsDir => Path.Combine(DataDir, "Shortcuts");
        public static string ErrorLogPath => Path.Combine(DataDir, "error.log");

        public void AddRecentColor(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return;
            string norm = hex.Trim().ToUpperInvariant();
            if (!norm.StartsWith("#")) norm = "#" + norm;
            if (norm.Length != 7) return;

            RecentColors.RemoveAll(c => c.Equals(norm, StringComparison.OrdinalIgnoreCase));
            RecentColors.Insert(0, norm);
            if (RecentColors.Count > 10)
            {
                RecentColors = RecentColors.Take(10).ToList();
            }
        }

        public static string ResolveImagePath(string? storedPath)
        {
            if (string.IsNullOrWhiteSpace(storedPath)) return string.Empty;
            if (Path.IsPathRooted(storedPath)) return storedPath;
            return Path.Combine(SavedImagesDir, storedPath);
        }

        public static string ToStoredImagePath(string? fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return string.Empty;
            try
            {
                if (!Path.IsPathRooted(fullPath)) return fullPath;
                string normalized = Path.GetFullPath(fullPath);
                string savedRoot = Path.GetFullPath(SavedImagesDir);
                if (!savedRoot.EndsWith(Path.DirectorySeparatorChar))
                    savedRoot += Path.DirectorySeparatorChar;

                if (normalized.StartsWith(savedRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFileName(normalized);
                }
                return normalized;
            }
            catch
            {
                return fullPath;
            }
        }

        private static void MigrateLegacyPortableDataIfNeeded()
        {
            try
            {
                if (File.Exists(ConfigPath)) return;

                string legacyBase = AppContext.BaseDirectory;
                string legacyConfig = Path.Combine(legacyBase, "grupos.json");
                if (!File.Exists(legacyConfig)) return;

                Directory.CreateDirectory(DataDir);
                Directory.CreateDirectory(SavedImagesDir);

                string legacyImages = Path.Combine(legacyBase, "SavedImages");
                if (Directory.Exists(legacyImages))
                {
                    foreach (string img in Directory.EnumerateFiles(legacyImages))
                    {
                        try
                        {
                            string dest = Path.Combine(SavedImagesDir, Path.GetFileName(img));
                            if (!File.Exists(dest))
                                File.Copy(img, dest, overwrite: false);
                        }
                        catch
                        {
                        }
                    }
                }

                string json = File.ReadAllText(legacyConfig);
                if (!string.IsNullOrWhiteSpace(legacyImages))
                {
                    string escapedOld = JsonSerializer.Serialize(legacyImages).Trim('"');
                    string escapedNew = JsonSerializer.Serialize(SavedImagesDir).Trim('"');
                    json = json.Replace(escapedOld, escapedNew, StringComparison.OrdinalIgnoreCase);
                }

                File.WriteAllText(ConfigPath, json);
            }
            catch
            {
            }
        }

        public static KuboConfig LoadOrCreateDefault()
        {
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(IconsDir);
            Directory.CreateDirectory(SavedImagesDir);
            Directory.CreateDirectory(ShortcutsDir);

            MigrateLegacyPortableDataIfNeeded();

            if (!File.Exists(ConfigPath))
            {
                var sample = CreateDefaultConfig();
                sample.Save();
                return sample;
            }

            var cfg = TryRead(ConfigPath);
            if (cfg == null)
            {
                // Set the unreadable file aside so the recovered config never overwrites the user's folders.
                string damagedPath = Path.Combine(DataDir, $"grupos.damaged-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                try
                {
                    File.Move(ConfigPath, damagedPath, overwrite: true);
                }
                catch (Exception ex)
                {
                    LogError("KuboConfig.PreserveDamagedConfig", ex);
                }

                cfg = TryRead(BackupPath) is { Groups.Count: > 0 } backup ? backup : CreateDefaultConfig();
                NormalizeEntries(cfg);
                cfg.Save();
                return cfg;
            }

            if (cfg.Groups.Count == 0)
            {
                var def = CreateDefaultConfig();
                def.Save();
                return def;
            }

            if (NormalizeEntries(cfg))
            {
                cfg.Save();
            }
            return cfg;
        }

        private static KuboConfig? TryRead(string path)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    var cfg = JsonSerializer.Deserialize<KuboConfig>(File.ReadAllText(path), JsonOptions);
                    cfg?.Groups?.RemoveAll(g => g == null);
                    return cfg?.Groups == null ? null : cfg;
                }
                catch (IOException) when (attempt < 15 && File.Exists(path))
                {
                    // Briefly locked by an antivirus or backup tool, not damaged.
                    Thread.Sleep(200);
                }
                catch (Exception ex)
                {
                    LogError($"KuboConfig.TryRead({Path.GetFileName(path)})", ex);
                    return null;
                }
            }
        }

        private static bool NormalizeEntries(KuboConfig cfg)
        {
            cfg.RecentColors ??= new List<string>();
            bool normalizedPaths = false;
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var g in cfg.Groups)
            {
                // The id becomes a file name and a command-line argument, so an edited one must not escape either.
                if (string.IsNullOrWhiteSpace(g.Id) || g.Id.Length > 64 ||
                    g.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !seenIds.Add(g.Id))
                {
                    g.Id = "g_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    seenIds.Add(g.Id);
                    normalizedPaths = true;
                }

                g.Name ??= "Mi Carpeta";
                g.AccentColor ??= "#8B5CF6";
                g.Layout ??= "Grid";
                g.PositionMode ??= "FixedIcon";
                g.CustomIconPath ??= string.Empty;
                g.Apps ??= new List<AppEntry>();
                g.Apps.RemoveAll(a => a == null);
                if (string.IsNullOrWhiteSpace(g.GlassMode) ||
                    g.GlassMode.Equals("AcrylicDark", StringComparison.OrdinalIgnoreCase) ||
                    g.GlassMode.Equals("AcrylicWin11", StringComparison.OrdinalIgnoreCase) ||
                    g.GlassMode.Equals("Mica", StringComparison.OrdinalIgnoreCase))
                {
                    g.GlassMode = "GlassDark";
                }
                else if (g.GlassMode.Equals("AcrylicLight", StringComparison.OrdinalIgnoreCase))
                {
                    g.GlassMode = "GlassLight";
                }

                string storedGroupImg = ToStoredImagePath(g.CustomIconPath);
                if (!string.Equals(storedGroupImg, g.CustomIconPath, StringComparison.Ordinal))
                {
                    g.CustomIconPath = storedGroupImg;
                    normalizedPaths = true;
                }

                string resolvedGroupImg = ResolveImagePath(g.CustomIconPath);
                if (string.IsNullOrWhiteSpace(g.IconMode))
                {
                    g.IconMode = !string.IsNullOrWhiteSpace(resolvedGroupImg) && File.Exists(resolvedGroupImg)
                        ? "Image"
                        : "Mosaic";
                }

                g.ShowLabels = cfg.ShowLabels;

                foreach (var app in g.Apps)
                {
                    app.Name ??= "App";
                    app.Path ??= string.Empty;
                    app.Arguments ??= string.Empty;
                    app.ProcessName ??= string.Empty;
                    app.WindowTitleContains ??= string.Empty;
                    app.CustomIconPath ??= string.Empty;
                    app.BadgeColor ??= "#6366F1";
                    if (string.IsNullOrWhiteSpace(app.OriginalName))
                    {
                        app.OriginalName = app.Name;
                    }

                    string storedAppImg = ToStoredImagePath(app.CustomIconPath);
                    if (!string.Equals(storedAppImg, app.CustomIconPath, StringComparison.Ordinal))
                    {
                        app.CustomIconPath = storedAppImg;
                        normalizedPaths = true;
                    }
                }

                g.Transparency = Math.Clamp(g.Transparency, 0, 92);
            }

            return normalizedPaths;
        }

        public static List<string> GetSavedImages()
        {
            Directory.CreateDirectory(SavedImagesDir);
            try
            {
                return Directory.EnumerateFiles(SavedImagesDir)
                    .Where(f => AllowedImageExts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        public static string SavePersistentImage(string sourcePath, string? fallbackPrefix = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return ToStoredImagePath(sourcePath);

            try
            {
                Directory.CreateDirectory(SavedImagesDir);

                string fullSource = Path.GetFullPath(sourcePath);
                string fullDir = Path.GetFullPath(SavedImagesDir);
                if (!fullDir.EndsWith(Path.DirectorySeparatorChar))
                    fullDir += Path.DirectorySeparatorChar;

                if (fullSource.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileName(fullSource);

                long sourceSize = new FileInfo(fullSource).Length;
                string? sourceHash = null;

                foreach (string existing in GetSavedImages())
                {
                    try
                    {
                        if (new FileInfo(existing).Length != sourceSize) continue;
                        sourceHash ??= ComputeFileHash(fullSource);
                        if (!string.IsNullOrEmpty(sourceHash) && ComputeFileHash(existing) == sourceHash)
                        {
                            return Path.GetFileName(existing);
                        }
                    }
                    catch
                    {
                    }
                }

                string ext = Path.GetExtension(fullSource);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".png";

                string rawName = Path.GetFileNameWithoutExtension(fullSource);
                if (string.IsNullOrWhiteSpace(rawName))
                    rawName = string.IsNullOrWhiteSpace(fallbackPrefix) ? "imagen" : fallbackPrefix;

                string safeBase = SanitizeImageName(rawName);
                string destPath = Path.Combine(SavedImagesDir, safeBase + ext);
                int counter = 2;
                while (File.Exists(destPath))
                {
                    destPath = Path.Combine(SavedImagesDir, $"{safeBase}_{counter}{ext}");
                    counter++;
                }

                File.Copy(fullSource, destPath, overwrite: false);
                return Path.GetFileName(destPath);
            }
            catch
            {
                return ToStoredImagePath(sourcePath);
            }
        }

        public static string SanitizeImageName(string rawName)
        {
            string safe = string.Concat(rawName.Split(Path.GetInvalidFileNameChars())).Trim();
            if (string.IsNullOrWhiteSpace(safe)) safe = "imagen";
            if (safe.Length > 48) safe = safe.Substring(0, 48).Trim();
            return safe;
        }

        public string? RenameSavedImage(string oldPath, string newNameWithoutExt)
        {
            string resolvedOld = ResolveImagePath(oldPath);
            if (string.IsNullOrWhiteSpace(resolvedOld) || !File.Exists(resolvedOld))
                return null;

            string fullOld = Path.GetFullPath(resolvedOld);
            string ext = Path.GetExtension(fullOld);
            string safeNew = SanitizeImageName(newNameWithoutExt);
            string dir = Path.GetDirectoryName(fullOld) ?? SavedImagesDir;
            string destPath = Path.Combine(dir, safeNew + ext);

            if (destPath.Equals(fullOld, StringComparison.OrdinalIgnoreCase))
                return fullOld;

            int counter = 2;
            while (File.Exists(destPath))
            {
                destPath = Path.Combine(dir, $"{safeNew}_{counter}{ext}");
                counter++;
            }

            try
            {
                File.Move(fullOld, destPath);
            }
            catch
            {
                return null;
            }

            string storedDest = ToStoredImagePath(destPath);
            bool modified = false;
            foreach (var g in Groups)
            {
                if (MatchesPath(g.CustomIconPath, fullOld))
                {
                    g.CustomIconPath = storedDest;
                    modified = true;
                }

                foreach (var app in g.Apps)
                {
                    if (MatchesPath(app.CustomIconPath, fullOld))
                    {
                        app.CustomIconPath = storedDest;
                        modified = true;
                    }
                }
            }

            if (modified)
            {
                Save();
            }

            return destPath;
        }

        public bool CleanupDeletedImage(string deletedPath)
        {
            string resolved = ResolveImagePath(deletedPath);
            if (string.IsNullOrWhiteSpace(resolved)) return false;

            string fullDeleted = Path.GetFullPath(resolved);
            bool modified = false;

            foreach (var g in Groups)
            {
                if (MatchesPath(g.CustomIconPath, fullDeleted))
                {
                    g.CustomIconPath = string.Empty;
                    g.IconMode = "Mosaic";
                    g.IconVersion++;
                    modified = true;
                }

                foreach (var app in g.Apps)
                {
                    if (MatchesPath(app.CustomIconPath, fullDeleted))
                    {
                        app.CustomIconPath = string.Empty;
                        g.IconVersion++;
                        modified = true;
                    }
                }
            }

            if (modified)
            {
                Save();
            }
            return modified;
        }

        private static bool MatchesPath(string? storedPath, string fullTargetPath)
        {
            if (string.IsNullOrWhiteSpace(storedPath)) return false;
            try
            {
                string resolved = ResolveImagePath(storedPath);
                return Path.GetFullPath(resolved).Equals(fullTargetPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string ComputeFileHash(string path)
        {
            try
            {
                using var sha = SHA256.Create();
                using var stream = File.OpenRead(path);
                return Convert.ToHexString(sha.ComputeHash(stream));
            }
            catch
            {
                return string.Empty;
            }
        }

        public void Save()
        {
            lock (_saveLock)
            {
                try
                {
                    Directory.CreateDirectory(DataDir);
                    string tmp = ConfigPath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
                    if (File.Exists(ConfigPath))
                    {
                        File.Replace(tmp, ConfigPath, BackupPath);
                    }
                    else
                    {
                        File.Move(tmp, ConfigPath);
                    }
                }
                catch (Exception ex)
                {
                    LogError("KuboConfig.Save", ex);
                }
            }
        }

        public static void LogError(string context, Exception? ex)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                if (new FileInfo(ErrorLogPath) is { Exists: true, Length: > 1_000_000 })
                {
                    File.Move(ErrorLogPath, ErrorLogPath + ".old", overwrite: true);
                }
                string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}: {ex}{Environment.NewLine}";
                File.AppendAllText(ErrorLogPath, entry);
            }
            catch
            {
            }
        }

        private static KuboConfig CreateDefaultConfig()
        {
            string edgePath = WindowService.ResolveExecutablePath("msedge.exe");
            string notepadPath = WindowService.ResolveExecutablePath("notepad.exe");
            string calcPath = WindowService.ResolveExecutablePath("calc.exe");
            string paintPath = WindowService.ResolveExecutablePath("mspaint.exe");

            return new KuboConfig
            {
                HoverToOpen = true,
                HoverDelayMs = 150,
                KeepVisibleInAltTab = true,
                AutoCloseOnLeave = true,
                ShowLabels = true,
                RecentColors = new List<string> { "#8B5CF6", "#3B82F6", "#10B981", "#EC4899" },
                Groups = new List<GroupConfig>
                {
                    new GroupConfig
                    {
                        Id = "utilidades",
                        Name = "Utilidades",
                        AccentColor = "#8B5CF6",
                        Layout = "Grid",
                        GlassMode = "System",
                        Transparency = 20,
                        PositionMode = "FixedIcon",
                        HideFromTaskbarWhenOpen = true,
                        ShowLabels = true,
                        IconMode = "Mosaic",
                        CustomIconPath = string.Empty,
                        Apps = new List<AppEntry>
                        {
                            new AppEntry
                            {
                                Name = "Microsoft Edge",
                                OriginalName = "Microsoft Edge",
                                Path = edgePath,
                                ProcessName = "msedge",
                                BadgeColor = "#0EA5E9"
                            },
                            new AppEntry
                            {
                                Name = "Bloc de Notas",
                                OriginalName = "Bloc de Notas",
                                Path = notepadPath,
                                ProcessName = "notepad",
                                BadgeColor = "#38BDF8"
                            },
                            new AppEntry
                            {
                                Name = "Calculadora",
                                OriginalName = "Calculadora",
                                Path = calcPath,
                                ProcessName = "CalculatorApp",
                                BadgeColor = "#8B5CF6"
                            },
                            new AppEntry
                            {
                                Name = "Paint",
                                OriginalName = "Paint",
                                Path = paintPath,
                                ProcessName = "mspaint",
                                BadgeColor = "#10B981"
                            }
                        }
                    }
                }
            };
        }
    }

    public class GroupConfig
    {
        public string Id { get; set; } = "grupo";
        public string Name { get; set; } = "Mi Carpeta";
        public string AccentColor { get; set; } = "#8B5CF6";
        public string Layout { get; set; } = "Grid";
        public string GlassMode { get; set; } = "System";
        public int Transparency { get; set; } = 20;
        public string PositionMode { get; set; } = "FixedIcon";
        public bool HideFromTaskbarWhenOpen { get; set; } = true;
        public double? SavedAnchorCenterX { get; set; }
        public double? SavedAnchorLeft { get; set; }
        public double? SavedAnchorTop { get; set; }
        public double? SavedAnchorWidth { get; set; }
        public double? SavedAnchorHeight { get; set; }
        public bool ShowLabels { get; set; } = true;
        public string IconMode { get; set; } = "Mosaic";
        public string CustomIconPath { get; set; } = string.Empty;
        public int IconVersion { get; set; } = 1;
        public List<AppEntry> Apps { get; set; } = new List<AppEntry>();
    }

    public class AppEntry
    {
        public string Name { get; set; } = "App";
        public string OriginalName { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public string WindowTitleContains { get; set; } = string.Empty;
        public string CustomIconPath { get; set; } = string.Empty;
        public string BadgeColor { get; set; } = "#6366F1";
    }
}
