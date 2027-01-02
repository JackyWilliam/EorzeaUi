#if GLOBAL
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

// 国际服：设置窗口和样式编辑器由我们重排
internal static unsafe partial class CoreWork
{
    // 两边的设置项叫法不同：停靠那一项，以及搜“字号”应当排第一的
    private const string Docking = "窗口合并", FontSize = "字体和界面大小";

    private static SettingsWindow MakeSettings(DalamudConfiguration config, PluginImageCache images) => new();

    private static StyleEditorWindow MakeEditor(DalamudConfiguration config) => new();

    // 设置窗口正开着哪一类
    private static string Current(SettingsWindow settings) => settings.tabs.FirstOrDefault(x => x.IsOpen)?.Kind.ToString() ?? "";

    private static void SettingsHover(Action<string, float, float> at)
    {
        foreach (var y in new[] { 72, 100, 125 }) at("设置-" + y, 90, y);
    }

    private static void SettingsEntrance(DalamudInterface ui, SearchBox box, Options options, SearchHotkey hotkey)
    {
        var settings = ui.settingsWindow;
        var installer = ui.pluginWindow;
        installer.IsOpen = false; settings.IsOpen = true; settings.Position = new(20, 20); settings.Size = new(940, 680); Idle(6); Shot("入口-设置");
        Tap("快捷搜索"); Idle(12); Console.WriteLine("点设置入口后搜索框打开=" + box.IsOpen); foreach (var letter in "快捷键") io.AddInputCharacter(letter); Idle(8); Shot("入口-搜快捷键"); Press(ImGuiKey.Enter); Idle(12); Shot("入口-改键页"); Console.WriteLine($"搜快捷键回车后: 搜索框打开={box.IsOpen}，看到改键页={Has("用快捷键打开快捷搜索")}，有链接={Has("作者的 GitHub") && Has("DACT 仓库")}");
        Tap("Ctrl+Shift+T", -1); Shot("入口-录制"); Console.WriteLine("正在录制=" + hotkey.Recording); keys.Add(0x1B); hotkey.Poll(() => true); Console.WriteLine($"按 Esc: 录制={hotkey.Recording}，这一下 Esc 不关窗口={hotkey.Busy}"); keys.Clear(); hotkey.Poll(() => true); Console.Write($"刚松开还算在录制={hotkey.Busy}，"); Thread.Sleep(260); Console.WriteLine("之后恢复正常=" + !hotkey.Busy); Idle(2);
        Tap("Ctrl+Shift+T", -1); keys.UnionWith([18, 'J']); hotkey.Poll(() => true); keys.Clear(); hotkey.Poll(() => true); Idle(3); Shot("入口-改键后"); Console.WriteLine("改成 " + SearchHotkey.Name(options.Key, options.Modifiers) + "，有恢复默认=" + Has("恢复默认")); Tap("恢复默认"); Console.WriteLine("恢复成 " + SearchHotkey.Name(options.Key, options.Modifiers));
        Tap("常规"); Console.WriteLine($"切回常规后改键页还在={Has("用快捷键打开快捷搜索")}");
        foreach (var word in new[] { "快捷键", "DACT", "字体" }) { settings.searchInput = word; Idle(3); Console.WriteLine($"设置里搜“{word}”: 有改键页={Has("用快捷键打开快捷搜索")}"); if (word == "快捷键") Shot("入口-设置里搜快捷键"); }
        settings.searchInput = ""; settings.IsOpen = false; installer.IsOpen = true; Idle(6);
    }

    private static void SettingsScenario(SettingsWindow settings, CoreWindows core)
    {
        settings.IsOpen = true; settings.Position = new(120, 60); settings.Size = new(940, 680);
        Idle(6); Shot("设置-新排版");
        // “关于”页一打开就要问游戏在哪个场景，还会放音乐。这里没有游戏，跳过打开那一步，只看画得对不对
        var about = (Dalamud.Interface.Internal.Windows.Settings.Tabs.SettingsTabAbout)settings.tabs.First(x => x.Kind == Dalamud.Interface.SettingsOpenKind.About);
        about.IsOpen = true; about.creditsText = "\nDalamud\nA FFXIV Plugin Framework\n\n\nCreated by:\n\ngoat\nYour plugins were made by:\n\n示例战斗统计 by 示例作者\n"; about.creditsThrottler.Start();
        foreach (var tab in settings.tabs) { settings.setActiveTab = tab; Idle(tab == settings.tabs[^1] ? 560 : 6); Shot("设置-" + tab.Kind); }
        settings.searchInput = "窗口"; Idle(6); Shot("设置-搜索"); settings.searchInput = "";
        Tap("常规"); Console.WriteLine("点击侧栏后的设置分类: " + string.Join(",", settings.tabs.Where(x => x.IsOpen).Select(x => x.Kind)));
        // 改一项不保存，切回原版再切过来，修改应当还在；按“不保存，关闭”再打开才恢复。
        var box = (Dalamud.Interface.Internal.Windows.Settings.Widgets.SettingsEntry<bool>)settings.tabs[0].Entries.First(x => x is Dalamud.Interface.Internal.Windows.Settings.Widgets.SettingsEntry<bool>);
        var before = box.Value; Tap(box.Name.ToString()!); var changed = box.Value;
        core.Detach(); Idle(); var kept = box.Value; core.Update(true); Idle();
        Console.WriteLine($"复选框点击 {before}->{changed}，换回原版后 {kept}，再换过来 {box.Value}");
        Click(1000, 713); Console.WriteLine("点“不保存，关闭”后窗口打开: " + settings.IsOpen); settings.IsOpen = true; Idle(); Console.WriteLine("重新打开后复选框恢复: " + (box.Value == before));
        settings.Size = new(752, 610); Idle(); Shot("边界-设置最小窗口");
        settings.IsOpen = false; Idle(); settings.IsOpen = true; Idle();
        Console.WriteLine("设置关闭再打开后，打开的分类数: " + settings.tabs.Count(x => x.IsOpen));
    }

    private static void SettingsWords(SettingsWindow settings, CoreWindows core)
    {
        settings.Position = new(20, 20); settings.Size = new(940, 680); settings.IsOpen = true; Idle(6);
        foreach (var tab in settings.tabs.Where(x => x.Kind.ToString() != "About")) { settings.setActiveTab = tab; Idle(6); Look("设置-" + tab.Kind); Wide(tab.Kind.ToString()); } // “关于”要读游戏状态，离线打不开
        core.ShowSearchPage(); Idle(6); Look("设置-快捷搜索"); settings.Size = new(752, 610); Idle(6); Look("设置-最小"); Wide("快捷搜索"); settings.IsOpen = false;
    }

    private static void StyleWords(DalamudInterface ui, SkinHooks hooks, Dalamud.Interface.Style.StyleModel skin)
    {
        var config = Service<DalamudConfiguration>.Get();
        var editor = ui.styleEditorWindow; var saved = config.SavedStyles!; hooks.Enabled = false; saved.First(x => x.Name == config.ChosenStyle).Apply();
        editor.Position = new(60, 20); editor.Size = new(1040, 740); editor.SizeCondition = ImGuiCond.Always; editor.IsOpen = true; Idle(8); Look("样式-自带"); Tap(T("复制一份"));
        for (var page = 0; page < 5; page++) { Look("样式-颜色" + page); for (var i = 0; i < 9; i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 400)); } }
        Tap(T("尺寸")); for (var page = 0; page < 3; page++) { Look("样式-尺寸" + page); for (var i = 0; i < 9; i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 400)); } }
        Tap(T("毛玻璃")); Look("样式-毛玻璃"); Tap(T("角色")); Look("样式-角色");
        Tap(T("重命名")); Look("样式-重命名"); Tap(T("取消")); Tap(T("删除")); Look("样式-删除"); Tap(T("删除"), -1); editor.Size = new(890, 560); Idle(6); Look("样式-最小"); editor.IsOpen = false; Idle(); skin.Apply(); hooks.Enabled = true; Idle(3);
    }

    // 样式编辑器。和插件里一样：编辑器打开时皮肤让开，用卫月自己的样式画。
    private static void Styles(DalamudInterface ui, SkinHooks hooks, Dalamud.Interface.Style.StyleModel skin, CoreWindows core)
    {
        var config = Service<DalamudConfiguration>.Get(); var editor = ui.styleEditorWindow; var saved = config.SavedStyles!;
        hooks.Enabled = false; saved.First(x => x.Name == config.ChosenStyle).Apply();
        editor.Position = new(60, 20); editor.Size = new(1040, 740); editor.SizeCondition = ImGuiCond.Always; editor.IsOpen = true; Idle(8); Shot("样式编辑器-自带");
        string Names() => string.Join("、", saved.Select(x => x.Name)); void Say(string what) => Console.WriteLine($"{what}: 选中 {saved[editor.currentSel].Name}，使用中 {config.ChosenStyle}，列表 {Names()}");
        Tap("复制一份"); Say("复制一份"); Shot("样式编辑器-颜色");
        Tap("尺寸"); Shot("样式编辑器-尺寸"); Tap("毛玻璃"); Shot("样式编辑器-毛玻璃"); Tap("角色"); Shot("样式编辑器-角色");
        config.CharacterStyleAssignments.Add(new("示例角色", 1, "海猫茶屋") { StyleName = saved[^1].Name }); config.CharacterStyleAssignments.Add(new("另一个角色", 2, "神意之地")); Idle(3); Shot("样式编辑器-角色已指定");

        // 改尺寸后换样式：先问，选“继续编辑”不动，选“不保存”恢复，选“保存”留下
        Tap("尺寸"); float Line() => ImGui.GetStyle().WindowBorderSize; var before = Line(); var model = saved[editor.currentSel];
        for (var i = 0; i < 60 && !Has("滑块和滚动条"); i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 300)); }
        Idle(3); Shot("样式编辑器-尺寸往下"); Tap("窗口", -1); Console.WriteLine($"点窗口边框: {before} -> {Line()}，提示未保存={Has("有改动还没保存")}");
        Tap(saved[0].Name); Shot("样式编辑器-还没保存"); Tap("继续编辑"); Say("继续编辑后"); Console.WriteLine("修改还在=" + (Line() != before));
        Tap(saved[0].Name); Tap("不保存"); Say("不保存后"); Console.WriteLine($"样式里的边框没变={((Dalamud.Interface.Style.StyleModelV1)saved[3]).WindowBorderSize == before}");
        Tap(saved[3].Name); Tap("重命名"); Shot("样式编辑器-重命名"); foreach (var letter in "我的样式") io.AddInputCharacter(letter); Idle(2); Tap("确定"); Say("重命名后"); Console.WriteLine("角色指定跟着改名=" + config.CharacterStyleAssignments[0].StyleName);
        Tap("颜色"); model = saved[editor.currentSel]; var swatch = TextAt("文字"); Click(swatch.X - 36, swatch.Y); Shot("样式编辑器-取色"); var ink = ImGui.GetStyle().Colors[0]; Click(swatch.X + 80, swatch.Y + 150); Console.WriteLine($"取色后文字颜色变了={ink != ImGui.GetStyle().Colors[0]}"); var back = TextAt("改之前"); Click(back.X, back.Y + 30); Console.WriteLine($"点“改之前”恢复={ink == ImGui.GetStyle().Colors[0]}"); Click(1090, 750);

        // 直接改插件常用颜色再放弃，样式对象里不能留下修改
        Tap("保存"); Say("保存后"); Idle(3);
        var red = saved[3].BuiltInColors!.DalamudRed; for (var i = 0; i < 90 && !Has("防护职业"); i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 300)); }
        Idle(3); var spot = TextAt("红"); Click(spot.X - 28, spot.Y); var beside = TextAt("现在"); Click(beside.X - 180, beside.Y + 90); Shot("样式编辑器-改插件颜色"); Console.WriteLine($"改了插件常用的红={red != saved[3].BuiltInColors!.DalamudRed}"); Click(1090, 750);
        editor.IsOpen = false; Idle(3); Console.WriteLine($"没保存就关闭: 样式里的红恢复={red == saved[3].BuiltInColors!.DalamudRed}，正在用的红恢复={red == Dalamud.Interface.Colors.ImGuiColors.DalamudRed}"); editor.IsOpen = true; Idle(6);
        Tap("复制分享码"); var code = ImGui.GetClipboardText(); Console.WriteLine("分享码开头: " + code[..Math.Min(3, code.Length)] + " 已复制提示=" + (code.Length > 100)); Tap("导入"); Say("导入后"); ImGui.SetClipboardText("不是样式"); Tap("导入"); Console.WriteLine("无效内容提示=" + Has("剪贴板里不是有效的样式")); Shot("样式编辑器-导入失败");
        Tap("删除"); Shot("样式编辑器-删除"); Tap("删除", -1); Say("删除后");
        editor.Size = new(890, 560); Idle(6); Shot("样式编辑器-最小"); Tap("不保存，关闭"); Console.WriteLine("关闭后打开=" + editor.IsOpen); config.CharacterStyleAssignments.Clear();
        editor.IsOpen = false; Idle(); skin.Apply(); hooks.Enabled = true; Idle(3);
    }
}
#endif
