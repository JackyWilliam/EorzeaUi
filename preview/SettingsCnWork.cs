#if !GLOBAL
using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.Settings;
using Dalamud.Interface.Internal.Windows.StyleEditor;
using EorzeaUi;
using EorzeaUi.Windows;

// 国服：设置窗口和安装器一样用卫月自己的，只换画法；样式编辑器完全是他自己的
internal static unsafe partial class CoreWork
{
    // 两边的设置项叫法不同：停靠那一项，以及搜“字号”应当排第一的
    private const string Docking = "组合 Dalamud", FontSize = "字体大小";

    private static SettingsWindow MakeSettings(DalamudConfiguration config, PluginImageCache images) => new(config, images);

    private static StyleEditorWindow MakeEditor(DalamudConfiguration config) => new(config);

    // 设置窗口正开着哪一页
    private static string Current(SettingsWindow settings) => settings.IsOpen ? settings.activeKind.ToString() : "";

    private static void Turn(SettingsWindow settings, SettingsPageKind kind)
    {
        settings.SetSearchText("");
        settings.Navigate(kind);
        Idle(20);
    }

    private static void SettingsHover(Action<string, float, float> at)
    {
        foreach (var name in new[] { "常规", "外观" })
        {
            var spot = TextAt(name);
            at("设置-" + name, spot.X, spot.Y);
        }
    }

    // 设置标题栏上的放大镜，以及插件自己小窗口里的改键
    private static void SettingsEntrance(DalamudInterface ui, SearchBox box, Options options, SearchHotkey hotkey)
    {
        var settings = ui.settingsWindow;
        ui.pluginWindow.IsOpen = false;
        (settings.IsOpen, settings.Position, settings.Size) = (true, new(20, 20), new(940, 680));
        Idle(8);
        Shot("入口-设置");
        Click(20 + 940 - 60, 20 + 14);
        Idle(12);
        Console.WriteLine($"点设置标题栏的放大镜后搜索框打开={box.IsOpen}（应为 True）");

        foreach (var letter in "快捷键") io.AddInputCharacter(letter);
        Idle(8);
        Press(ImGuiKey.Enter);
        Idle(12);
        Shot("入口-改键页");
        Console.WriteLine($"搜快捷键回车后看到改键={!box.IsOpen && Has("用快捷键打开快捷搜索") && Has("查看使用说明")}（应为 True）");

        Tap("Ctrl+Shift+T", -1);
        keys.UnionWith([18, 'J']);
        hotkey.Poll(() => true);
        keys.Clear();
        hotkey.Poll(() => true);
        Idle(3);
        var changed = SearchHotkey.Name(options.Key, options.Modifiers);
        Tap("恢复默认");
        Console.WriteLine($"改键并恢复={changed == "Alt+J" && SearchHotkey.Name(options.Key, options.Modifiers) == "Ctrl+Shift+T"}（应为 True）：改成 {changed}");
        foreach (var window in system.Windows.OfType<OptionsWindow>()) window.IsOpen = false;
        settings.IsOpen = false;
        ui.pluginWindow.IsOpen = true;
        Idle(6);
    }

    private static void SettingsScenario(SettingsWindow settings, CoreWindows core)
    {
        (settings.IsOpen, settings.Position, settings.Size) = (true, new(120, 60), new(820, 620));
        Idle(8);
        foreach (var page in settings.pages)
        {
            Turn(settings, page.Kind);
            Shot("国服-设置" + page.Title);
            if (page.Kind != SettingsPageKind.GameInterface) continue;
            Tap("道具帮助");
            Idle(20);
            Shot("国服-设置道具帮助");
        }

        settings.SetSearchText("窗口");
        Idle(20);
        Shot("国服-设置搜索");
        settings.SetSearchText("没有这个");
        Idle(20);
        Shot("国服-设置搜索无结果");

        Switching(settings);

        Turn(settings, SettingsPageKind.General);
        var row = TextAt("发送登录欢迎消息");
        for (var i = 0; i < 12; i++) Frame(row);
        Shot("国服-设置悬停");
        var config = Service<DalamudConfiguration>.Get();
        config.SettingsCompact = true;
        Idle(20);
        Shot("国服-设置紧凑");
        config.SettingsCompact = false;
        settings.Size = new(460, 420);
        Idle(20);
        Shot("国服-设置最窄");
        settings.Size = new(820, 620);

        // 换回原版再换过来，翻到的那一页不能丢
        Turn(settings, SettingsPageKind.Audio);
        core.Detach();
        Idle(6);
        Shot("国服-设置原版");
        core.Update(true);
        Idle(6);
        Console.WriteLine($"换回再换过来还停在音频页={Current(settings) == "Audio"}（应为 True）");
        settings.IsOpen = false;
        Idle();
    }

    // 快捷搜索里能直接切换的那几项，是按标题对应到配置上的。在他自己的窗口里逐个点一下，看对应得对不对
    private static void Switching(SettingsWindow settings)
    {
        var entries = SettingsSource.Items(Service<DalamudInterface>.Get()).Where(x => x.Get is not null).ToList();
        var wrong = new List<string>();
        foreach (var entry in entries)
        {
            var before = entry.Get!();
            settings.SetSearchText(entry.Title);
            Idle(20);

            // 松开的那一帧就会改掉。有的开关一打开，窗口外框就要用到离线没有的服务，所以不能再往下画，马上看结果、马上还原
            var at = TextAt(entry.Title);
            Frame(at);
            Frame(at);
            Frame(at, true);
            Frame(at);
            var clicked = entry.Get();
            entry.Set!(before);
            if (clicked == before || entry.Get() != before) wrong.Add(entry.Title);
        }
        settings.SetSearchText("");
        Console.WriteLine($"能直接切换的设置 {entries.Count} 项（应为 15），和他窗口里的开关对不上的 {wrong.Count} 项（应为 0）{string.Join("、", wrong)}");
    }

    // 他的窗口只有中文，这里看换了画法以后有没有切断、相叠
    private static void SettingsWords(SettingsWindow settings, CoreWindows core)
    {
        (settings.IsOpen, settings.Position, settings.Size) = (true, new(20, 20), new(820, 620));
        Idle(8);
        foreach (var page in settings.pages)
        {
            Turn(settings, page.Kind);
            Look("设置-" + page.Title);
        }
        settings.IsOpen = false;
        Idle();
    }

    private static void StyleWords(DalamudInterface ui, SkinHooks hooks, Dalamud.Interface.Style.StyleModel skin)
    {
    }

    // 编辑时皮肤让开，看到的是他自己的窗口，只要确认没被换掉、打得开
    private static void Styles(DalamudInterface ui, SkinHooks hooks, Dalamud.Interface.Style.StyleModel skin, CoreWindows core)
    {
        var editor = ui.styleEditorWindow;
        Console.WriteLine($"样式编辑器没被换掉={system.Windows.Contains(editor)}（应为 True）");
        hooks.Enabled = false;
        Service<DalamudConfiguration>.Get().SavedStyles![0].Apply();
        (editor.IsOpen, editor.Position, editor.Size, editor.SizeCondition) = (true, new(60, 20), new(900, 640), ImGuiCond.Always);
        Idle(20);
        Shot("国服-样式编辑器");
        editor.IsOpen = false;
        Idle();
        skin.Apply();
        hooks.Enabled = true;
        Idle(3);
    }
}
#endif
