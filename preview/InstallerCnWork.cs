#if !GLOBAL
using Dalamud;
using Dalamud.Configuration.Internal;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using EorzeaUi;
using EorzeaUi.Windows;

// 国服：插件安装器用卫月自己的窗口，要检查的是换了画法以后每一处都看得清、点得到。
internal static unsafe partial class CoreWork
{
    private static void Updating(PluginInstallerWindow installer, CoreWindows core, GameArt art, QuickSearch quick) { }
    private static void Waiting(PluginInstallerWindow installer) { }
    private static void Racing(PluginInstallerWindow installer) { }
    private static void InstallerWords(PluginInstallerWindow installer) { }
    private static void InstallerScenario(PluginInstallerWindow installer, CoreWindows core, Options options)
    {
        var config = Service<DalamudConfiguration>.Get();
        void Fit(float width, float height) { installer.Position = new(20, 20); installer.Size = new(width, height); installer.SizeCondition = ImGuiCond.Always; Idle(8); }
        void Open(Page page) { probe.Show(page); Idle(6); }
        config.PluginInstallerSidebarExpanded = true; Fit(820, 700);
        foreach (var (page, name) in new[] { (Page.Installed, "已安装"), (Page.Updatable, "可更新"), (Page.Collections, "方案"), (Page.Changelog, "更新日志"), (Page.Available, "全部插件"), (Page.Dev, "本地") })
        {
            Open(page);
            if (page == Page.Changelog) { SpinWait.SpinUntil(() => probe.ChangelogsLoaded, 3000); Idle(2); }
            Shot("国服-" + name);
        }
        foreach (var (name, enter, leave) in probe.Extra) { enter(); Idle(8); Shot("国服-" + name); if (leave is null) continue; Tap(leave); Idle(4); }

        // 详情的四个分页
        Open(Page.Installed); Tap("示例战斗统计"); Idle(30);
        foreach (var tab in new[] { "概览", "指令", "设置", "信息" }) { Tap(tab, tab == "设置" ? -1 : 0); Idle(6); Shot("国服-详情" + tab); }
        Tap("背包搜索"); Idle(8); Tap("概览"); Idle(6); Shot("国服-详情可更新"); Tap("聊天翻译"); Idle(8); Shot("国服-详情加载失败");
        Open(Page.Available); Tap("队伍招募筛选"); Idle(8); Shot("国服-详情未安装"); Open(Page.Installed);

        // 悬停、菜单和弹出层
        var row = TextAt("小地图增强"); for (var i = 0; i < 8; i++) Frame(row); Shot("国服-悬停行");
        var nav = TextAt("插件仓库"); for (var i = 0; i < 8; i++) Frame(nav); Shot("国服-悬停侧栏");
        Right(row.X, row.Y); Idle(3); Shot("国服-右键菜单"); Click(700, 690);
        Tap("默认"); Idle(4); Shot("国服-切换方案"); Click(700, 690);

        foreach (var (shift, name) in new[] { (-34f, "筛选"), (0f, "分组") })
        {
            var sort = TextAt("名称");
            Click(sort.X + 100 + shift, sort.Y);
            Shot("国服-菜单" + name);
            Click(700, 690);
        }

        // 正在下载、排队和失败
        probe.Start(Job.UpdateAll); Idle(130); Shot("国服-正在更新"); Tap("查看任务"); Idle(4); Shot("国服-任务列表"); Click(600, 300); probe.Rest(); Idle(40);

        probe.Search = "没有这个"; Idle(6); Shot("国服-搜索无结果"); probe.Search = "";
        config.PluginInstallerCompact = true; Idle(6); Shot("国服-紧凑"); config.PluginInstallerCompact = false;
        config.PluginInstallerSidebarExpanded = false; Idle(20); Shot("国服-收起侧栏"); Fit(480, 580); Shot("国服-最窄"); config.PluginInstallerSidebarExpanded = true;
        io.FontGlobalScale = 1.5f; Fit(1000, 740); Shot("国服-大字体"); io.FontGlobalScale = 1; Fit(820, 700);
        var plugins = Service<PluginManager>.Get(); var stuck = plugins.Repos[1];
        Set(stuck, "State", PluginRepositoryState.Fail); probe.Tell(); Idle(6); Shot("国服-仓库失败"); Set(stuck, "State", PluginRepositoryState.Success);
        Set(plugins, "SafeMode", true); probe.Tell(); Idle(6); Shot("国服-安全模式"); Set(plugins, "SafeMode", false); probe.Tell(); Idle(6);
    }
}
#endif
