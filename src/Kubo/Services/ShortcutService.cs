using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Kubo.Models;
using Kubo.Native;

namespace Kubo.Services
{
    public sealed class ResolvedShortcut
    {
        public string Name { get; set; } = string.Empty;
        public string TargetPath { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string IconPath { get; set; } = string.Empty;
    }

    public static class ShortcutService
    {
        private const uint STGM_READ = 0x00000000;
        private const uint STGM_READWRITE = 0x00000002;
        private const uint SLGP_RAWPATH = 0x0004;

        public static ResolvedShortcut ResolveFileOrShortcut(string filePath)
        {
            string displayName = Path.GetFileNameWithoutExtension(filePath);
            var info = new ResolvedShortcut
            {
                Name = displayName,
                TargetPath = filePath
            };

            if (filePath.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (string rawLine in File.ReadAllLines(filePath))
                    {
                        string line = rawLine.Trim();
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                        {
                            string url = line.Substring(4).Trim();
                            // file: links keep pointing at the .url so Windows still applies its own security checks.
                            if (!string.IsNullOrWhiteSpace(url) && !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                                info.TargetPath = url;
                        }
                        else if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                        {
                            string iconFile = line.Substring(9).Trim().Trim('"');
                            // Probing a network path would send the user's credentials to that server.
                            if (!iconFile.StartsWith(@"\\") && !iconFile.StartsWith("//") && File.Exists(iconFile))
                                info.IconPath = iconFile;
                        }
                    }
                }
                catch
                {
                }
                return info;
            }

            if (!filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return info;
            }

            object? linkObj = null;
            try
            {
                linkObj = new NativeMethods.ShellLinkCom();
                var link = (NativeMethods.IShellLinkW)linkObj;
                var persist = (IPersistFile)linkObj;

                persist.Load(filePath, (int)STGM_READ);

                var pathBuf = new StringBuilder(520);
                var argsBuf = new StringBuilder(1024);
                var iconBuf = new StringBuilder(520);

                link.GetPath(pathBuf, pathBuf.Capacity, IntPtr.Zero, SLGP_RAWPATH);
                link.GetArguments(argsBuf, argsBuf.Capacity);
                link.GetIconLocation(iconBuf, iconBuf.Capacity, out _);

                string target = Environment.ExpandEnvironmentVariables(pathBuf.ToString().Trim());
                string args = argsBuf.ToString().Trim();
                string iconLoc = Environment.ExpandEnvironmentVariables(iconBuf.ToString().Trim().Trim('"'));

                if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
                {
                    info.TargetPath = target;
                    info.Arguments = args;
                }

                if (!string.IsNullOrWhiteSpace(iconLoc) && File.Exists(iconLoc) &&
                    (iconLoc.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
                     iconLoc.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                     iconLoc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) &&
                    !iconLoc.Equals(info.TargetPath, StringComparison.OrdinalIgnoreCase))
                {
                    info.IconPath = iconLoc;
                }
            }
            catch
            {
            }
            finally
            {
                if (linkObj != null && Marshal.IsComObject(linkObj))
                    Marshal.FinalReleaseComObject(linkObj);
            }

            return info;
        }

        public static string GetShortcutPath(GroupConfig group, IEnumerable<GroupConfig> allGroups)
        {
            string name = SanitizeFileName(group.Name);
            bool nameTaken = allGroups
                .TakeWhile(g => g != group)
                .Any(g => SanitizeFileName(g.Name).Equals(name, StringComparison.OrdinalIgnoreCase));
            return Path.Combine(KuboConfig.ShortcutsDir, nameTaken ? $"{name} ({group.Id}).lnk" : $"{name}.lnk");
        }

        // False when the shortcut is missing, opens another folder, or targets a Kubo.exe that was moved or deleted.
        public static bool IsGroupShortcutValid(string shortcutPath, string groupId) =>
            File.Exists(shortcutPath) &&
            ResolveFileOrShortcut(shortcutPath).Arguments.Equals(BuildGroupArguments(groupId), StringComparison.OrdinalIgnoreCase);

        private static string BuildGroupArguments(string groupId) => $"--group \"{groupId}\"";

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return string.IsNullOrWhiteSpace(name) ? "Carpeta" : name;
        }

        public static void CreateGroupShortcut(string shortcutPath, string exePath, string groupId, string iconPath)
        {
            object? linkObj = null;
            try
            {
                linkObj = new NativeMethods.ShellLinkCom();
                var link = (NativeMethods.IShellLinkW)linkObj;
                var persist = (IPersistFile)linkObj;

                link.SetPath(exePath);
                link.SetArguments(BuildGroupArguments(groupId));
                link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? string.Empty);
                link.SetDescription($"Kubo: {groupId}");
                if (File.Exists(iconPath))
                {
                    link.SetIconLocation(iconPath, 0);
                }

                persist.Save(shortcutPath, true);
            }
            finally
            {
                if (linkObj != null && Marshal.IsComObject(linkObj))
                    Marshal.FinalReleaseComObject(linkObj);
            }

            TrySetAppUserModelId(shortcutPath, $"Kubo.TaskbarGroup.{groupId}");
        }

        public static bool SyncPinnedTaskbarShortcutIcon(
            string groupId,
            string groupName,
            string exePath,
            string newIconPath,
            bool notifyShellIfChanged)
        {
            if (string.IsNullOrWhiteSpace(groupId) || !File.Exists(newIconPath)) return false;

            string pinnedDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");

            if (!Directory.Exists(pinnedDir)) return false;

            bool updatedAny = false;
            string expectedArgToken = BuildGroupArguments(groupId);
            string expectedArgAlt = $"--group {groupId}";

            try
            {
                foreach (string lnkPath in Directory.GetFiles(pinnedDir, "*.lnk"))
                {
                    object? linkObj = null;
                    try
                    {
                        linkObj = new NativeMethods.ShellLinkCom();
                        var link = (NativeMethods.IShellLinkW)linkObj;
                        var persist = (IPersistFile)linkObj;

                        persist.Load(lnkPath, (int)STGM_READWRITE);

                        var targetBuf = new StringBuilder(520);
                        var argsBuf = new StringBuilder(520);
                        var iconBuf = new StringBuilder(520);

                        link.GetPath(targetBuf, targetBuf.Capacity, IntPtr.Zero, SLGP_RAWPATH);
                        link.GetArguments(argsBuf, argsBuf.Capacity);
                        link.GetIconLocation(iconBuf, iconBuf.Capacity, out int iconIndex);

                        string target = targetBuf.ToString();
                        string args = argsBuf.ToString();
                        string currentIcon = iconBuf.ToString();
                        string lnkName = Path.GetFileNameWithoutExtension(lnkPath);

                        bool isKuboTarget = target.EndsWith("Kubo.exe", StringComparison.OrdinalIgnoreCase);
                        bool matchesGroup =
                            args.Contains(expectedArgToken, StringComparison.OrdinalIgnoreCase) ||
                            args.Equals(expectedArgAlt, StringComparison.OrdinalIgnoreCase) ||
                            (isKuboTarget && !args.Contains("--group", StringComparison.OrdinalIgnoreCase) && lnkName.Equals(groupName, StringComparison.OrdinalIgnoreCase));

                        if (!matchesGroup || !isKuboTarget) continue;

                        bool iconChanged = !currentIcon.Equals(newIconPath, StringComparison.OrdinalIgnoreCase) || iconIndex != 0;
                        bool targetChanged = !target.Equals(exePath, StringComparison.OrdinalIgnoreCase);

                        if (iconChanged || targetChanged)
                        {
                            link.SetPath(exePath);
                            link.SetArguments(BuildGroupArguments(groupId));
                            link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? string.Empty);
                            link.SetIconLocation(newIconPath, 0);
                            persist.Save(lnkPath, true);

                            Marshal.FinalReleaseComObject(linkObj);
                            linkObj = null;

                            TrySetAppUserModelId(lnkPath, $"Kubo.TaskbarGroup.{groupId}");

                            try { File.SetLastWriteTimeUtc(lnkPath, DateTime.UtcNow); } catch { }
                            NativeMethods.SHChangeNotify(NativeMethods.SHCNE_UPDATEITEM, NativeMethods.SHCNF_PATHW | NativeMethods.SHCNF_FLUSH, lnkPath, null);
                            updatedAny = true;
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        if (linkObj != null && Marshal.IsComObject(linkObj))
                            Marshal.FinalReleaseComObject(linkObj);
                    }
                }
            }
            catch
            {
            }

            if (updatedAny && notifyShellIfChanged)
            {
                try
                {
                    NativeMethods.SHChangeNotify(NativeMethods.SHCNE_UPDATEDIR, NativeMethods.SHCNF_PATHW | NativeMethods.SHCNF_FLUSH, pinnedDir, null);
                    NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST | NativeMethods.SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
                    NativeMethods.SendMessageTimeout(new IntPtr(0xFFFF), NativeMethods.WM_SETTINGCHANGE, IntPtr.Zero, "ShellState", NativeMethods.SMTO_ABORTIFHUNG, 150, out _);
                }
                catch
                {
                }
            }

            return updatedAny;
        }

        private static void TrySetAppUserModelId(string shortcutPath, string appUserModelId)
        {
            try
            {
                Guid iid = NativeMethods.IID_IPropertyStore;
                NativeMethods.SHGetPropertyStoreFromParsingName(shortcutPath, IntPtr.Zero, 2, ref iid, out var store);

                var key = NativeMethods.PKEY_AppUserModel_ID;

                var pv = new NativeMethods.PROPVARIANT
                {
                    vt = 31,
                    ptr = Marshal.StringToCoTaskMemUni(appUserModelId)
                };

                try
                {
                    store.SetValue(ref key, ref pv);
                    store.Commit();
                }
                finally
                {
                    NativeMethods.PropVariantClear(ref pv);
                    Marshal.FinalReleaseComObject(store);
                }
            }
            catch
            {
            }
        }
    }
}
