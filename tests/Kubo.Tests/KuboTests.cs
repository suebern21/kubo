using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Kubo.Models;
using Kubo.Services;
using Xunit;

namespace Kubo.Tests
{
    public sealed class KuboTests : IDisposable
    {
        private static readonly string DataDir = Path.Combine(Path.GetTempPath(), "KuboTests-" + Guid.NewGuid().ToString("N"));

        // Runs before KuboConfig reads the variable, so the user's real folders are never touched.
        [ModuleInitializer]
        internal static void IsolateUserData() => Environment.SetEnvironmentVariable("KUBO_DATA_DIR", DataDir);

        public KuboTests()
        {
            Assert.Equal(DataDir, KuboConfig.DataDir);
            Directory.CreateDirectory(KuboConfig.ShortcutsDir);
        }

        public void Dispose() => Directory.Delete(DataDir, recursive: true);

        private static KuboConfig ConfigWith(params string[] names)
        {
            var config = new KuboConfig();
            foreach (string name in names)
            {
                config.Groups.Add(new GroupConfig { Id = "g_" + config.Groups.Count, Name = name });
            }
            return config;
        }

        [Fact]
        public void DamagedConfigIsSetAsideAndRecoveredFromBackup()
        {
            var config = ConfigWith("Juegos");
            config.Save();
            config.Save();
            File.WriteAllText(KuboConfig.ConfigPath, "{ \"Groups\": [ {");

            var recovered = KuboConfig.LoadOrCreateDefault();

            Assert.Equal("Juegos", Assert.Single(recovered.Groups).Name);
            Assert.Single(Directory.GetFiles(DataDir, "grupos.damaged-*.json"));
            Assert.Equal("Juegos", Assert.Single(KuboConfig.LoadOrCreateDefault().Groups).Name);
        }

        [Fact]
        public void DamagedConfigWithoutBackupKeepsTheOriginalFile()
        {
            File.WriteAllText(KuboConfig.ConfigPath, "not json");

            Assert.NotEmpty(KuboConfig.LoadOrCreateDefault().Groups);

            string damaged = Assert.Single(Directory.GetFiles(DataDir, "grupos.damaged-*.json"));
            Assert.Equal("not json", File.ReadAllText(damaged));
        }

        [Fact]
        public void FoldersWithTheSameNameGetDifferentShortcuts()
        {
            var groups = ConfigWith("Juegos", "juegos", "A/B").Groups;

            Assert.Equal("Juegos.lnk", Path.GetFileName(ShortcutService.GetShortcutPath(groups[0], groups)));
            Assert.Equal("juegos (g_1).lnk", Path.GetFileName(ShortcutService.GetShortcutPath(groups[1], groups)));
            Assert.Equal("A_B.lnk", Path.GetFileName(ShortcutService.GetShortcutPath(groups[2], groups)));
        }

        [Fact]
        public void ShortcutIsInvalidWhenKuboMovedOrItOpensAnotherFolder()
        {
            string exe = Path.Combine(DataDir, "Kubo.exe");
            string link = Path.Combine(KuboConfig.ShortcutsDir, "Juegos.lnk");
            File.WriteAllText(exe, string.Empty);
            ShortcutService.CreateGroupShortcut(link, exe, "g_0", string.Empty);

            Assert.True(ShortcutService.IsGroupShortcutValid(link, "g_0"));
            Assert.False(ShortcutService.IsGroupShortcutValid(link, "g_1"));

            File.Delete(exe);
            Assert.False(ShortcutService.IsGroupShortcutValid(link, "g_0"));
        }

        [Fact]
        public void PackagedAppMatchesByIdentityNotByBrowserTitle()
        {
            var claude = new AppEntry { Name = "Claude", Path = @"shell:AppsFolder\Claude_abc!Claude", WindowTitleContains = "Claude" };
            var tab = new RunningWindowInfo { ProcessName = "chrome", Title = "Claude - Google Chrome", AppUserModelId = "Chrome" };
            var app = new RunningWindowInfo { ProcessName = "claude", Title = "Claude", AppUserModelId = "Claude_abc!Claude" };

            Assert.Null(WindowService.FindRunningWindow(claude, new List<RunningWindowInfo> { tab }));
            Assert.Same(app, WindowService.FindRunningWindow(claude, new List<RunningWindowInfo> { tab, app }));
        }

        [Fact]
        public void GroupIconContainsEverySize()
        {
            var group = ConfigWith("Juegos").Groups[0];
            group.Apps.Add(new AppEntry { Name = "X", Path = "missing.exe" });

            byte[] ico = File.ReadAllBytes(IconForge.BuildGroupIcon(group, KuboConfig.IconsDir));

            Assert.Equal(5, BitConverter.ToInt16(ico, 4));
        }
    }
}
