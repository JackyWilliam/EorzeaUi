using Dalamud;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Internal;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using Serilog;

namespace EorzeaUi.Windows;

// 快捷搜索能找到的东西都从这里收集。怎么搜、怎么画是 SearchBox 的事。
internal sealed class SearchCatalog(DactSearch dact, Action openOptions, Action openKeys)
{
    // 已经记过日志的来源。每次打开搜索都会重新收集，同一个问题只记一次
    private readonly HashSet<string> told = [];

    // 每一类各自收集。用到的多是卫月的内部代码，他改掉一处，只会少那一类，其余照常能搜。
    // 各类必须各写成一个方法：运行到那个方法时才会去找它用到的内部类型，写在一起的话，缺一处就全都进不去。
    public List<SearchEntry> Collect()
    {
        var found = new List<SearchEntry>();
        void Add(string name, Func<IEnumerable<SearchEntry>> read) => Attempt(name, () => found.AddRange(read()));

        Attempt("翻译 translation", CoreWindows.ShareTranslations);
        Add("DACT", Dact);
        Add("插件安装器 installer", InstallerPages);
        Add("安装器分页 installer", InnerPages);
        Add("设置分页 settings", SettingsPages);
        Add("工具窗口 tools", ToolPages);
        Add("插件 plugins", Plugins);
        Add("设置项 settings", SettingsItems);
        Add("聊天命令 commands", Commands);
        return found;
    }

    private void Attempt(string name, Action read)
    {
        try
        {
            read();
        }
        catch (Exception exception)
        {
            if (told.Add(name)) Log.Warning(exception, T("快捷搜索里有一类没收集到，其余照常：{Source}"), name);
        }
    }

    // 功能走 DACT 公开的聊天命令，各版本都有；页面、设置和单个悬浮窗走它的搜索接口，旧版没有就只剩命令。
    // 没装或没启用时命令不存在，整组不出现。
    private IEnumerable<SearchEntry> Dact()
    {
        const string command = "/actcompat";
        var commands = Service<CommandManager>.Get();
        if (!commands.Commands.ContainsKey(command)) return [];

        var shared = dact.List();
        var owner = Service<PluginManager>.Get().InstalledPlugins.FirstOrDefault(plugin => plugin.InternalName == "DalamudActCompat" && plugin.IsLoaded);
        // 最后一列为 true 的，接口里有同样的页面或开关，接口可用时就不再重复列出。
        return new (string Title, string Where, string Verb, string Keywords, bool Shared)[]
        {
            ("控制中心", "打开 DACT 主窗口", "on", "主页 设置 control center", false),
            ("战斗统计悬浮窗", "显示秒伤榜单", "meter", "dps meter", false),
            ("战斗详情", "查看当前战斗的详细数据", "detail", "技能 detail", false),
            ("战斗记录", "查看过去的战斗", "history", "历史 history", true),
            ("日志文件", "查看和管理战斗日志", "logs", "log fflogs", true),
            ("日志导入与回放", "导入日志重新统计", "replay", "import replay", false),
            ("Cactbot", "打开 Cactbot 悬浮窗", "cactbot", "时间轴 触发器 raidboss", false),
            ("网页悬浮窗", "打开当前选中的悬浮窗", "overlay", "overlay html", true),
            ("声音与播报", "语音和提示音设置", "audio", "tts 音频 语音", true),
            ("运行状态", "查看解析和扩展是否正常", "status", "状态 排查", false),
            ("清空当前战斗", "重新开始统计，已保存的记录不受影响", "clear", "重置 clear", false),
            ("精简模式", "切换：只保留战斗统计", "simple", "simple", true),
        }.Where(x => !x.Shared || shared.Count == 0).Select(x => new SearchEntry(0, T(x.Title), T(x.Where), $"dact act {x.Title} {x.Keywords}", () => commands.ProcessCommand($"{command} {x.Verb}"), Owner: owner))
            .Concat(shared.Select(x => new SearchEntry(x.Group == 1 ? 0 : 3, x.Title, x.Group == 1 ? T("DACT 页面") : x.Where, "dact act " + x.Keywords,
                () => dact.Open(x.Id), x.On is { } on ? () => on : null, x.On is null ? null : value => dact.Set(x.Id, value), Owner: owner)));
    }

    internal static SearchEntry Page(string title, string where, string keywords, Action open, FontAwesomeIcon icon = FontAwesomeIcon.Cog)
        => new(1, T(title), T(where), keywords, open, Icon: icon);

    private static IEnumerable<SearchEntry> InstallerPages()
    {
        var ui = Service<DalamudInterface>.Get();
        yield return Page("所有插件", "插件安装器", "安装 下载 plugin installer", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.AllPlugins), FontAwesomeIcon.BoxOpen);
        yield return Page("已安装插件", "插件安装器", "管理 停用 删除 installed", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.InstalledPlugins), FontAwesomeIcon.Check);
        yield return Page("可更新插件", "插件安装器", "更新 update", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.UpdateablePlugins), FontAwesomeIcon.Download);
        yield return Page("更新日志", "插件安装器", "changelog", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.Changelogs), FontAwesomeIcon.FileAlt);
    }

    private static IEnumerable<SearchEntry> InnerPages()
        => Compat.InstallerPages(Service<DalamudInterface>.Get()).Select(x => Page(x.Title, "插件安装器", x.Keywords, x.Open, FontAwesomeIcon.BoxOpen));

    private static IEnumerable<SearchEntry> SettingsPages() => SettingsSource.Pages(Service<DalamudInterface>.Get());

    private static IEnumerable<SearchEntry> SettingsItems() => SettingsSource.Items(Service<DalamudInterface>.Get());

    private IEnumerable<SearchEntry> ToolPages()
    {
        var ui = Service<DalamudInterface>.Get();
        yield return Page("日志窗口", "查看卫月和插件的日志", "log console 报错", () => ui.OpenLogWindow(), FontAwesomeIcon.FileAlt);
        yield return Page("样式编辑器", "编辑期间会暂时换回原来的样式", "颜色 style", ui.OpenStyleEditor, FontAwesomeIcon.Palette);
        yield return Page("插件耗时统计", "查看哪个插件拖慢游戏", "性能 卡顿 stats", ui.OpenPluginStats, FontAwesomeIcon.Clock);
        yield return Page("开发者工具", "查看游戏和卫月的内部数据", "数据窗口 data 开发", () => ui.OpenDataWindow(), FontAwesomeIcon.Wrench);
        yield return Page("快捷搜索的快捷键", "改成别的组合键，或者关掉", "键位 按键 改键 hotkey", openKeys, FontAwesomeIcon.Keyboard);
        yield return Page("FFUI", "FF14 皮肤开关", "皮肤 艾欧泽亚界面 eorzea", openOptions, FontAwesomeIcon.Palette);
    }

    private static IEnumerable<SearchEntry> Plugins()
    {
        var ui = Service<DalamudInterface>.Get();
        foreach (var plugin in Service<PluginManager>.Get().InstalledPlugins.OrderBy(plugin => plugin.Name, StringComparer.CurrentCulture))
        {
            var keywords = plugin.InternalName;
            var notes = plugin.Manifest.Punchline ?? "";
            var builder = plugin.IsLoaded ? plugin.DalamudInterface?.LocalUiBuilder : null;
            if (builder?.HasMainUi == true) yield return new(2, plugin.Name, T("打开插件"), keywords, builder.OpenMain, Owner: plugin, Notes: notes);
            if (builder?.HasConfigUi == true) yield return new(2, F($"{plugin.Name} 设置"), T("打开插件设置"), keywords + " config", builder.OpenConfig, Owner: plugin, Notes: notes);

            // 没有窗口可开的，去安装器里看它的详情
            if (builder is not { HasMainUi: true } and not { HasConfigUi: true }) yield return new(2, plugin.Name, plugin.IsLoaded ? T("在安装器中查看") : T("未启用，在安装器中查看"), keywords, () => Show(ui, plugin), Owner: plugin, Notes: notes);
        }
    }

    private static void Show(DalamudInterface ui, LocalPlugin plugin)
    {
        ui.OpenPluginInstallerTo(PluginInstallerOpenKind.InstalledPlugins);
        ui.pluginWindow.SetSearchText(plugin.Name);
    }

    private static IEnumerable<SearchEntry> Commands()
    {
        var commands = Service<CommandManager>.Get();
        var owners = Service<PluginManager>.Get().InstalledPlugins.GroupBy(plugin => plugin.InternalName).ToDictionary(group => group.Key, group => group.First());
        foreach (var (command, info) in commands.Commands.Where(pair => pair.Value.ShowInHelp).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var plugin = commands.GetHandlerAssemblyName(command, info) is { } name ? owners.GetValueOrDefault(name) : null;
            var owner = plugin?.Name ?? T("卫月");
            var help = info.HelpMessage.ReplaceLineEndings(" ");
            yield return new(5, command, help.Length == 0 ? owner : $"{owner} · {help}", "", () => commands.ProcessCommand(command), Owner: plugin);
        }
    }
}
