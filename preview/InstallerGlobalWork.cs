#if GLOBAL
using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Internal.Windows.Settings;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.ManagedFontAtlas.Internals;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.IoC.Internal;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Dalamud.Plugin.Ipc.Internal;
using Dalamud.Storage.Assets;
using Dalamud.Utility;
using EorzeaUi;
using EorzeaUi.Hosted;
using EorzeaUi.Windows;

// 国际服：插件安装器由我们重新排版，要检查的是排版、操作和更新途中会不会卡死。
internal static unsafe partial class CoreWork
{
    // 更新插件时，旧的那份会先被释放。以前这一瞬间报一次错就整套换回原版，要重启才能恢复
    private static void Updating(PluginInstallerWindow installer, CoreWindows core, GameArt art, QuickSearch quick)
    {
        // 只看安装器自己；出错的只有它，其余窗口应当一直是新排版
        bool Ours() => !system.Windows.Contains(installer);
        int Others() => system.Windows.Count(x => x is RelayWindow) - (Ours() ? 1 : 0);
        var restore = probe.Remember();
        probe.Show(Page.Available); Idle(6); Shot("可更新-分组收起");
        probe.Show(Page.Installed); Idle(6); Shot("可更新-列表");
        var plugin = probe.Updatable; Tap(plugin.Name); Shot("可更新-选中");
        Set(plugin, "disposed", true); Idle(8); Shot("可更新-更新中"); Console.WriteLine($"更新中: 仍是新窗口={Ours()}，写着处理中={Has("处理中")}"); Set(plugin, "disposed", false); Idle(4);
        Console.WriteLine($"更新完: 仍是新窗口={Ours()}，写着处理中={Has("处理中")}");
        // 偶发的错误先重试；一直失败才换回原版，关掉再打开就能恢复
        core.Update(false); var told = 0; var mine = new CoreWindows(kit, _ => told++); mine.Update(true); Idle(4);
        probe.Break(true); Idle(4); Console.WriteLine($"偶发错误时重试: 仍是新窗口={Ours()}，写着正在刷新={Has("正在刷新……")}"); probe.Break(false);
        Thread.Sleep(550); Idle(4); mine.Update(true); Console.WriteLine($"重试之后: 仍是新窗口={Ours()}，写着正在刷新={Has("正在刷新……")}，报告 {told} 次");
        probe.Break(true); for (var i = 0; i < 5; i++) { Idle(2); Thread.Sleep(510); } probe.Break(false);
        mine.Update(true); Idle(4); Console.WriteLine($"一直失败后换回: 仍是新窗口={Ours()}，报告 {told} 次，其余仍是新排版的窗口 {Others()} 个（应为 6）");
        mine.Update(false); mine.Update(true); Idle(4); Console.WriteLine($"关掉再打开后换回: 仍是新窗口={Ours()}，其余 {Others()} 个"); mine.Update(false); Console.WriteLine($"关掉后还是新排版的窗口 {system.Windows.Count(x => x is RelayWindow)} 个（应为 0）"); core.Update(true);
        restore(); Idle(6);
    }

    // 安装器里打开快捷搜索的地方：边栏第二行
    private static Vector2 SearchEntry(PluginInstallerWindow installer) => TextAt("快捷搜索");

    // 停用、更新时的等待对话框
    private static void Waiting(PluginInstallerWindow installer)
    {
        installer.IsOpen = true; installer.Position = new(20, 20); installer.Size = new(1140, 760); Idle(6); var restore = probe.Remember(); Service<DalamudConfiguration>.Get().ReduceMotions = false;
        void Run(Job job, string name, int frames)
        {
            probe.Start(job); Idle(frames); Console.WriteLine($"{name}: 对话框={Has("正在停用插件") || Has("正在更新插件")}"); Shot("等待-" + name);
            var before = probe.Opened; if (frames > 12) { Tap(LastGroup); Console.WriteLine("  期间点左侧没有反应=" + (before == probe.Opened)); }
            probe.Finish(); Idle(3); Console.WriteLine($"  刚结束时对话框={Has("正在停用插件") || Has("正在更新插件")}"); Idle(60); Console.WriteLine($"  之后对话框={Has("正在停用插件") || Has("正在更新插件")}");
        }
        Run(Job.Disable, "很快就完成", 6);
        Run(Job.Disable, "停用", 40);
        Run(Job.UpdateAll, "全部更新", 48);
        restore(); probe.Rest(); Idle(6); Service<DalamudConfiguration>.Get().ReduceMotions = true;
    }

    // 更新插件时，后台线程先占住插件列表的锁，再通知安装器换列表，那一步要用安装器的锁。画面这边正占着安装器的锁，
    // 所以绘制途中只要等一下插件列表的锁，两边就互相等下去，游戏卡死（国际服 0.8.0.0 及以前会这样）。
    private static void Racing(PluginInstallerWindow installer)
    {
        var manager = Service<PluginManager>.Get(); var restore = probe.Remember(); long drawn = 0, last = -1; var stuck = 0; var stop = false;
        using var alarm = new Timer(_ =>
        {
            var now = Interlocked.Read(ref drawn); stuck = now == last ? stuck + 1 : 0; last = now;
            // 真的卡死时主线程再也不会回来，只能在这里报告并结束
            if (stuck >= 4 && !Volatile.Read(ref stop)) { Console.WriteLine($"卡死: 更新途中画到第 {now} 帧后画面停住"); Console.Out.Flush(); Environment.Exit(5); }
        }, null, 1000, 1000);
        installer.IsOpen = true; probe.Start(Job.Update);
        int notified = 0, retried = 0;
        var worker = new Thread(() => { while (!Volatile.Read(ref stop)) { probe.Change(manager); notified++; Thread.Sleep(1); } }) { IsBackground = true }; worker.Start();
        // 合集编辑页是卫月原来的代码，每个插件都要取一次列表。底部的“更新插件”在这一页也能点。
        var owner = Service<ProfileManager>.Get(); var config = Service<DalamudConfiguration>.Get(); var enabled = config.ProfilesEnabled; config.ProfilesEnabled = true; config.ProfilesHasSeenTutorial = true;
        var sample = owner.AddNewProfile(); foreach (var entry in Probe.Wanted(owner).Take(6)) sample.modelV1.Plugins.Add(entry); var edited = sample.Guid;
        void Edit(bool on) => probe.Edit(on ? edited : null);
        foreach (var way in new[] { Job.Update, Job.UpdateAll, Job.Install })
        {
            probe.Show(way == Job.UpdateAll ? Page.Installed : Page.Available); probe.Start(way);
            for (var i = 0; i < 160; i++) { Idle(1); Interlocked.Increment(ref drawn); if (Has("正在刷新……")) retried++; }
        }
        Console.WriteLine($"更新途中整个窗口变成“正在刷新”: {retried} 帧（应为 0）");
        probe.Show(Page.Collections); Edit(true); var edits = 0;
        for (var i = 0; i < 120; i++) { Idle(1); Interlocked.Increment(ref drawn); if (Has("背包搜索")) edits++; }
        Console.WriteLine($"更新途中合集编辑页: 120 帧里有 {edits} 帧画出了插件"); Edit(false);
        Volatile.Write(ref stop, true); worker.Join(); Console.WriteLine($"更新途中不卡死: 画了 {drawn} 帧，后台换了 {notified} 次列表");

        // 插件列表一直被占着时，逐页看画面会不会停下来等。更新时会停在哪一页由用户决定，每一页都要能画。
        void Held(string name)
        {
            using var held = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); var waited = false;
            var holder = new Thread(() => { using (manager.GetSyncScope()) { held.Set(); waited = !release.Wait(700); } }) { IsBackground = true }; holder.Start(); held.Wait();
            Idle(3); release.Set(); holder.Join(); Console.WriteLine($"列表被占着时 {name}: {(waited ? "画面在等" : "照常画")}");
        }
        foreach (var (page, name) in new[] { (Page.Installed, "已安装"), (Page.Updatable, "可更新"), (Page.Collections, "合集"), (Page.Available, "所有插件"), (Page.Changelog, "更新日志") })
        {
            probe.Show(page); probe.Rest(); Idle(50); Held(name);
            probe.Start(Job.UpdateAll); Idle(20); Held(name + "，正在更新");
        }
        probe.Show(Page.Collections); probe.Rest(); Edit(true); Idle(60); Held("合集编辑");
        Idle(4); Console.WriteLine($"平时合集编辑页画出了插件={Has("背包搜索")}"); Shot("合集编辑"); Edit(false);
        owner.profiles.Remove(sample); config.SavedProfiles?.Remove(sample.Model); config.ProfilesEnabled = enabled;
        probe.Rest(); restore(); Idle(60);
    }

    // 国服在卫月设置里有分组开关，国际服没有，只有我们自己的
    // 画面上有没有分组标题
    private static bool Headed() => texts.Any(x => x.Text.StartsWith("来自 ") || x.Text == "本机的开发版");

    // 搜索框右端的小叉，在排序下拉框的左边
    private static Vector2 Cross()
    {
        var sort = texts.First(x => x.Text is "名称" or "匹配度" or "搜索匹配度" || x.Text.StartsWith("Sort") || x.Text == PluginInstallerWindow.Locs.SortBy_Alphabetical || x.Text == PluginInstallerWindow.Locs.SortBy_SearchScore);
        return new(sort.At.X - ImGui.CalcTextSize(sort.Text).X * .5f - 21 - 8 - 14, sort.At.Y);
    }

    private static void Type(string text)
    {
        foreach (var letter in text)
        {
            io.AddInputCharacter(letter);
            Frame(Away);
        }
        Idle();
    }

    // 已安装列表的排序、搜索框的小叉、默认不分组
    private static void Listing(PluginInstallerWindow installer, CoreWindows core, Options options)
    {
        var config = Service<DalamudConfiguration>.Get();
        probe.Show(Page.Installed);
        options.Grouped = new Options().Grouped;
        Idle(6);
        Console.WriteLine($"新装时有分组标题={Headed()}（应为 False）");
        Shot("列表-不分组");

        // 重现真实的先后：插件还没启动完，卫月就排好了序，之后才变成已启动，而且不再通知
        var restore = probe.Remember();
        probe.SortByState();
        var names = probe.Installed.Select(x => x.Manifest.Name).ToList();
        var late = probe.Installed.First(x => x.State == PluginState.Unloaded);
        var name = late.Manifest.Name;
        string Shown() => string.Join(" ", texts.Where(x => names.Contains(x.Text)).OrderBy(x => x.At.Y).Select(x => x.Text));
        probe.Resort();
        Idle(6);
        Console.WriteLine($"启动前: {Shown()}");
        var wanted = Probe.Wanted(Service<ProfileManager>.Get()).First(x => x.InternalName == late.InternalName);
        wanted.IsEnabled = true;
        probe.Tell();
        // 启用的过程中先不动，做完才换位置
        probe.Start(Job.Update);
        Turn(late, PluginState.Loaded);
        Idle(6);
        Console.WriteLine($"启用还没做完时: {Shown()}");
        core.Update(false);
        Idle(2);
        core.Update(true);
        Idle(6);
        Console.WriteLine($"还没做完就第一次显示: {Shown()}");
        probe.Rest();
        Idle(6);
        Console.WriteLine($"“{name}”启动后: {Shown()}");
        config.PinnedPluginInternalName.Add(late.InternalName);
        probe.Tell();
        Idle(3);
        Console.WriteLine($"置顶后第一个是它={Shown().StartsWith(name)}（应为 True）");
        config.PinnedPluginInternalName.Clear();
        Turn(late, PluginState.Unloaded);
        wanted.IsEnabled = false;
        probe.Tell();
        Idle(6);
        Console.WriteLine($"停用后: {Shown()}");
        restore();
        probe.Resort();
        Idle();

        // 搜索框和小叉
        var cross = Cross();
        Click(cross.X - 200, cross.Y);
        Type("战斗");
        Console.WriteLine($"打字后搜索=“{probe.Search}”");
        Shot("搜索-有叉");
        Click(cross.X, cross.Y);
        Console.WriteLine($"点叉后搜索=“{probe.Search}”（应为空）");
        Type("图");
        Console.WriteLine($"不点输入框接着打字=“{probe.Search}”（应为 图）");
        // 正在输入时 ImGui 用的是自己的缓冲，要先离开输入框，换进去的长文字才算数
        Press(ImGuiKey.Escape);
        Click(20 + 1140 - 60, 760);
        probe.Search = string.Concat(Enumerable.Repeat("名字很长的插件", 12));
        Idle();
        Shot("搜索-很长");
        Click(cross.X, cross.Y);
        Console.WriteLine($"很长时点叉后=“{probe.Search}”（应为空）");
        installer.ClearSearch();
        Click(20 + 1140 - 60, 760);
    }

    private static void InstallerScenario(PluginInstallerWindow installer, CoreWindows core, Options options)
    {
        void Fit(float width, float height)
        {
            (installer.Position, installer.Size, installer.SizeCondition) = (new(20, 20), new(width, height), ImGuiCond.Always);
            Idle(8);
        }
        void Open(Page page)
        {
            probe.Show(page);
            Idle(16);
        }

        options.Grouped = true;
        Fit(1140, 760);
        foreach (var (page, name) in new[] { (Page.Installed, "已安装"), (Page.Updatable, "可更新"), (Page.Favorites, "收藏为空"), (Page.Collections, "合集"), (Page.Changelog, "更新日志"), (Page.Available, "所有插件"), (Page.Dev, "开发版插件") })
        {
            Open(page);
            if (page == Page.Changelog)
            {
                SpinWait.SpinUntil(() => probe.ChangelogsLoaded, 3000);
                Idle(2);
            }
            Shot("安装器-" + name);
        }

        // 点一行打开详情，再点一次收起；换页也收起
        Open(Page.Installed);
        Console.WriteLine($"没点之前有详情={Has("概览")}（应为 False）");
        Tap("示例战斗统计");
        Idle(12);
        Console.WriteLine($"点一行后有详情={Has("概览")}（应为 True）");
        foreach (var tab in new[] { "概览", "命令", "信息" })
        {
            Tap(tab, -1);
            Idle(4);
            Shot("详情-" + tab);
        }
        Tap("示例战斗统计");
        Idle(12);
        Console.WriteLine($"再点一次后有详情={Has("概览")}（应为 False）");
        Tap("示例战斗统计");
        Idle(12);
        Tap("更新日志");
        Idle(12);
        Open(Page.Installed);
        Console.WriteLine($"换页再回来后有详情={Has("概览")}（应为 False）");
        Copying();
        Tap("背包搜索");
        Idle(12);
        Shot("详情-可更新");
        Tap("聊天翻译");
        Idle(12);
        Shot("详情-加载失败");
        Open(Page.Dev);
        Tap("开发中的插件");
        Idle(12);
        Tap("设置", -1);
        Idle(4);
        Shot("详情-开发版");
        Open(Page.Available);
        probe.Search = "招募";
        Idle();
        Tap("队伍招募筛选");
        Idle(12);
        Shot("详情-未安装");
        installer.ClearSearch();

        // 行内的按钮：开关只露出开关，别的按钮点不到
        Open(Page.Installed);
        Inline();

        // 悬停、右键菜单、分组、筛选、搜索
        var row = TextAt("宏编辑器");
        for (var i = 0; i < 12; i++) Frame(row);
        Shot("悬停-插件");
        Right(row.X, row.Y);
        Shot("操作-右键菜单");
        Click(1100, 770);
        var group = TextAt("来自 plugins.example.com");
        for (var i = 0; i < 12; i++) Frame(group);
        Shot("悬停-分组标题");
        Idle();
        var before = string.Join("|", texts.Select(x => x.Text));
        Tap("来自 plugins.example.com");
        Console.WriteLine($"点标题后收起={!Has("聊天翻译")}（应为 True）");
        Tap("来自 plugins.example.com");
        Console.WriteLine($"再点后展开={before == string.Join("|", texts.Select(x => x.Text))}（应为 True）");
        var tools = Cross();
        Click(1140 + 20 - 12 - 14, tools.Y);
        Console.WriteLine($"点分组按钮后有分组标题={Headed()}，设置={options.Grouped}（都应为 False）");
        Click(1140 + 20 - 12 - 14, tools.Y);
        Console.WriteLine($"再点后有分组标题={Headed()}，设置={options.Grouped}（都应为 True）");
        Click(1140 + 20 - 12 - 14 - 36, tools.Y);
        Shot("操作-筛选");
        Click(1100, 770);
        probe.Search = "没有这个";
        Idle();
        Shot("操作-搜索无结果");
        installer.ClearSearch();
        Idle();

        // 边栏收起、紧凑、窗口很小、字很大
        Tap("收起侧栏");
        Idle(30);
        Shot("边栏-收起");
        Console.WriteLine($"点收起后只剩图标={!Has("我的插件")}，设置={options.SideOpen}（应为 True，False）");
        Click(40, 66);
        Idle(30);
        Console.WriteLine($"再点后展开={Has("我的插件")}（应为 True）");
        Tap("切换至紧凑视图");
        Idle(4);
        Shot("列表-紧凑");
        Tap("切换至宽松视图");
        Fit(830, 570);
        Shot("边界-最小窗口");
        Tap("示例战斗统计");
        Idle(40);
        Shot("边界-最小窗口详情");
        Console.WriteLine($"小窗口里有详情={Has("概览")}（应为 True）");
        io.FontGlobalScale = 1.5f;
        Fit(780, 520);
        Idle(20);
        Shot("边界-字号150%");
        io.FontGlobalScale = 1;
        // 卫月不让窗口缩到这么小，字体单独调大时才会这么挤
        var limits = installer.SizeConstraints;
        installer.SizeConstraints = null;
        Fit(600, 560);
        Idle(30);
        Shot("边界-放不下两栏");
        Tap("返回列表");
        Idle(20);
        Console.WriteLine($"点返回列表后看到列表={Has("宏编辑器")}，没有详情={!Has("概览")}（都应为 True）");
        installer.SizeConstraints = limits;
        Fit(1140, 760);
        Listing(installer, core, options);
        options.Grouped = true;

        var plugins = Service<PluginManager>.Get();
        Set(plugins, "PluginsReady", false);
        Idle();
        Shot("状态-加载中");
        Set(plugins, "PluginsReady", true);
        Set(plugins, "SafeMode", true);
        Open(Page.Available);
        Shot("状态-安全模式");
        Set(plugins, "SafeMode", false);
        var stuck = plugins.Repos[1];
        Set(stuck, "State", PluginRepositoryState.Fail);
        Idle();
        Shot("状态-仓库失败");
        Set(stuck, "State", PluginRepositoryState.Success);
        Open(Page.Installed);
    }

    // 详情里“命令”那一页：每条命令都有自己的复制按钮
    private static void Copying()
    {
        Tap("示例战斗统计");
        Idle(12);
        Tap("命令");
        Idle(4);
        var command = texts.Select(x => x.Text).First(x => x.StartsWith("/sample"));
        ImGui.SetClipboardText("");
        Tap(command);
        Console.WriteLine($"点命令按钮 {command}: 剪贴板=“{ImGui.GetClipboardText()}”，显示已复制={Has("已复制")}");
        Thread.Sleep(1600);
        Idle();
        Console.WriteLine($"之后变回命令={Has(command) && !Has("已复制")}（应为 True）");
        // 说明里每条带后缀的命令都要有自己的按钮，点了复制的是那一条
        foreach (var tail in new[] { " auto", " debug" })
        {
            var use = texts.Select(x => x.Text).FirstOrDefault(x => x.StartsWith("/wrath") && x.EndsWith(tail));
            if (use is null)
            {
                Console.WriteLine("后缀命令没有按钮:" + tail);
                continue;
            }
            ImGui.SetClipboardText("");
            Tap(use);
            Console.WriteLine($"点后缀命令 {use}: 剪贴板=“{ImGui.GetClipboardText()}”");
            Thread.Sleep(1600);
            Idle();
        }
        Tap("信息");
        Idle(4);
        Tap("Sample0");
        Console.WriteLine($"点内部名: 剪贴板=“{ImGui.GetClipboardText()}”");
        Tap("示例战斗统计");
        Idle(12);
    }

    // 列表里每一行的按钮。开关借用卫月画一整排按钮的方法，只露出第一个，所以要确认旁边没有漏出来的
    private static void Inline()
    {
        var row = TextAt("宏编辑器");
        var right = 20 + 1140 - 12 - 10;
        var toggle = new Vector2(right - 22, row.Y + 10);
        for (var i = 0; i < 8; i++) Frame(toggle);
        Shot("行内-指着开关");
        // 开关左边紧挨着设置，再左边是打开；这一行除了它们不应该再有别的图标
        var icons = texts.Where(x => Math.Abs(x.At.Y - toggle.Y) < 16 && x.At.X > row.X + 200 && x.Text.Length == 1 && x.Text[0] is >= '\ue000' and <= '\uf8ff').Select(x => ((int)x.Text[0]).ToString("x")).Distinct();
        Console.WriteLine($"这一行右边的图标: {string.Join(" ", icons)}（应当只有 f013 设置和 f08e 打开）");
    }

    // 换成各种语言，看侧栏、列表、详情有没有切断和相叠
    private static void InstallerWords(PluginInstallerWindow installer)
    {
        void Open(Page page, string name)
        {
            probe.Show(page);
            Idle(8);
            Look("安装器-" + name);
        }
        // 点开一个插件，把它的每一页都看一遍
        void Detail(string plugin, string name, params string[] tabs)
        {
            Seek(plugin, 420, 400);
            Idle(12);
            foreach (var tab in tabs)
            {
                Tap(T(tab), -1);
                Idle(4);
                Look($"安装器-{name}-{tab}");
            }
        }

        (installer.Position, installer.Size, installer.SizeCondition) = (new(20, 20), new(1140, 760), ImGuiCond.Always);
        Open(Page.Available, "所有插件");
        Detail("队伍招募筛选", "没安装", "概览", "信息");
        Open(Page.Installed, "已安装");
        Detail("示例战斗统计", "已安装", "概览", "命令", "信息");
        Detail("背包搜索", "可更新", "概览");
        probe.Show(Page.Installed);
        Idle(8);
        var tools = Cross();
        Click(1140 + 20 - 12 - 14 - 36, tools.Y);
        Look("安装器-筛选");
        Click(1100, 770);
        Open(Page.Dev, "开发版");
        Detail("开发中的插件", "开发版", "设置");
        Open(Page.News, "更新日志");
        probe.Show(Page.Installed);
        installer.Size = new(830, 570);
        Idle(8);
        Look("安装器-最小");
        Tap("示例战斗统计");
        Idle(30);
        Look("安装器-最小-详情");
        installer.Size = new(1140, 760);
        var manager = Service<PluginManager>.Get();
        Set(manager, "SafeMode", true);
        Idle(6);
        Look("安装器-安全模式");
        Set(manager, "SafeMode", false);
        Set(manager.Repos[1], "State", PluginRepositoryState.Fail);
        Idle(6);
        Look("安装器-仓库失败");
        Set(manager.Repos[1], "State", PluginRepositoryState.Success);
        probe.Start(Job.UpdateAll);
        Idle(60);
        Look("等待");
        probe.Rest();
        Idle(60);
        installer.IsOpen = false;
    }
}
#endif
