#if !GLOBAL
using System.Numerics;
using Dalamud;
using Dalamud.Configuration.Internal;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using EorzeaUi;
using EorzeaUi.Hosted;
using EorzeaUi.Windows;

// 国服：插件安装器用卫月自己的窗口，要检查的是换了画法以后每一处都看得清、点得到。
internal static unsafe partial class CoreWork
{
    // 托管的窗口出错时怎么退回，以及他以后改了内部结构还能不能用
    private static void Updating(PluginInstallerWindow installer, CoreWindows core, GameArt art, QuickSearch quick)
    {
        bool Ours() => !system.Windows.Contains(installer);
        int Others() => system.Windows.Count(x => x is RelayWindow) - (Ours() ? 1 : 0);
        var restore = probe.Remember();
        probe.Show(Page.Installed);
        Idle(6);

        // 他那边的窗口画不出来：先重试，一直失败才把这一个换回原版，其余窗口不受影响
        core.Update(false);
        var told = 0;
        var mine = new CoreWindows(kit, _ => told++);
        mine.Update(true);
        Idle(4);
        Console.WriteLine($"换上以后标题栏有快捷搜索按钮={installer.TitleBarButtons.Count == 1}（应为 True）");
        probe.Break(true);
        for (var i = 0; i < 5; i++)
        {
            Idle(2);
            Thread.Sleep(510);
        }
        probe.Break(false);
        mine.Update(true);
        Idle(4);
        Console.WriteLine($"一直失败后换回: 还换着={Ours()}（应为 False），报告 {told} 次，其余仍是新排版的窗口 {Others()} 个（应为 6）");
        mine.Update(false);
        Console.WriteLine($"关掉后标题栏按钮也收回={installer.TitleBarButtons.Count == 0}（应为 True）");

        // 绘制函数表只在画安装器时换掉，画完必须和原来一样
        var before = Table();
        core.Update(true);
        Idle(4);
        Console.WriteLine($"画完后函数表还原={before.SequenceEqual(Table())}（应为 True）");

        Renamed(art);
        Crashing(art);
        restore();
        Idle(6);
    }

    private static nint[] Table()
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var table = typeof(ImGui).GetField("funcTable", any)!.GetValue(null)!;
        var start = (nint*)System.Reflection.Pointer.Unbox((System.Reflection.Pointer)table.GetType().GetField("_vtable", any)!.GetValue(table)!);
        return new Span<nint>(start, (int)table.GetType().GetProperty("Length")!.GetValue(table)!).ToArray();
    }

    // 假设他把颜色全改了名字：认不出来的照原样画，文字一个都不能少
    private static void Renamed(GameArt art)
    {
        string Words() => string.Join("|", texts.Select(x => x.Text).Where(x => x.Length > 1).Distinct().Order()); // 深色按钮上的字带阴影，会画两遍
        Idle(4);
        var usual = Words();
        var painter = (HostPainter)kit.Host.Painter;
        var palette = typeof(HostPainter).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Select(x => x.GetValue(painter)).OfType<HostPalette>().Single();
        var named = (System.Collections.IDictionary)typeof(HostPalette).GetField("named", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(palette)!;
        var kept = named.Keys.Cast<object>().Select(x => (Key: x, Value: named[x])).ToList();
        named.Clear();
        Idle(4);
        Shot("国服-颜色全改了名");
        Console.WriteLine($"颜色全改名后文字一样多={usual == Words()}（应为 True）");
        foreach (var item in kept) named.Add(item.Key, item.Value);
        Idle(2);
    }

    // 换画法的代码出错：只报告一次，窗口继续用他原来的样子
    private static void Crashing(GameArt art)
    {
        var reports = 0;
        var host = new HostSkin(() => System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>().First(x => x.ModuleName == "cimgui.dll").BaseAddress, art, () => throw new InvalidOperationException("测试用的错误"), _ => reports++);
        var other = new PlainWindow();
        var draw = host.Wrap(other);
        var window = new RelayWindow(other, draw, _ => { }) { IsOpen = true };
        system.AddWindow(window);
        Idle(6);
        Console.WriteLine($"换画法出错: 报告 {reports} 次（应为 1），内容还在={Has("放大的标题")}（应为 True）");
        system.RemoveWindow(window);
        Idle(2);
    }

    private sealed class PlainWindow() : Dalamud.Interface.Windowing.Window("出错的窗口")
    {
        public override void Draw() => ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize() * 1.25f, ImGui.GetCursorScreenPos(), 0xFF000000, "放大的标题");
    }

    // 安装器里打开快捷搜索的地方：标题栏上，收起按钮的左边
    private static Vector2 SearchEntry(PluginInstallerWindow installer) => new(installer.Position!.Value.X + installer.Size!.Value.X - 60, installer.Position.Value.Y + 14);

    // 国服的进度写在窗口底部，不弹对话框；期间还能继续点别的
    private static void Waiting(PluginInstallerWindow installer)
    {
        var restore = probe.Remember();
        probe.Show(Page.Installed);
        probe.Start(Job.UpdateAll);
        Idle(130);
        Console.WriteLine($"正在更新时底部有任务栏={Has("查看任务")}（应为 True）");
        Tap("插件仓库");
        Console.WriteLine($"更新期间还能换页={probe.Opened}（应为 Management）");
        probe.Finish();
        Idle(60);
        Console.WriteLine($"做完后任务栏收起={!Has("查看任务")}（应为 True）");
        restore();
        probe.Rest();
        Idle(6);
    }

    // 后台一直在换插件列表时，画面不能停、不能出错
    private static void Racing(PluginInstallerWindow installer)
    {
        var manager = Service<PluginManager>.Get();
        var restore = probe.Remember();
        long frames = 0;
        long last = -1;
        var stuck = 0;
        var stop = false;
        using var alarm = new Timer(_ =>
        {
            var now = Interlocked.Read(ref frames);
            stuck = now == last ? stuck + 1 : 0;
            last = now;
            if (stuck < 4 || Volatile.Read(ref stop)) return;
            Console.WriteLine($"卡死: 更新途中画到第 {now} 帧后画面停住");
            Console.Out.Flush();
            Environment.Exit(5);
        }, null, 1000, 1000);
        var notified = 0;
        var worker = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                probe.Change(manager);
                notified++;
                Thread.Sleep(1);
            }
        }) { IsBackground = true };
        worker.Start();
        foreach (var page in new[] { Page.Installed, Page.Updatable, Page.Available, Page.Collections, Page.Changelog })
        {
            probe.Show(page);
            probe.Start(Job.UpdateAll);
            for (var i = 0; i < 100; i++)
            {
                Idle(1);
                Interlocked.Increment(ref frames);
            }
        }
        Volatile.Write(ref stop, true);
        worker.Join();
        Console.WriteLine($"更新途中不卡死: 画了 {frames} 帧，后台换了 {notified} 次列表");
        probe.Rest();
        restore();
        Idle(20);
    }

    // 他的窗口只有中文，这里看换了字体和画法以后有没有切断、相叠
    private static void InstallerWords(PluginInstallerWindow installer)
    {
        Service<DalamudConfiguration>.Get().PluginInstallerSidebarExpanded = true;
        (installer.Position, installer.Size, installer.SizeCondition) = (new(20, 20), new(820, 700), ImGuiCond.Always);
        foreach (var (page, name) in new[] { (Page.Installed, "已安装"), (Page.Available, "全部插件"), (Page.Collections, "方案"), (Page.Changelog, "更新日志") })
        {
            probe.Show(page);
            Idle(8);
            Look("安装器-" + name);
        }
        probe.Show(Page.Installed);
        Idle(6);
        installer.IsOpen = false;
    }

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
