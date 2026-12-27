using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.IoC.Internal;
using EorzeaUi;
using EorzeaUi.Windows;

// 换一种语言把每个窗口都走一遍。西文比中文长，这里专查三件事：字体里缺不缺字、文字有没有被切掉、有没有压在别的文字上。
// 用环境变量 LANG_CODE 选语言，每种语言各用一个进程，可以同时跑。
internal static unsafe partial class CoreWork
{
    internal static readonly string LangCode = Environment.GetEnvironmentVariable("LANG_CODE") is { Length: > 0 } code ? code : "zh";

    // 游戏里的字：平时是游戏自带的 Axis，繁体和韩文由卫月从这份 Noto 里补。离线统一用 Noto，每种语言取自己的那一套字形。
    private static ImFontPtr Noto(string assets, float size, ushort* ranges)
    {
        ImFontConfigPtr config = ImGui.ImFontConfig(); config.FontNo = LangCode switch { "tw" => 1, "zh" => 2, "ko" => 3, _ => 0 };
        return io.Fonts.AddFontFromFileTTF(Path.Combine(assets, "NotoSansCJK-Regular.ttc"), size, config, ranges);
    }

    // 游戏字体的西文比 Noto 宽两成。字宽照游戏的改过来，量出来放得下才算数；字形只是看个大概，不用一样
    private static void Widen(ImFontPtr font, Lumina.GameData game)
    {
        var axis = new FdtReader(game.GetFile("common/font/AXIS_12.fdt")!.Data); var scale = font.FontSize / 16;
        for (var i = 0; i < font.Glyphs.Size; i++) if (axis.FindGlyph((int)font.Glyphs[i].Codepoint) is { } real) font.Glyphs.Ref(i).AdvanceX = real.AdvanceWidth * scale;
        font.BuildLookupTable();
    }

    // ImGui 自己的断言。卫月里只往日志写一条警告，画面多半看不出来，所以这里专门数着，同一句只写一次
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void AssertBack(nint what, nint file, int line);
    private static readonly HashSet<string> claimed = []; private static int asserts;
    private static readonly AssertBack back = (what, _, line) =>
    {
        asserts++; var text = $"{Marshal.PtrToStringUTF8(what)}（{line} 行）";
        if (claimed.Add(text)) Console.WriteLine($"  界面断言 {text}\n" + string.Join("\n", Environment.StackTrace.Split('\n').Where(x => x.Contains("EorzeaUi") || x.Contains("CoreWork") || x.Contains("Installer")).Take(8)));
    };
    private static void Listen(nint cimgui) => ((delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(cimgui, "igCustom_SetAssertCallback"))(Marshal.GetFunctionPointerForDelegate(back));

    // 每段文字画出来的范围、可见范围和所在窗口
    private readonly record struct Drawn(string Text, Vector2 Min, Vector2 Max, Vector4 Clip, uint Root, bool Cut);
    private static readonly List<Drawn> drawn = [];
    private static bool noting;

    // room 是控件留给文字的范围，写不下时 ImGui 会切掉；没有就只看窗口的可见范围
    private static void Record(string text, Vector2 at, Vector2? room = null)
    {
        if (!noting || text.Length == 0) return;
        var window = ImGuiP.GetCurrentWindow(); var list = window.DrawList; Vector4 clip = list.ClipRectStack.Size > 0 ? list.ClipRectStack[list.ClipRectStack.Size - 1] : new(0, 0, io.DisplaySize.X, io.DisplaySize.Y);
        var size = ImGui.CalcTextSize(text);
        drawn.Add(new(text, at, at + size, clip, window.RootWindow.ID, room is { } most && size.X > most.X - at.X + 1));
    }

    private static int cuts, overlaps, shorts;
    private static string[] names = [];
    private static readonly HashSet<string> told = [];
    private static void Look(string name)
    {
        drawn.Clear(); noting = true; Frame(Away); noting = false; Shot("语言-" + LangCode + "-" + name);
        var seen = drawn.Where(x => x.Min.Y >= x.Clip.Y - 2 && x.Max.Y <= x.Clip.W + 2 && x.Min.X < x.Clip.Z && x.Max.X > x.Clip.X).ToList();
        foreach (var x in seen) if (x.Text.Length > 1 && (x.Cut || x.Max.X > x.Clip.Z + 1) && told.Add(x.Text)) { cuts++; Console.WriteLine($"  切掉 {name}: “{x.Text.Split('\n')[0]}” 宽 {x.Max.X - x.Min.X:0}，露出 {x.Clip.Z - x.Min.X:0}"); }
        foreach (var x in seen) if (x.Text.EndsWith('…') && !names.Any(y => y.StartsWith(x.Text[..^1])) && told.Add(x.Text)) { shorts++; Console.WriteLine($"  省略 {name}: “{x.Text}”"); }
        for (var i = 0; i < seen.Count; i++) for (var j = i + 1; j < seen.Count; j++)
        {
            var (a, b) = (seen[i], seen[j]); if (a.Root != b.Root || a.Text == b.Text || name == "等待") continue; // 等待对话框本来就盖在列表上
            var wide = Math.Min(Math.Min(a.Max.X, a.Clip.Z), Math.Min(b.Max.X, b.Clip.Z)) - Math.Max(a.Min.X, b.Min.X); var tall = Math.Min(a.Max.Y, b.Max.Y) - Math.Max(a.Min.Y, b.Min.Y);
            if (wide > 2 && tall > 5 && told.Add(a.Text + b.Text)) { overlaps++; Console.WriteLine($"  相叠 {name}: “{a.Text.Split('\n')[0]}” 和 “{b.Text.Split('\n')[0]}” 叠了 {wide:0}"); }
        }
    }

    // 设置页能横着滚多远。只有放不下的语言才该出现横向滚动条
    private static void Wide(string name)
    {
        ref var windows = ref ImGui.GetCurrentContext().Windows;
        for (var i = 0; i < windows.Size; i++) if (windows[i] is { Active: true, ScrollMax.X: > 0 } window && Marshal.PtrToStringUTF8((nint)window.Name)!.Contains("##content")) Console.WriteLine($"  横滚 设置-{name}: {window.ScrollMax.X:0}");
    }

    // 列表里的行要滚到看得见才点得到
    private static void Seek(string text, float x, float y)
    {
        for (var i = 0; i < 40; i++) { io.AddMouseWheelEvent(0, 1); Frame(new(x, y)); }
        for (var i = 0; i < 60 && !Has(text); i++) { io.AddMouseWheelEvent(0, -1); Frame(new(x, y)); }
        Idle(3); Tap(text);
    }

    private static void Words(DalamudInterface ui, SkinHooks hooks, SearchBox box, OptionsWindow panel, GuideWindow guide, CoreWindows core, Lumina.GameData game, Dalamud.Interface.Style.StyleModel skin)
    {
        var installer = ui.pluginWindow; var settings = ui.settingsWindow; var config = Service<DalamudConfiguration>.Get();
        Letters(game); var plugins = Service<Dalamud.Plugin.Internal.PluginManager>.Get();
        names = [.. plugins.AvailablePlugins.Concat<Dalamud.Plugin.Internal.Types.Manifest.IPluginManifest>(plugins.InstalledPlugins.Select(x => x.Manifest)).SelectMany(x => new[] { x.Name, x.Punchline, x.Description }).Where(x => x is { Length: > 0 }).Select(x => x!.ReplaceLineEndings(" "))];
        box.ToggleSearch(); box.ToggleSearch(); Idle(12);

        installer.Size = new(1140, 760); Idle(6); Look("安装器"); Seek("示例战斗统计", 420, 400); Look("安装器-详情"); Tap(T("筛选")); Look("安装器-筛选"); Click(900, 700);
        Seek("背包搜索", 420, 400); Look("安装器-可更新"); installer.categoryManager.CurrentGroupKind = PluginCategoryManager.GroupKind.Available; Idle(6); Look("安装器-所有插件");
        Seek("队伍招募筛选", 420, 400); Look("安装器-有测试版"); installer.categoryManager.CurrentGroupKind = PluginCategoryManager.GroupKind.DevTools; Idle(6); Look("安装器-开发版");
        installer.categoryManager.CurrentGroupKind = PluginCategoryManager.GroupKind.Changelog; Idle(6); Look("安装器-更新日志"); installer.categoryManager.CurrentGroupKind = PluginCategoryManager.GroupKind.Installed; Idle(6);
        installer.Size = new(830, 570); Idle(6); Look("安装器-最小"); installer.Size = new(1140, 760);
        Set(Service<Dalamud.Plugin.Internal.PluginManager>.Get(), "SafeMode", true); Idle(6); Look("安装器-安全模式"); Set(Service<Dalamud.Plugin.Internal.PluginManager>.Get(), "SafeMode", false);
        installer.loadingIndicatorKind = PluginInstallerWindow.LoadingIndicatorKind.UpdatingAll; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.InProgress; Idle(60); Look("等待");
        installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Idle; Idle(60); installer.IsOpen = false;

        settings.Position = new(20, 20); settings.Size = new(940, 680); settings.IsOpen = true; Idle(6);
        foreach (var tab in settings.tabs.Where(x => x.Kind.ToString() != "About")) { settings.setActiveTab = tab; Idle(6); Look("设置-" + tab.Kind); Wide(tab.Kind.ToString()); } // “关于”要读游戏状态，离线打不开
        core.ShowSearchPage(); Idle(6); Look("设置-快捷搜索"); settings.Size = new(752, 610); Idle(6); Look("设置-最小"); Wide("快捷搜索"); settings.IsOpen = false;

        guide.IsOpen = true; Idle(6); Look("说明"); guide.IsOpen = false; panel.IsOpen = true; panel.Position = new(300, 200); Idle(6); Look("本插件设置"); panel.IsOpen = false; Idle(6);

        box.ToggleSearch(); Idle(14); Look("搜索"); Press(ImGuiKey.DownArrow); Idle(12); Look("搜索-常用"); foreach (var letter in "update") io.AddInputCharacter(letter); Idle(12); Look("搜索-结果"); Console.WriteLine($"搜 update: {box.Results.Count} 条");
        foreach (var letter in "qzqz") io.AddInputCharacter(letter); Idle(12); Look("搜索-没有结果"); Press(ImGuiKey.Escape); Idle(14);
        // 用当前语言的说法也要搜得到
        foreach (var word in new[] { "样式编辑器", "日志窗口", "所有插件", "开发者工具", "更新日志" }) { box.Find(T(word)); if (!box.Results.Any(x => x.Title == T(word))) Console.WriteLine($"  搜不到“{T(word)}”"); }
        box.Find("");

        var data = ui.dataWindow; data.SizeCondition = ImGuiCond.Always; data.Position = new(60, 40); data.Size = new(940, 640);
        foreach (var module in data.modules) if (module.GetType().Name is "CommandWidget") { module.Ready = true; data.CurrentWidget = module; }
        data.isLoaded = true; data.IsOpen = true; Idle(6); Look("开发者工具");
        foreach (var group in new[] { "游戏界面", "角色与场景", "文字与字体", "插件与卫月", "底层" }) { Seek(T(group), 150, 400); Look("开发者工具-" + group); Tap(T(group)); }
        data.Size = new(560, 360); Idle(6); Look("开发者工具-最小"); data.Size = new(940, 640); data.IsOpen = false; Idle();

        var stats = ui.pluginStatWindow; stats.SizeCondition = ImGuiCond.Always; stats.Position = new(60, 40); stats.IsOpen = true; Dalamud.Interface.UiBuilder.DoStats = false; Idle(6); Look("性能-没打开");
        Dalamud.Interface.UiBuilder.DoStats = true; Idle(6); Look("性能-绘制"); Tap(T("更新耗时")); Look("性能-更新"); Tap(T("函数拦截")); Look("性能-拦截"); Dalamud.Interface.UiBuilder.DoStats = false; stats.IsOpen = false; Idle();

        var log = ui.consoleWindow; log.IsOpen = true; log.SizeCondition = ImGuiCond.Always; log.Position = new(60, 60); log.Size = new(1000, 620); Idle(6); Look("日志");
        for (var i = 0; i < 4; i++) ConsoleWindow.NewLogEntries.Enqueue(("[Sample] text", new(DateTimeOffset.Now, (Serilog.Events.LogEventLevel)(i + 1), null, new([]), [new("Dalamud.PluginName", new Serilog.Events.ScalarValue("Sample4"))])));
        log.showFilterToolbar = true; log.pluginFilters.Add(new() { Source = "Sample4", Level = Serilog.Events.LogEventLevel.Debug }); log.FrameworkOnUpdate(null!); Idle(6); Look("日志-筛选");
        Tap(T("设置")); Look("日志-设置"); Click(900, 700); log.Size = new(500, 400); Idle(6); Look("日志-最小"); log.pluginFilters.Clear(); log.showFilterToolbar = false; log.IsOpen = false; Idle();

        var editor = ui.styleEditorWindow; var saved = config.SavedStyles!; hooks.Enabled = false; saved.First(x => x.Name == config.ChosenStyle).Apply();
        editor.Position = new(60, 20); editor.Size = new(1040, 740); editor.SizeCondition = ImGuiCond.Always; editor.IsOpen = true; Idle(8); Look("样式-自带"); Tap(T("复制一份"));
        for (var page = 0; page < 5; page++) { Look("样式-颜色" + page); for (var i = 0; i < 9; i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 400)); } }
        Tap(T("尺寸")); for (var page = 0; page < 3; page++) { Look("样式-尺寸" + page); for (var i = 0; i < 9; i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 400)); } }
        Tap(T("毛玻璃")); Look("样式-毛玻璃"); Tap(T("角色")); Look("样式-角色");
        Tap(T("重命名")); Look("样式-重命名"); Tap(T("取消")); Tap(T("删除")); Look("样式-删除"); Tap(T("删除"), -1); editor.Size = new(890, 560); Idle(6); Look("样式-最小"); editor.IsOpen = false; Idle(); skin.Apply(); hooks.Enabled = true; Idle(3);

        // 开着窗口时换语言：标题要跟着变，画面不能出错
        guide.IsOpen = true; Idle(6); var titles = new HashSet<string>();
        foreach (var other in new[] { "zh", "en" }.Concat(Lang.Others).Append("xx")) { Lang.Use(other); Idle(3); titles.Add(guide.WindowName); }
        Lang.Use(LangCode); Idle(3); Console.WriteLine($"开着说明换了 {Lang.Others.Length + 3} 次语言，标题有 {titles.Count} 种"); guide.IsOpen = false; Idle(3);
        Console.WriteLine($"语言 {LangCode}: 切掉 {cuts} 处，相叠 {overlaps} 处，省略 {shorts} 处");
    }

    // 游戏字体里有没有这些字，以及离线用的 Noto 是不是不比游戏字体窄。要是更窄，这里量出来“放得下”就不算数。
    private static void Letters(Lumina.GameData game)
    {
        var said = Lang.Read(LangCode == "zh" ? "en" : LangCode); var all = LangCode == "zh" ? said.Keys.ToArray() : [.. said.Values];
        var axis = new FdtReader(game.GetFile("common/font/AXIS_12.fdt")!.Data); var font = ImGui.GetFont();
        var letters = all.SelectMany(x => x).Where(c => c > ' ').Distinct().Order().ToList();
        // 繁体和韩文游戏字体里本来就没有，由卫月补上；其他语言必须全都有
        var none = letters.Where(c => axis.FindGlyph(c) is null).ToList(); var missing = letters.Where(c => font.FindGlyphNoFallback(c) == null).ToList();
        Console.WriteLine($"语言 {LangCode}: 用到 {letters.Count} 个字，游戏字体没有 {none.Count} 个（{new string([.. none.Take(40)])}），离线字体没有 {missing.Count} 个（{new string([.. missing.Take(40)])}）");
        if (none.Count > 0) return;
        double Game(string text) => text.Sum(c => axis.FindGlyph(c)?.AdvanceWidth ?? 0) * 16.0 / axis.FontHeader.Size * .75;
        var lines = all.Where(x => !x.Contains('\n') && x.Length > 4).ToList();
        Console.WriteLine($"  离线字宽是游戏的 {lines.Sum(x => ImGui.CalcTextSize(x).X) / lines.Sum(Game):0.00} 倍");
    }
}
