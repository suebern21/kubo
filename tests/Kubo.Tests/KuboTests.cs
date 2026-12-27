using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using Kubo.Models;
using Kubo.Services;
using Kubo.UI;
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
        public void EditedConfigWithUnsafeIdsOrNullsIsRepaired()
        {
            File.WriteAllText(KuboConfig.ConfigPath, """
                {"Groups":[
                  {"Id":"..\\..\\evil","Name":null,"Layout":null,"AccentColor":null,"Apps":[null,{"Name":null,"Path":null}]},
                  {"Id":"ia","Name":"A"},
                  {"Id":"IA","Name":"B","Apps":null}]}
                """);

            var groups = KuboConfig.LoadOrCreateDefault().Groups;

            Assert.Equal(3, groups.Count);
            Assert.StartsWith("g_", groups[0].Id);
            Assert.Equal("ia", groups[1].Id);
            Assert.StartsWith("g_", groups[2].Id);
            Assert.NotNull(Assert.Single(groups[0].Apps).Path);
            Assert.True(File.Exists(IconForge.BuildGroupIcon(groups[0], KuboConfig.IconsDir)));
        }

        [Fact]
        public void BrieflyLockedConfigIsNotTreatedAsDamaged()
        {
            ConfigWith("Juegos").Save();
            var held = new FileStream(KuboConfig.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.None);
            using var release = new System.Threading.Timer(_ => held.Dispose(), null, 500, System.Threading.Timeout.Infinite);

            Assert.Equal("Juegos", Assert.Single(KuboConfig.LoadOrCreateDefault().Groups).Name);
            Assert.Empty(Directory.GetFiles(DataDir, "grupos.damaged-*.json"));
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
        public void BareProgramNameIgnoresTheCurrentDirectory()
        {
            string previous = Environment.CurrentDirectory;
            File.WriteAllText(Path.Combine(DataDir, "planted-tool.exe"), string.Empty);
            File.WriteAllText(Path.Combine(DataDir, "notepad.exe"), string.Empty);
            try
            {
                Environment.CurrentDirectory = DataDir;

                Assert.False(WindowService.LaunchAppEntry(new AppEntry { Path = "planted-tool.exe" }, out string? error));
                Assert.NotNull(error);
                Assert.False(WindowService.ResolveExecutablePath("notepad.exe").StartsWith(DataDir, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                Environment.CurrentDirectory = previous;
            }
        }

        [Theory]
        [InlineData("https://example.com/", "https://example.com/")]
        [InlineData("file://server/share/tool.exe", null)]
        public void InternetShortcutOnlyExposesNonFileLinks(string url, string? expected)
        {
            string path = Path.Combine(DataDir, "link.url");
            File.WriteAllText(path, $"[InternetShortcut]\nURL={url}\nIconFile=\\\\server\\share\\a.ico");

            var resolved = ShortcutService.ResolveFileOrShortcut(path);

            Assert.Equal(expected ?? path, resolved.TargetPath);
            Assert.Equal(string.Empty, resolved.IconPath);
        }

        [Fact]
        public void WebPageOnlyMatchesBrowserWindows()
        {
            var web = new AppEntry { Name = "YouTube", Path = "https://youtube.com", WindowTitleContains = "YouTube" };
            var editor = new RunningWindowInfo { ProcessName = "notepad", Title = "ideas YouTube.txt" };
            var browser = new RunningWindowInfo { ProcessName = "chrome", Title = "YouTube - Google Chrome" };

            Assert.Same(browser, WindowService.FindRunningWindow(web, new List<RunningWindowInfo> { editor, browser }));
        }

        [Theory]
        [InlineData("Raft", "steam://rungameid/648800", "javaw", "Minecraft 1.21.5", false)]
        [InlineData("Raft", "steam://rungameid/648800", "Raft", "Raft", true)]
        [InlineData("Overwatch®", "steam://rungameid/2357570", "game", "Overwatch® - Menu", true)]
        [InlineData("Meet", "https://meet.google.com", "chrome", "Meetup - Google Chrome", false)]
        [InlineData("Disney+", "https://disneyplus.com", "chrome", "Disney+ | Inicio", true)]
        public void TitleMustContainTheWholeName(string name, string path, string process, string title, bool expected)
        {
            var app = new AppEntry { Name = name, Path = path, WindowTitleContains = name };
            var window = new RunningWindowInfo { ProcessName = process, Title = title };

            Assert.Equal(expected, WindowService.FindRunningWindow(app, new List<RunningWindowInfo> { window }) != null);
        }

        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(60, 5, 1)]
        [InlineData(-500, 90, 2)]
        [InlineData(900, 900, 3)]
        public void DraggedIconGoesToTheNearestPlace(double x, double y, int expected)
        {
            var slots = new List<Point> { new(0, 0), new(100, 0), new(0, 100), new(100, 100) };

            Assert.Equal(expected, PopupWindow.NearestSlot(slots, new Point(x, y)));
        }

        [Theory]
        [InlineData("Appid: Kubo.TaskbarGroup.ia", true)]
        [InlineData("Appid: Kubo.TaskbarGroup.ia2", false)]
        [InlineData("", false)]
        public void TaskbarButtonMatchesTheWholeId(string automationId, bool expected) =>
            Assert.Equal(expected, WindowService.TaskbarButtonMatchesGroupExactId(
                new TaskbarButtonHit { AutomationId = automationId }, new GroupConfig { Id = "ia" }));

        [Fact]
        public void DamagedImageFallsBackToTheMosaic()
        {
            string image = Path.Combine(DataDir, "broken.png");
            File.WriteAllText(image, "not an image");
            var group = ConfigWith("Juegos").Groups[0];
            group.IconMode = "Image";
            group.CustomIconPath = image;

            Assert.NotNull(IconForge.LoadGroupPreviewImage(group));
            Assert.True(File.Exists(IconForge.BuildGroupIcon(group, KuboConfig.IconsDir)));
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
