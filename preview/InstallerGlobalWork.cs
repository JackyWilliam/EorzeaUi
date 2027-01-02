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
        core.Update(false); var told = 0; var mine = new CoreWindows(art, quick, new Options { Grouped = true }, spare, () => { }, _ => told++); mine.Update(true); Idle(4);
        probe.Break(true); Idle(4); Console.WriteLine($"偶发错误时重试: 仍是新窗口={Ours()}，写着正在刷新={Has("正在刷新……")}"); probe.Break(false);
        Thread.Sleep(550); Idle(4); mine.Update(true); Console.WriteLine($"重试之后: 仍是新窗口={Ours()}，写着正在刷新={Has("正在刷新……")}，报告 {told} 次");
        probe.Break(true); for (var i = 0; i < 5; i++) { Idle(2); Thread.Sleep(510); } probe.Break(false);
        mine.Update(true); Idle(4); Console.WriteLine($"一直失败后换回: 仍是新窗口={Ours()}，报告 {told} 次，其余仍是新排版的窗口 {Others()} 个（应为 6）");
        mine.Update(false); mine.Update(true); Idle(4); Console.WriteLine($"关掉再打开后换回: 仍是新窗口={Ours()}，其余 {Others()} 个"); mine.Update(false); Console.WriteLine($"关掉后还是新排版的窗口 {system.Windows.Count(x => x is RelayWindow)} 个（应为 0）"); core.Update(true);
        restore(); Idle(6);
    }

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
    private static void Group(Options options, bool on) { if (Compat.DalamudGrouping is null) options.Grouped = on; else Compat.DalamudGrouping = on; }

    // 已安装列表的排序、搜索框的小叉、默认不分组
    private static void Listing(PluginInstallerWindow installer, CoreWindows core, Options options)
    {
        var config = Service<DalamudConfiguration>.Get(); probe.Show(Page.Installed);
        // 新装的人：卫月的开关是开的，本插件还没记过
        Compat.DalamudGrouping = true; options.Grouped = new Options().Grouped; options.DalamudGrouped = null; Idle(6);
        bool Headed() => texts.Any(x => x.Text.StartsWith("来自 ") || x.Text == "本机的开发版");
        Console.WriteLine($"新装时有分组标题={Headed()}（应为 False），卫月的开关没被改={Compat.DalamudGrouping is not false}");
        Tap("筛选"); Shot("列表-筛选默认"); Click(900, 700);
        Group(options, false); Idle(); Group(options, true); Idle(); Console.WriteLine($"在卫月设置里重新选分组后={Headed()}（应为 True）");
        Group(options, false); Idle(); Console.WriteLine($"再改回不分组后={Headed()}（应为 False）");

        // 重现真实的先后：插件还没启动完，卫月就排好了序，之后才变成已启动，而且不再通知
        var restore = probe.Remember(); probe.SortByState();
        var names = probe.Installed.Select(x => x.Manifest.Name).ToList(); var late = probe.Installed.First(x => x.State == PluginState.Unloaded); var name = late.Manifest.Name;
        string Shown() => string.Join(" ", texts.Where(x => names.Contains(x.Text) && x.At.X < 640).OrderBy(x => x.At.Y).Select(x => x.Text));
        probe.Resort(); Idle(6); Console.WriteLine($"启动前: {Shown()}");
        var wanted = Probe.Wanted(Service<ProfileManager>.Get()).First(x => x.InternalName == late.InternalName); wanted.IsEnabled = true; probe.Tell();
        // 启用的过程中先不动，做完才换位置
        probe.Start(Job.Update); Turn(late, PluginState.Loaded); Idle(6); Console.WriteLine($"启用还没做完时: {Shown()}");
        core.Update(false); Idle(2); core.Update(true); Idle(6); Console.WriteLine($"还没做完就第一次显示: {Shown()}");
        probe.Rest(); Idle(6); Console.WriteLine($"“{name}”启动后: {Shown()}"); Shot("列表-启用状态");
        Console.WriteLine($"卫月自己的列表里它排第 {probe.Installed.ToList().IndexOf(late) + 1}，共 {names.Count} 个；已启动 {probe.Installed.Count(x => x.IsLoaded)} 个");
        config.PinnedPluginInternalName.Add(late.InternalName); probe.Tell(); Idle(3); Console.WriteLine($"置顶后第一个是它={Shown().StartsWith(name)}"); config.PinnedPluginInternalName.Clear();
        Turn(late, PluginState.Unloaded); wanted.IsEnabled = false; probe.Tell(); Idle(6); Console.WriteLine($"停用后: {Shown()}"); restore(); probe.Resort(); Idle();

        Vector2 cross = new(937, 71);
        Click(500, 71); foreach (var letter in "战斗") { io.AddInputCharacter(letter); Frame(Away); } Idle(); Console.WriteLine($"打字后搜索=“{probe.Search}”"); Shot("搜索-有叉");
        for (var i = 0; i < 6; i++) Frame(cross); Shot("搜索-指着叉"); Click(cross.X, cross.Y); Console.WriteLine($"点叉后搜索=“{probe.Search}”（应为空）"); Shot("搜索-清空后");
        io.AddInputCharacter('图'); Idle(); Console.WriteLine($"不点输入框接着打字=“{probe.Search}”（应为 图）");
        // 正在输入时 ImGui 用的是自己的缓冲，要先离开输入框，换进去的长文字才算数
        Click(900, 700); probe.Search = string.Concat(Enumerable.Repeat("名字很长的插件", 12)); Idle(); Shot("搜索-很长"); Click(500, 71); Shot("搜索-很长-输入中"); Console.WriteLine($"长文字还在={probe.Search.Length}（应为 84）"); Click(cross.X, cross.Y); Console.WriteLine($"很长时点叉后=“{probe.Search}”（应为空）");
        Click(900, 700); Click(cross.X, cross.Y); io.AddInputCharacter('a'); Idle(); Console.WriteLine($"没有字时点右端仍能打字=“{probe.Search}”（应为 a）"); installer.ClearSearch(); Click(900, 700);
        options.Grouped = true; Compat.DalamudGrouping = true; options.DalamudGrouped = Compat.DalamudGrouping; Idle();
    }

    private static void InstallerScenario(PluginInstallerWindow installer, CoreWindows core, Options options)
    {
        foreach (var (page, name) in new[] { (Page.Installed, "已安装"), (Page.Updatable, "可更新"), (Page.Favorites, "收藏为空"), (Page.Collections, "合集"), (Page.Changelog, "更新日志"), (Page.Available, "所有插件") })
        {
            probe.Show(page); Idle(6);
            if (page == Page.Changelog) { SpinWait.SpinUntil(() => probe.ChangelogsLoaded, 3000); Idle(2); }
            Shot("安装器-" + name);
        }
        foreach (var (name, enter, leave) in probe.Extra) { enter(); Idle(8); Shot("安装器-" + name); if (leave is null) continue; Tap(leave); Idle(4); Console.WriteLine($"关掉“{name}”后按钮还在={Has(leave)}"); }

        probe.Show(Page.Installed); Idle(6);
        Tap("示例战斗统计"); Idle(4); Shot("复制-命令"); var command = texts.Select(x => x.Text).First(x => x.StartsWith("/sample"));
        ImGui.SetClipboardText(""); Tap(command); Console.WriteLine($"点命令按钮 {command}: 剪贴板=“{ImGui.GetClipboardText()}”，显示已复制={Has("已复制")}"); Shot("复制-点过"); Thread.Sleep(1600); Idle(); Console.WriteLine("之后变回命令=" + (Has(command) && !Has("已复制")));
        // 说明里每条带后缀的命令都要有自己的按钮，点了复制的是那一条
        foreach (var tail in new[] { " auto", " debug" })
        {
            var use = texts.Select(x => x.Text).FirstOrDefault(x => x.StartsWith("/wrath") && x.EndsWith(tail)); if (use is null) { Console.WriteLine("后缀命令没有按钮:" + tail); continue; }
            ImGui.SetClipboardText(""); Tap(use); Console.WriteLine($"点后缀命令 {use}: 剪贴板=“{ImGui.GetClipboardText()}”"); Thread.Sleep(1600); Idle();
        }
        var cut = texts.Select(x => x.Text).FirstOrDefault(x => x.StartsWith("/wrath") && x.EndsWith("…")); Console.WriteLine("太长的命令按钮上显示: " + (cut ?? "没有截短"));
        // 说明变长以后，下面几个按钮要滚下去才点得到
        var spot = TextAt("命令"); for (var i = 0; i < 40; i++) { ImGui.GetIO().AddMouseWheelEvent(0, -1); Frame(spot); } Idle(4); Shot("复制-滚到底");
        if (cut is not null) { ImGui.SetClipboardText(""); Tap(cut); Console.WriteLine("太长的命令复制到: " + ImGui.GetClipboardText()); }
        Tap("复制来源"); Console.WriteLine("复制来源: " + ImGui.GetClipboardText()); probe.Show(Page.Available); Idle(6);

        // 用鼠标真实点击：选中未安装的插件、右键菜单、折叠仓库、筛选、搜索。
        var config = Service<DalamudConfiguration>.Get();
        Click(420, 300); Shot("操作-点选未安装插件");
        Right(420, 300); Shot("操作-右键菜单"); Click(900, 700);
        foreach (var url in new[]
        {
            "https://raw.githubusercontent.com/AtmoOmen/DalamudPlugins/main/pluginmaster.json", "https://gh.atmoomen.top/raw.githubusercontent.com/AtmoOmen/DalamudPlugins/main/pluginmaster.json",
            "https://gh.atmoomen.top/raw.githubusercontent.com/Dalamud-DailyRoutines/PluginDistD17/main/pluginmaster.json", "https://raw.githubusercontent.com/Dalamud-DailyRoutines/PluginDistD17/main/pluginmaster.json",
            "https://gitee.com/chainya/almond-plugins-cn/raw/master/pluginmaster.json", "https://puni.sh/api/repository/erdelf", "https://love.puni.sh/ment.json", "https://raw.githubusercontent.com/only", "不是网址",
        }) Console.WriteLine($"仓库名: {EorzeaUi.Windows.RepoNames.Of(url)}  <- {url}");
        const string group1 = "来自 plugins.example.com"; var pin = TextAt(group1); string All() => string.Join("|", texts.Select(x => x.Text)); var open = All();
        Tap(group1); Shot("操作-折叠仓库"); Console.WriteLine($"点标题后收起={!Has("聊天翻译")}"); Tap(group1); Console.WriteLine($"再点后展开={open == All()}"); // 展开的内容可能在屏幕外，所以和收起之前整个画面的文字比
        for (var i = 0; i < 20; i++) Frame(pin); Shot("悬停-分组标题"); var item = TextAt("传送收藏"); for (var i = 0; i < 20; i++) Frame(item); Shot("悬停-插件"); var picked = TextAt(FirstPicked); for (var i = 0; i < 20; i++) Frame(picked); Shot("悬停-选中的插件");
        Click(1026, 71); for (var i = 0; i < 20; i++) Frame(new(1010, 130)); Shot("悬停-下拉"); Click(900, 700);
        Tap("筛选"); Shot("操作-筛选"); Tap("按来源仓库分组"); Click(900, 700); Shot("操作-关掉分组"); Console.WriteLine($"关掉后还有分组标题={Has(group1)}，设置={Compat.DalamudGrouping ?? options.Grouped}");
        Tap("筛选"); Tap("按来源仓库分组"); Click(900, 700); Console.WriteLine($"重新打开后有分组标题={Has(group1)}，设置={Compat.DalamudGrouping ?? options.Grouped}");
        var hidden = probe.Unsupported; probe.Unsupported = true; probe.Search = "插件"; Idle(); Shot("操作-搜索旧版插件");
        probe.Search = "没有这个"; Idle(); Shot("操作-搜索无结果"); installer.ClearSearch(); probe.Unsupported = hidden;
        Click(100, 111); Console.WriteLine("点击侧栏后的分组: " + probe.Opened);
        Group(options, false); Idle(); Shot("操作-不按仓库分组"); Group(options, true);
        Listing(installer, core, options);
        installer.Size = new(830, 570); Idle(); Shot("边界-最小窗口");
        installer.Size = new(760, 500); io.FontGlobalScale = 1.5f; Idle(6); Shot("边界-字号150%"); io.FontGlobalScale = 1; installer.Size = new(1140, 760); Idle();
        probe.Show(Page.Dev); Idle(6); Shot("安装器-开发版插件"); probe.Show(Page.Installed); Idle();
        var plugins = Service<PluginManager>.Get();
        Set(plugins, "PluginsReady", false); Idle(); Shot("状态-加载中"); Set(plugins, "PluginsReady", true);
        Set(plugins, "SafeMode", true); probe.Tell(); probe.Show(Page.Available); Idle(); Shot("状态-安全模式"); Set(plugins, "SafeMode", false); probe.Tell();
        var stuck = plugins.Repos[1]; Set(stuck, "State", PluginRepositoryState.Fail); probe.Tell(); Idle(); Shot("状态-仓库失败"); Set(stuck, "State", PluginRepositoryState.Success); probe.Tell();
    }

    private static void InstallerWords(PluginInstallerWindow installer)
    {
        installer.Size = new(1140, 760); Idle(6); Look("安装器"); Seek("示例战斗统计", 420, 400); Look("安装器-详情"); Tap(T("筛选")); Look("安装器-筛选"); Click(900, 700);
        Seek("背包搜索", 420, 400); Look("安装器-可更新"); probe.Show(Page.Available); Idle(6); Look("安装器-所有插件");
        Seek("队伍招募筛选", 420, 400); Look("安装器-有测试版"); probe.Show(Page.Dev); Idle(6); Look("安装器-开发版");
        probe.Show(Page.News); Idle(6); Look("安装器-更新日志"); probe.Show(Page.Installed); Idle(6);
        installer.Size = new(830, 570); Idle(6); Look("安装器-最小"); installer.Size = new(1140, 760);
        Set(Service<Dalamud.Plugin.Internal.PluginManager>.Get(), "SafeMode", true); probe.Tell(); Idle(6); Look("安装器-安全模式"); Set(Service<Dalamud.Plugin.Internal.PluginManager>.Get(), "SafeMode", false); probe.Tell();
        probe.Start(Job.UpdateAll); Idle(60); Look("等待");
        probe.Rest(); Idle(60); installer.IsOpen = false;
    }
}
#endif
