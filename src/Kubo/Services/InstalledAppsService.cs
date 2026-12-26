using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Kubo.Models;
using Kubo.Native;
using Microsoft.Win32;

namespace Kubo.Services
{
    public sealed class DiscoveredApp
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string IconPath { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public string WindowTitleContains { get; set; } = string.Empty;
        public string Category { get; set; } = "MenuInicio";
        public bool IsSelected { get; set; }

        public AppEntry ToAppEntry(string badgeColor)
        {
            return new AppEntry
            {
                Name = Name,
                OriginalName = Name,
                Path = Path,
                Arguments = Arguments,
                ProcessName = ProcessName,
                WindowTitleContains = !string.IsNullOrWhiteSpace(WindowTitleContains)
                    ? WindowTitleContains
                    : ((Path.Contains("://") || Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) ? Name : string.Empty),
                CustomIconPath = IconPath,
                BadgeColor = badgeColor
            };
        }
    }

    public static class InstalledAppsService
    {
        private static readonly string[] IgnoredNameWords =
        {
            "uninstall", "desinstalar", "readme", "leeme", "help", "ayuda",
            "manual", "license", "licencia", "documentation", "documentacion",
            "release notes", "changelog", "check for updates", "update.exe"
        };

        private static readonly HashSet<string> IgnoredLocalDirs = new(StringComparer.OrdinalIgnoreCase)
        {
            "Temp", "Microsoft", "Packages", "CrashDumps", "D3DSCache", "Comms",
            "ConnectedDevicesPlatform", "Diagnostics", "ElevatedDiagnostics",
            "FontCache", "History", "IconCache", "Intel", "AMD", "NVIDIA",
            "Publishers", "Speech", "SquirrelTemp", "Windows", "Kubo", "NuGet", "npm-cache"
        };

        public static string NormalizeSearch(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var formD = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char c in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }
            return sb.ToString();
        }

        public static List<DiscoveredApp> ScanInstalledApps()
        {
            var found = new List<DiscoveredApp>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ScanOpenWindows(found, seenKeys);
            ScanShellAppsFolder(found, seenKeys);
            ScanFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Escritorio", recursive: false, found, seenKeys);
            ScanFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Escritorio", recursive: false, found, seenKeys);
            ScanFolder(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MenuInicio", recursive: true, found, seenKeys);
            ScanFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "MenuInicio", recursive: true, found, seenKeys);
            ScanLocalAppDataPrograms(found, seenKeys);
            ScanRegistryUninstall(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", found, seenKeys);
            ScanRegistryUninstall(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", found, seenKeys);
            ScanRegistryUninstall(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", found, seenKeys);

            return found
                .OrderBy(a => a.Category == "Abierto" ? 0 : (a.Category == "Escritorio" ? 1 : (a.Category == "AppsStore" ? 2 : 3)))
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void ScanOpenWindows(List<DiscoveredApp> found, HashSet<string> seenKeys)
        {
            foreach (var win in WindowService.GetOpenWindows(includeExePath: true))
            {
                if (string.IsNullOrWhiteSpace(win.Title)) continue;
                string cleanTitle = win.Title.Trim();
                if (cleanTitle.Equals("Program Manager", StringComparison.OrdinalIgnoreCase) ||
                    cleanTitle.Equals("Kubo", StringComparison.OrdinalIgnoreCase) ||
                    cleanTitle.StartsWith("Kubo Studio", StringComparison.OrdinalIgnoreCase))
                    continue;

                string proc = win.ProcessName.ToLowerInvariant();
                if (proc.Equals("explorer") || proc.Equals("textinputhost") || proc.Equals("shellexperiencehost"))
                    continue;

                if (string.IsNullOrWhiteSpace(win.ExecutablePath) || !File.Exists(win.ExecutablePath))
                    continue;

                string exeBase = Path.GetFileNameWithoutExtension(win.ExecutablePath);
                string appName = cleanTitle;
                if (cleanTitle.Length > 35 || cleanTitle.Contains(" - "))
                {
                    int dash = cleanTitle.LastIndexOf(" - ", StringComparison.Ordinal);
                    string tail = dash > 0 ? cleanTitle.Substring(dash + 3).Trim() : string.Empty;
                    appName = !string.IsNullOrWhiteSpace(tail) && tail.Length <= 28 ? tail : CleanDisplayName(exeBase);
                }

                string dedupKey = NormalizeSearch(appName) + "|" + win.ExecutablePath.ToLowerInvariant();
                if (seenKeys.Add(dedupKey))
                {
                    found.Add(new DiscoveredApp
                    {
                        Name = appName,
                        Path = win.ExecutablePath,
                        ProcessName = win.ProcessName,
                        Category = "Abierto"
                    });
                }
            }
        }

        private static void ScanShellAppsFolder(List<DiscoveredApp> found, HashSet<string> seenKeys)
        {
            NativeMethods.IShellItem? appsFolder = null;
            NativeMethods.IEnumShellItems? enumerator = null;
            IntPtr enumPtr = IntPtr.Zero;

            try
            {
                Guid folderId = NativeMethods.FOLDERID_AppsFolder;
                Guid iidItem = NativeMethods.IID_IShellItem;
                int hr = NativeMethods.SHGetKnownFolderItem(ref folderId, 0, IntPtr.Zero, ref iidItem, out appsFolder);
                if (hr != 0 || appsFolder == null) return;

                Guid bhid = NativeMethods.BHID_EnumItems;
                Guid iidEnum = NativeMethods.IID_IEnumShellItems;
                hr = appsFolder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out enumPtr);
                if (hr != 0 || enumPtr == IntPtr.Zero) return;

                enumerator = (NativeMethods.IEnumShellItems)Marshal.GetObjectForIUnknown(enumPtr);

                while (enumerator.Next(1, out var item, out uint fetched) == 0 && fetched == 1 && item != null)
                {
                    try
                    {
                        string name = GetShellItemDisplayName(item, NativeMethods.SIGDN_NORMALDISPLAY);
                        string relPath = GetShellItemDisplayName(item, NativeMethods.SIGDN_PARENTRELATIVEPARSING);

                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(relPath)) continue;
                        if (ShouldIgnoreName(name)) continue;

                        string launchPath;
                        string procName = string.Empty;
                        string category = "AppsStore";

                        if (File.Exists(relPath))
                        {
                            launchPath = relPath;
                            if (relPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                procName = Path.GetFileNameWithoutExtension(relPath);
                            category = "MenuInicio";
                        }
                        else
                        {
                            launchPath = $"shell:AppsFolder\\{relPath}";
                        }

                        string dedupKey = NormalizeSearch(name) + "|" + launchPath.ToLowerInvariant();
                        if (!seenKeys.Add(dedupKey)) continue;

                        found.Add(new DiscoveredApp
                        {
                            Name = name.Trim(),
                            Path = launchPath,
                            ProcessName = procName,
                            WindowTitleContains = name.Trim(),
                            Category = category
                        });
                    }
                    catch
                    {
                    }
                    finally
                    {
                        if (Marshal.IsComObject(item))
                            Marshal.ReleaseComObject(item);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (enumerator != null && Marshal.IsComObject(enumerator))
                    Marshal.ReleaseComObject(enumerator);
                if (enumPtr != IntPtr.Zero)
                    Marshal.Release(enumPtr);
                if (appsFolder != null && Marshal.IsComObject(appsFolder))
                    Marshal.ReleaseComObject(appsFolder);
            }
        }

        private static string GetShellItemDisplayName(NativeMethods.IShellItem item, uint sigdn)
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (item.GetDisplayName(sigdn, out ptr) == 0 && ptr != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(ptr) ?? string.Empty;
                }
            }
            catch
            {
            }
            finally
            {
                if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
            }
            return string.Empty;
        }

        private static void ScanLocalAppDataPrograms(List<DiscoveredApp> found, HashSet<string> seenKeys)
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData) || !Directory.Exists(localAppData)) return;

            string programsDir = Path.Combine(localAppData, "Programs");
            if (Directory.Exists(programsDir))
            {
                try
                {
                    foreach (string subDir in Directory.GetDirectories(programsDir))
                    {
                        AddExesFromFolder(subDir, found, seenKeys);
                    }
                    AddExesFromFolder(programsDir, found, seenKeys);
                }
                catch
                {
                }
            }

            try
            {
                foreach (string dir in Directory.GetDirectories(localAppData))
                {
                    string dirName = Path.GetFileName(dir);
                    if (IgnoredLocalDirs.Contains(dirName) || dirName.Equals("Programs", StringComparison.OrdinalIgnoreCase))
                        continue;

                    AddExesFromFolder(dir, found, seenKeys);
                }
            }
            catch
            {
            }
        }

        private static void AddExesFromFolder(string dir, List<DiscoveredApp> found, HashSet<string> seenKeys)
        {
            try
            {
                foreach (string exe in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
                {
                    string fileName = Path.GetFileNameWithoutExtension(exe);
                    if (ShouldIgnoreName(fileName) ||
                        fileName.Equals("Update", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Contains("unins", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Contains("squirrel", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Contains("helper", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string display = CleanDisplayName(fileName);
                    string dedupKey = NormalizeSearch(display) + "|" + exe.ToLowerInvariant();
                    if (!seenKeys.Add(dedupKey)) continue;

                    found.Add(new DiscoveredApp
                    {
                        Name = display,
                        Path = exe,
                        ProcessName = fileName,
                        Category = "MenuInicio"
                    });
                }
            }
            catch
            {
            }
        }

        private static void ScanFolder(string folderPath, string category, bool recursive, List<DiscoveredApp> found, HashSet<string> seenKeys)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return;

            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            IEnumerable<string> shortcutFiles;
            try
            {
                shortcutFiles = Directory.EnumerateFiles(folderPath, "*.*", option)
                    .Where(f => f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".url", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return;
            }

            foreach (string file in shortcutFiles)
            {
                try
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (ShouldIgnoreName(name)) continue;

                    var resolved = ShortcutService.ResolveFileOrShortcut(file);
                    if (string.IsNullOrWhiteSpace(resolved.TargetPath)) continue;

                    string targetLower = resolved.TargetPath.ToLowerInvariant();
                    if (targetLower.Contains("unins") || targetLower.EndsWith("msiexec.exe")) continue;

                    if (file.EndsWith(".url", StringComparison.OrdinalIgnoreCase) &&
                        (targetLower.StartsWith("http://") || targetLower.StartsWith("https://")))
                        continue;

                    string dedupKey = NormalizeSearch(resolved.Name) + "|" + resolved.TargetPath.ToLowerInvariant();
                    if (!seenKeys.Add(dedupKey)) continue;

                    string procName = resolved.TargetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetFileNameWithoutExtension(resolved.TargetPath)
                        : string.Empty;

                    found.Add(new DiscoveredApp
                    {
                        Name = resolved.Name,
                        Path = resolved.TargetPath,
                        Arguments = resolved.Arguments,
                        IconPath = resolved.IconPath,
                        ProcessName = procName,
                        Category = category
                    });
                }
                catch
                {
                }
            }
        }

        private static void ScanRegistryUninstall(RegistryKey rootKey, string subKeyPath, List<DiscoveredApp> found, HashSet<string> seenKeys)
        {
            try
            {
                using var key = rootKey.OpenSubKey(subKeyPath);
                if (key == null) return;

                foreach (string subName in key.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = key.OpenSubKey(subName);
                        if (appKey == null) continue;

                        object? sysObj = appKey.GetValue("SystemComponent");
                        if (sysObj is int sysInt && sysInt == 1) continue;

                        string? name = appKey.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(name) || ShouldIgnoreName(name)) continue;

                        string? iconPath = appKey.GetValue("DisplayIcon") as string;
                        string? installLoc = appKey.GetValue("InstallLocation") as string;

                        string exeTarget = string.Empty;
                        if (!string.IsNullOrWhiteSpace(iconPath))
                        {
                            string clean = iconPath.Split(',')[0].Trim().Trim('"');
                            if (File.Exists(clean) && clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                exeTarget = clean;
                        }

                        if (string.IsNullOrWhiteSpace(exeTarget) && !string.IsNullOrWhiteSpace(installLoc) && Directory.Exists(installLoc))
                        {
                            exeTarget = Directory.EnumerateFiles(installLoc, "*.exe", SearchOption.TopDirectoryOnly)
                                .FirstOrDefault(f => !f.ToLowerInvariant().Contains("unins") &&
                                                     !f.ToLowerInvariant().Contains("crash") &&
                                                     !f.ToLowerInvariant().Contains("update")) ?? string.Empty;
                        }

                        if (string.IsNullOrWhiteSpace(exeTarget) || !File.Exists(exeTarget)) continue;

                        string dedupKey = NormalizeSearch(name.Trim()) + "|" + exeTarget.ToLowerInvariant();
                        if (!seenKeys.Add(dedupKey)) continue;

                        found.Add(new DiscoveredApp
                        {
                            Name = name.Trim(),
                            Path = exeTarget,
                            ProcessName = Path.GetFileNameWithoutExtension(exeTarget),
                            Category = "MenuInicio"
                        });
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        private static bool ShouldIgnoreName(string name)
        {
            string lower = name.ToLowerInvariant();
            foreach (string word in IgnoredNameWords)
            {
                if (lower.Contains(word)) return true;
            }
            return false;
        }

        private static string CleanDisplayName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Programa";
            return char.ToUpperInvariant(raw[0]) + raw.Substring(1);
        }
    }
}
