using System.Reflection;
using Dalamud;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows.Settings;

namespace EorzeaUi.Windows;

// 国服：快捷搜索从卫月设置窗口的搜索清单里找设置项。2027-01-02 的卫月把设置窗口整个重写了，和国际服的不再是一套
internal static class SettingsSource
{
    // 他的清单只说得出怎么画，说不出开没开。这几项在他那边就是改一个值再保存，没有别的动作，所以能在搜索框里直接切换。
    // 停靠、手柄、标题栏配色这些改完还要做别的事，不列在这里，跳到设置窗口里改。
    // 按标题对应：他改了标题或删了那个值，那一条就只是不能直接切换，照样能跳过去。
    private static readonly Dictionary<string, string> Switches = new()
    {
        ["发送登录欢迎消息"] = nameof(DalamudConfiguration.PrintDalamudWelcomeMsg),
        ["欢迎消息包含已加载插件"] = nameof(DalamudConfiguration.PrintPluginsWelcomeMsg),
        ["进入副本时发送聊天栏消息"] = nameof(DalamudConfiguration.DutyFinderChatMessage),
        ["任务准备出发时闪烁游戏任务栏图标"] = nameof(DalamudConfiguration.DutyFinderTaskbarFlash),
        ["等待插件加载"] = nameof(DalamudConfiguration.IsResumeGameAfterPluginLoad),
        ["在“系统”菜单中添加 Dalamud 相关条目"] = nameof(DalamudConfiguration.DoButtonsSystemMenu),
        ["在标题界面显示菜单"] = nameof(DalamudConfiguration.ShowTsm),
        ["显示季节活动"] = nameof(DalamudConfiguration.AllowSeasonalEvents),
        ["匿名上传市场数据"] = nameof(DalamudConfiguration.IsMbCollect),
        ["Esc 键可关闭 Dalamud 窗口"] = nameof(DalamudConfiguration.IsFocusManagementEnabled),
        ["窗口标题栏附加选项"] = nameof(DalamudConfiguration.EnablePluginUiAdditionalOptions),
        ["Dalamud 窗口跟随游戏窗口隐藏"] = nameof(DalamudConfiguration.ToggleUiHide),
        ["过场动画期间隐藏 Dalamud 窗口"] = nameof(DalamudConfiguration.ToggleUiHideDuringCutscenes),
        ["集体动作期间隐藏 Dalamud 窗口"] = nameof(DalamudConfiguration.ToggleUiHideDuringGpose),
        ["窗口音效"] = nameof(DalamudConfiguration.EnablePluginUISoundEffects),
    };

    public static IEnumerable<SearchEntry> Pages(DalamudInterface ui)
    {
        yield return SearchCatalog.Page("卫月设置", "打开设置窗口", "选项 settings", () => Search(ui, ""));
        foreach (var page in ui.settingsWindow.pages) yield return SearchCatalog.Page(page.Title, "卫月设置", page.Kind + " settings", () => OpenTo(ui, page.Kind));
    }

    public static IEnumerable<SearchEntry> Items(DalamudInterface ui)
    {
        var config = Service<DalamudConfiguration>.Get();
        foreach (var page in ui.settingsWindow.pages)
        {
            foreach (var item in page.SearchEntries.Where(x => x.IsAvailable))
            {
                var where = F($"卫月设置 · {page.Title}");
                var change = Switches.TryGetValue(item.Title, out var name) ? Switch(config, name) : null;
                yield return new(4, item.Title, where, item.Keywords ?? "", () => Search(ui, item.Title), change?.Get, change?.Set, Notes: item.Description ?? "");
            }
        }
    }

    private static (Func<bool> Get, Func<bool, bool> Set)? Switch(DalamudConfiguration config, string name)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        if (typeof(DalamudConfiguration).GetProperty(name, any) is not { CanRead: true, CanWrite: true } value || value.PropertyType != typeof(bool)) return null;
        return (() => (bool)value.GetValue(config)!, on =>
        {
            value.SetValue(config, on);
            config.QueueSave();
            return true;
        });
    }

    private static void Search(DalamudInterface ui, string text)
    {
        ui.settingsWindow.SetSearchText(text);
        ui.OpenSettings();
    }

    // 卫月自己的“打开到某一类”认不全六个分页，所以直接翻页。窗口没开时只改记号，打开时它会自己准备那一页；开着才走它的翻页流程
    private static void OpenTo(DalamudInterface ui, SettingsPageKind kind)
    {
        var window = ui.settingsWindow;
        window.SetSearchText("");
        if (window.IsOpen) window.Navigate(kind);
        else window.activeKind = kind;
        ui.OpenSettings();
    }
}
