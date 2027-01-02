using Dalamud;
using Dalamud.Configuration.Internal;
using Dalamud.Interface;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows.Settings;
using Dalamud.Interface.Internal.Windows.Settings.Widgets;

namespace EorzeaUi.Windows;

// 国际服：快捷搜索从卫月设置窗口的分类清单里找设置项
internal static class SettingsSource
{
    // 卫月直接画在设置页上、不在设置清单里的几项
    private static readonly (string Title, SettingsOpenKind Kind, string Keywords)[] Unlisted =
    [
        ("字体和界面大小", SettingsOpenKind.LookAndFeel, "字号 缩放 放大 缩小 font scale"),
        ("插件自动更新", SettingsOpenKind.AutoUpdates, "auto update"),
        ("插件仓库", SettingsOpenKind.Experimental, "第三方 添加 网址 库 repo"),
        ("本地插件", SettingsOpenKind.Experimental, "开发版 路径 dev"),
    ];

    // 只有中文起了短名称，其他语言用卫月自己的
    public static string ShortName(SettingsTab tab) => Code != "zh" ? tab.Title : tab.Kind switch
    {
        SettingsOpenKind.General => "常规",
        SettingsOpenKind.LookAndFeel => "外观",
        SettingsOpenKind.AutoUpdates => "更新",
        SettingsOpenKind.ServerInfoBar => "信息栏",
        SettingsOpenKind.Badge => "徽章",
        SettingsOpenKind.Experimental => "实验",
        SettingsOpenKind.About => "关于",
        _ => tab.Title,
    };

    public static IEnumerable<SearchEntry> Pages(DalamudInterface ui)
    {
        yield return SearchCatalog.Page("卫月设置", "打开设置窗口", "选项 settings", () => Search(ui, ""));
        foreach (var tab in ui.settingsWindow.tabs) yield return SearchCatalog.Page(ShortName(tab), "卫月设置", tab.Title + " settings", () => OpenTo(ui, tab.Kind));
    }

    public static IEnumerable<SearchEntry> Items(DalamudInterface ui)
    {
        foreach (var (title, kind, keywords) in Unlisted)
        {
            if (ui.settingsWindow.tabs.FirstOrDefault(tab => tab.Kind == kind) is not { } page) continue;
            yield return new(4, T(title), F($"卫月设置 · {ShortName(page)}"), keywords, () => OpenTo(ui, kind));
        }

        foreach (var tab in ui.settingsWindow.tabs)
        {
            foreach (var entry in tab.Entries)
            {
                var name = string.IsNullOrEmpty(entry.Name.Key) ? "" : entry.Name.ToString();
                if (name.Length == 0 || !entry.IsVisible) continue;
                yield return Item(ui, entry, name, F($"卫月设置 · {ShortName(tab)}"));
            }
        }
    }

    private static SearchEntry Item(DalamudInterface ui, SettingsEntry entry, string name, string where)
    {
        // 停靠保存后还要改 ImGui 的开关；带校验、警告或自定义画面的也需要看到说明。这些都跳到设置窗口里改。
        if (entry is not SettingsEntry<bool> { CustomDraw: null, CheckValidity: null, CheckWarning: null, enabled: null } simple || entry.Name.Key == "DalamudSettingToggleDocking")
        {
            return new(4, name, where, "", () => Search(ui, name), Notes: (entry as SettingsEntry<bool>)?.Description.ToString() ?? "");
        }

        var config = Service<DalamudConfiguration>.Get();
        return new(4, name, where, "", () => Search(ui, name), () => simple.load(config), value =>
        {
            // 经过设置窗口里的同一项来改。窗口开着时它会跟着变，之后点保存也不会把旧值写回去。
            simple.Value = value;
            simple.save(value, config);
            config.QueueSave();
            return true;
        }, Notes: simple.Description.ToString());
    }

    private static void Search(DalamudInterface ui, string text)
    {
        ui.settingsWindow.SetSearchText(text);
        ui.OpenSettings();
    }

    // 留着上次的搜索词会一直停在搜索结果上
    private static void OpenTo(DalamudInterface ui, SettingsOpenKind kind)
    {
        ui.settingsWindow.SetSearchText("");
        ui.OpenSettingsTo(kind);
    }
}
