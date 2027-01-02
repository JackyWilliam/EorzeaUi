using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.Settings;
using Dalamud.Interface.Internal.Windows.Settings.Widgets;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;

namespace EorzeaUi.Windows;

// 快捷搜索：一个框里找卫月的页面、设置、已安装的插件和聊天命令；装了 DACT 就连它的功能一起列出来。
// 交互照搬 DACT 的全局搜索：上下键选择，回车打开，开关直接在列表里切换，Esc 或点别处关闭。
// 样子照 macOS 的聚焦搜索：平时只有一条大输入框，没有标题栏和按钮，打字后结果在下面展开。颜色和图标仍是游戏的。
internal sealed class SearchBox : Window
{
    // 输入框用的字号，插件入口按它准备大字体
    internal const float InputSize = 24;
    private const float BoxWidth = 640, BarHeight = 60, ListHeight = 412, RowHeight = 40, HeadHeight = 30, NoticeHeight = 34, Edge = 8, Round = 14;
    private const ImGuiWindowFlags Look = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoDocking;
    private static string Head(int group) => T(Groups[group]);
    private static readonly string[] Groups = ["DACT", "卫月", "插件", "DACT 设置", "卫月设置", "聊天命令"];

    // Get 和 Set 有值的是开关，选中后直接切换，不离开搜索框。Set 返回是否真的切换成功。
    // Icon 不填就用这一组的图标；Owner 有值时用那个插件自己的图标。Keywords 是名称的别的叫法，Notes 是整段说明，后者碰上了只算相关。
    internal sealed record Entry(int Group, string Title, string Where, string Keywords, Action Open, Func<bool>? Get = null, Func<bool, bool>? Set = null, FontAwesomeIcon Icon = FontAwesomeIcon.None, LocalPlugin? Owner = null, string Notes = "")
    {
        public string Key => Group + "\n" + Title;
        public FontAwesomeIcon Mark => Icon != FontAwesomeIcon.None ? Icon : Group switch { 3 or 4 => FontAwesomeIcon.Cog, 5 => FontAwesomeIcon.Comment, 2 => FontAwesomeIcon.BoxOpen, _ => FontAwesomeIcon.ChevronRight };
    }

    private readonly Options options;
    private readonly DactSearch dact;
    private readonly GameArt art;
    private readonly Action openOptions, openKeys, save;
    private readonly Func<IDisposable?> large;
    private List<(Entry Entry, Matcher Matcher)> index = [];
    private List<Entry> results = [];
    // 每条结果归在哪个小标题下，和 results 一一对应
    private List<string> heads = [];
    // 打开搜索框那一刻的“最近用过”
    private List<string> recent = [];
    private string query = "", notice = "";
    private int selected;
    private double openedAt;
    private bool focus, styled, closing, place;
    // 没输入时按了下键，把常用页面展开来挑
    private bool browse;
    private float progress;
    private ImGuiWindowPtr self;
    // 选中条的位置、键盘翻动时列表要滚到哪里、结果区展开到多高
    private float bar = -1, scroll = -1, shown;
    // 每一行的位置和总高。窗口高度要在画之前就知道，所以先排好。
    private float[] tops = [];
    private float total;
    // 每个开关圆点滑到的位置
    private readonly Dictionary<string, float> knobs = [];

    public SearchBox(Options options, DactSearch dact, GameArt art, Action openOptions, Action openKeys, Func<IDisposable?> large, Action save) : base("快捷搜索###EorzeaUiSearch", Look)
    {
        // 用完就走的小窗口：Esc、再按一次快捷键、点旁边都能关，不需要叉
        ShowCloseButton = false;
        this.options = options; this.dact = dact; this.art = art; this.openOptions = openOptions; this.openKeys = openKeys; this.large = large; this.save = save;
        AllowPinning = false; AllowClickthrough = false; RespectCloseHotkey = true;
        // 开关动画自己做。卫月自带的淡入淡出更快，两套叠在一起会一顿一顿的；背景模糊是按原位置画的，缩放时会错开。
        DisableFadeInFadeOut = true; AllowBackgroundBlur = false;
    }

    internal IReadOnlyList<Entry> Results => results;
    internal IReadOnlyList<string> Heads => heads;

    public void ToggleSearch()
    {
        if (IsOpen && !closing) { Close(); return; }
        // 每次打开都重新收集，新装的插件和刚加的命令不用重启就能搜到
        recent = [.. options.Recent]; Gather(); Find(""); knobs.Clear(); browse = false; if (!IsOpen) shown = 0;
        openedAt = ImGui.GetTime(); focus = true; closing = false; place = !IsOpen; IsOpen = true; BringToFront();
    }

    // 先收起动画，画完才真正关闭。收起期间不再接收输入。
    private void Close()
    {
        if (closing) return;
        closing = true;
        if (!self.IsNull && ImGui.GetCurrentContext().ActiveIdWindow == self) ImGuiP.ClearActiveID();
    }

    public override void OnClose() { closing = false; progress = 0; }

    internal void Find(string text)
    {
        query = text; selected = 0; notice = ""; bar = -1; scroll = 0; results = []; heads = [];
        void Add(string head, IEnumerable<Entry> entries) { foreach (var entry in entries) { results.Add(entry); heads.Add(head); } }
        text = text.Trim();
        if (text.Length == 0)
        {
            // 没输入时列出最近用过的和常用的页面
            var used = recent.Select(key => index.Find(item => item.Entry.Key == key).Entry).Where(entry => entry is not null).Take(5).ToList();
            Add(T("最近用过"), used);
            foreach (var group in index.Select(item => item.Entry).Where(entry => entry.Group <= 1 && !used.Contains(entry)).GroupBy(entry => entry.Group).OrderBy(group => group.Key)) Add(Head(group.Key), group);
            return;
        }
        if (Typed(text) is { } typed) Add(Head(5), [typed]);
        var found = index.Select(item => (item.Entry, Score: Score(item.Entry, item.Matcher.Score(text)))).Where(item => item.Score > 0).OrderByDescending(item => item.Score).ToList();
        // 最像的那一组放最前，这样直接按回车打开的就是最像的那一条
        foreach (var group in found.Where(item => item.Score >= Matcher.Strong).Take(40).GroupBy(item => item.Entry.Group).OrderByDescending(group => MathF.Ceiling(group.First().Score)).ThenBy(group => group.Key))
            Add(Head(group.Key), group.Select(item => item.Entry));
        // 只在说明里碰巧提到的放在最后，不混进上面的结果
        Add(T("其他相关"), found.Where(item => item.Score < Matcher.Strong).Take(12).Select(item => item.Entry));
    }

    // 最近用过的往前排一点，但盖不过名称完全相同的
    private float Score(Entry entry, float score)
        => score is >= 48 and < 95 && recent.IndexOf(entry.Key) is >= 0 and < 10 and var place ? Math.Min(95, score + 10 - place) : score;

    // 打出完整的命令和参数时，原样执行这一句
    private static Entry? Typed(string text)
    {
        var gap = text.IndexOf(' '); var commands = Service<CommandManager>.Get();
        return text[0] == '/' && gap > 0 && commands.Commands.ContainsKey(text[..gap]) ? new(5, text, T("执行这条命令"), "", () => commands.ProcessCommand(text)) : null;
    }

    // 只记在设置文件里，下次打开时才影响排序，免得切换开关后列表当场变样
    private void Remember(Entry entry)
    {
        if (!index.Exists(item => item.Entry.Key == entry.Key)) return;
        options.Recent.Remove(entry.Key); options.Recent.Insert(0, entry.Key);
        if (options.Recent.Count > 12) options.Recent.RemoveRange(12, options.Recent.Count - 12);
        save();
    }

    // 切换一个开关可能带动别的（比如 DACT 的精简模式会关掉悬浮窗），所以整份重新收集，停在原来那一行。
    private void Toggle(Entry entry)
    {
        var done = entry.Set!(!entry.Get!()); var row = selected;
        Gather(); Find(query); selected = results.FindIndex(item => item.Key == entry.Key) is >= 0 and var same ? same : row; scroll = -1;
        if (!done) notice = F($"“{entry.Title}”没有切换成功，DACT 的解析器可能没在运行");
    }

    private void Gather() => index = [.. Collect().Select(entry => (entry, new Matcher(entry.Title, entry.Keywords, $"{entry.Where} {entry.Notes}")))];

    private IEnumerable<Entry> Collect()
    {
        CoreWindows.ShareTranslations();
        var ui = Service<DalamudInterface>.Get(); var manager = Service<PluginManager>.Get(); var commands = Service<CommandManager>.Get();
        return [.. Dact(commands), .. Pages(ui), .. Plugins(ui, manager), .. Settings(ui), .. Commands(commands, manager)];
    }

    // 功能走 DACT 公开的聊天命令，各版本都有；页面、设置和单个悬浮窗走它的搜索接口，旧版没有就只剩命令。
    // 没装或没启用时命令不存在，整组不出现。
    private IEnumerable<Entry> Dact(CommandManager commands)
    {
        const string command = "/actcompat";
        if (!commands.Commands.ContainsKey(command)) return [];
        var shared = dact.List(); var owner = Service<PluginManager>.Get().InstalledPlugins.FirstOrDefault(plugin => plugin.InternalName == "DalamudActCompat" && plugin.IsLoaded);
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
        }.Where(x => !x.Shared || shared.Count == 0).Select(x => new Entry(0, T(x.Title), T(x.Where), $"dact act {x.Title} {x.Keywords}", () => commands.ProcessCommand($"{command} {x.Verb}"), Owner: owner))
            .Concat(shared.Select(x => new Entry(x.Group == 1 ? 0 : 3, x.Title, x.Group == 1 ? T("DACT 页面") : x.Where, "dact act " + x.Keywords,
                () => dact.Open(x.Id), x.On is { } on ? () => on : null, x.On is null ? null : value => dact.Set(x.Id, value), Owner: owner)));
    }

    private IEnumerable<Entry> Pages(DalamudInterface ui)
    {
        Entry Page(string title, string where, string keywords, Action open, FontAwesomeIcon icon = FontAwesomeIcon.Cog) => new(1, T(title), T(where), keywords, open, Icon: icon);
        yield return Page("所有插件", "插件安装器", "安装 下载 plugin installer", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.AllPlugins), FontAwesomeIcon.BoxOpen);
        yield return Page("已安装插件", "插件安装器", "管理 停用 删除 installed", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.InstalledPlugins), FontAwesomeIcon.Check);
        yield return Page("可更新插件", "插件安装器", "更新 update", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.UpdateablePlugins), FontAwesomeIcon.Download);
        yield return Page("更新日志", "插件安装器", "changelog", () => ui.OpenPluginInstallerTo(PluginInstallerOpenKind.Changelogs), FontAwesomeIcon.FileAlt);
        foreach (var (title, keywords, open) in Compat.InstallerPages(ui)) yield return Page(title, "插件安装器", keywords, open, FontAwesomeIcon.BoxOpen);
        yield return Page("卫月设置", "打开设置窗口", "选项 settings", () => { ui.settingsWindow.SetSearchText(""); ui.OpenSettings(); });
        foreach (var tab in ui.settingsWindow.tabs) yield return Page(Compat.ShortName(tab), "卫月设置", tab.Title + " settings", () => { ui.settingsWindow.SetSearchText(""); ui.OpenSettingsTo(tab.Kind); }); // 留着上次的搜索词会一直停在搜索结果上
        yield return Page("日志窗口", "查看卫月和插件的日志", "log console 报错", () => ui.OpenLogWindow(), FontAwesomeIcon.FileAlt);
        yield return Page("样式编辑器", "编辑期间会暂时换回原来的样式", "颜色 style", ui.OpenStyleEditor, FontAwesomeIcon.Palette);
        yield return Page("插件耗时统计", "查看哪个插件拖慢游戏", "性能 卡顿 stats", ui.OpenPluginStats, FontAwesomeIcon.Clock);
        yield return Page("开发者工具", "查看游戏和卫月的内部数据", "数据窗口 data 开发", () => ui.OpenDataWindow(), FontAwesomeIcon.Wrench);
        yield return Page("快捷搜索的快捷键", "改成别的组合键，或者关掉", "键位 按键 改键 hotkey", openKeys, FontAwesomeIcon.Keyboard);
        yield return Page("FFUI", "FF14 皮肤开关", "皮肤 艾欧泽亚界面 eorzea", openOptions, FontAwesomeIcon.Palette);
    }

    private static IEnumerable<Entry> Plugins(DalamudInterface ui, PluginManager manager)
    {
        foreach (var plugin in manager.InstalledPlugins.OrderBy(plugin => plugin.Name, StringComparer.CurrentCulture))
        {
            var keywords = plugin.InternalName; var notes = plugin.Manifest.Punchline ?? ""; var builder = plugin.IsLoaded ? plugin.DalamudInterface?.LocalUiBuilder : null;
            if (builder?.HasMainUi == true) yield return new(2, plugin.Name, T("打开插件"), keywords, builder.OpenMain, Owner: plugin, Notes: notes);
            if (builder?.HasConfigUi == true) yield return new(2, F($"{plugin.Name} 设置"), T("打开插件设置"), keywords + " config", builder.OpenConfig, Owner: plugin, Notes: notes);
            // 没有窗口可开的，去安装器里看它的详情
            if (builder is not { HasMainUi: true } and not { HasConfigUi: true }) yield return new(2, plugin.Name, plugin.IsLoaded ? T("在安装器中查看") : T("未启用，在安装器中查看"), keywords, () => Show(ui, plugin), Owner: plugin, Notes: notes);
        }
    }

    private static void Show(DalamudInterface ui, LocalPlugin plugin)
    {
        ui.OpenPluginInstallerTo(PluginInstallerOpenKind.InstalledPlugins); ui.pluginWindow.SetSearchText(plugin.Name);
    }

    private static IEnumerable<Entry> Settings(DalamudInterface ui)
    {
        foreach (var (title, kind, part, keywords) in Compat.Unlisted) if (ui.settingsWindow.tabs.FirstOrDefault(tab => tab.Kind == kind) is { } page) yield return new(4, T(title), F($"卫月设置 · {Compat.ShortName(page)}") + (part.Length == 0 ? "" : " · " + T(part)), keywords, () => { ui.settingsWindow.SetSearchText(""); ui.OpenSettingsTo(kind); });
        foreach (var tab in ui.settingsWindow.tabs) foreach (var entry in tab.Entries)
        {
            var name = string.IsNullOrEmpty(entry.Name.Key) ? "" : entry.Name.ToString();
            if (name.Length == 0 || !entry.IsVisible) continue;
            void Open() { ui.settingsWindow.SetSearchText(name); ui.OpenSettings(); }
            var where = F($"卫月设置 · {Compat.ShortName(tab)}");
            // 停靠保存后还要改 ImGui 的开关；带校验、警告或自定义画面的也需要看到说明。这些都跳到设置窗口里改。
            if (entry is not SettingsEntry<bool> { CustomDraw: null, CheckValidity: null, CheckWarning: null, enabled: null } simple || entry.Name.Key == "DalamudSettingToggleDocking") { yield return new(4, name, where, "", Open, Notes: (entry as SettingsEntry<bool>)?.Description.ToString() ?? ""); continue; }
            var config = Service<DalamudConfiguration>.Get();
            yield return new(4, name, where, "", Open, () => simple.load(config), value =>
            {
                // 经过设置窗口里的同一项来改。窗口开着时它会跟着变，之后点保存也不会把旧值写回去。
                simple.Value = value; simple.save(value, config); config.QueueSave(); return true;
            }, Notes: simple.Description.ToString());
        }
    }

    private static IEnumerable<Entry> Commands(CommandManager commands, PluginManager manager)
    {
        var owners = manager.InstalledPlugins.GroupBy(plugin => plugin.InternalName).ToDictionary(group => group.Key, group => group.First());
        foreach (var (command, info) in commands.Commands.Where(pair => pair.Value.ShowInHelp).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var plugin = commands.GetHandlerAssemblyName(command, info) is { } name ? owners.GetValueOrDefault(name) : null; var owner = plugin?.Name ?? T("卫月");
            var help = info.HelpMessage.ReplaceLineEndings(" ");
            yield return new(5, command, help.Length == 0 ? owner : $"{owner} · {help}", "", () => commands.ProcessCommand(command), Owner: plugin);
        }
    }

    private bool Expanded => query.Length > 0 || browse;

    private void Arrange(float s)
    {
        if (tops.Length != results.Count) tops = new float[results.Count];
        var y = 4 * s;
        for (var i = 0; i < results.Count; i++)
        {
            if (i == 0 || heads[i] != heads[i - 1]) y += HeadHeight * s;
            tops[i] = y; y += RowHeight * s;
        }
        total = results.Count == 0 ? 72 * s : y + Edge * s;
    }

    // 结果区完全展开时的高度。屏幕矮的时候不能伸到画面外面去。
    private float Full(float s) => Math.Min(total, Math.Min(ListHeight * s, Math.Max(RowHeight * 3 * s, ImGui.GetMainViewport().Size.Y * (1 - Top) - (BarHeight + NoticeHeight + 16) * s)));
    private const float Top = .2f;

    public override void PreDraw()
    {
        progress = Motion.Step(progress, !closing, .14f, .09f);
        Flags = Look | (closing ? ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoFocusOnAppearing : 0);
        var s = ImGuiHelpers.GlobalScale; var viewport = ImGui.GetMainViewport();
        // 高度跟着结果多少走，但要平滑地过去，不然每打一个字窗口就跳一下。收起时保持原样，整个一起淡出。
        Arrange(s);
        if (!closing) shown = Motion.Follow(shown, Expanded ? Full(s) + (notice.Length > 0 ? NoticeHeight * s : 0) : 0, .045f);
        ImGui.SetNextWindowSize(new Vector2(BoxWidth * s, MathF.Round(BarHeight * s + shown)), ImGuiCond.Always);
        // 每次打开回到屏幕中间偏上，之后可以拖走
        if (place) ImGui.SetNextWindowPos(viewport.Pos + new Vector2((viewport.Size.X - BoxWidth * s) * .5f, viewport.Size.Y * Top), ImGuiCond.Always);
        place = false;
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * Math.Max(.01f, Motion.Ease(progress)));
        // 留白自己安排，选中条才能贴近窗口两边
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); styled = true;
        if (focus) ImGui.SetNextWindowFocus();
    }

    public override void PostDraw()
    {
        if (styled) ImGui.PopStyleVar(2);
        styled = false;
        if (progress < 1 && !self.IsNull) Motion.Zoom(self, self.Pos + self.Size * .5f, .95f + .05f * Motion.Ease(progress));
        if (closing && progress <= 0) IsOpen = false;
        // 卫月自己处理的 Esc 会直接改 IsOpen。拦下来改成先播收起动画。
        else if (!IsOpen) { IsOpen = true; Close(); }
    }

    public override void Draw()
    {
        self = ImGuiP.GetCurrentWindow();
        // Esc 要在输入框之前判断：输入框会先把它拿走
        if (!closing && ImGui.IsKeyPressed(ImGuiKey.Escape)) Close();
        var s = ImGuiHelpers.GlobalScale; var draw = ImGui.GetWindowDrawList(); Vector2 min = ImGui.GetWindowPos(), max = min + ImGui.GetWindowSize();
        art.Slab(draw, min, max, Round * s);
        Input(draw, min, s);
        // 展开到一半时结果区已经是完整大小，由窗口边缘遮住，这样滚动条不会闪出来
        var chosen = Expanded ? List(draw, min, s) : null;
        if (closing) return;
        if (!Expanded && ImGui.IsKeyPressed(ImGuiKey.DownArrow)) browse = true;
        // 点了游戏或别的窗口就关掉。刚打开的一瞬间还没拿到焦点，不能算。
        if (chosen is null) { if (ImGui.GetTime() - openedAt > .2 && !ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)) Close(); return; }
        // 回车会让输入框失去焦点，切换开关后要还给它，才能接着搜
        Remember(chosen);
        if (chosen.Set is not null) { Toggle(chosen); focus = true; return; }
        Close(); chosen.Open();
    }

    private void Input(ImDrawListPtr draw, Vector2 min, float s)
    {
        GameArt.Magnifier(draw, min + new Vector2(32, BarHeight * .5f) * s, 25 * s);
        using var font = large();
        using var clear = ImRaii.PushColor(ImGuiCol.FrameBg, 0u).Push(ImGuiCol.FrameBgHovered, 0u).Push(ImGuiCol.FrameBgActive, 0u);
        // 上下留白把整条都变成输入框，点哪里都能输入
        using var room = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(0, MathF.Floor((BarHeight * s - ImGui.GetFontSize()) * .5f))).Push(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.SetCursorPos(new Vector2(58 * s, 0)); ImGui.SetNextItemWidth((BoxWidth - 58 - 20) * s);
        var asked = focus; if (focus) { ImGui.SetKeyboardFocusHere(); focus = false; }
        var changed = ImGui.InputTextWithHint("##query", T("搜索插件、设置或命令"), ref query, 80, closing ? ImGuiInputTextFlags.ReadOnly : ImGuiInputTextFlags.None);
        // 空着按回车、点到列表空白处，ImGui 都会让输入框失去焦点。这个窗口只有一个地方能打字，马上还给它。
        // 焦点要下一帧才到，刚要过的这一帧不能再要，否则会把用户刚打的字全选中
        if (!closing && !asked && !ImGui.IsItemActive() && !ImGui.IsMouseDown(ImGuiMouseButton.Left) && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)) focus = true;
        if (!changed) return;
        browse = false; Find(query); Arrange(s);
    }

    private Entry? List(ImDrawListPtr outer, Vector2 at, float s)
    {
        var step = closing ? 0 : (ImGui.IsKeyPressed(ImGuiKey.DownArrow) ? 1 : 0) - (ImGui.IsKeyPressed(ImGuiKey.UpArrow) ? 1 : 0);
        selected = Math.Clamp(selected + step, 0, Math.Max(0, results.Count - 1));
        Entry? chosen = !closing && results.Count > 0 && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter)) ? results[selected] : null;
        var high = Full(s); var top = BarHeight * s;
        outer.AddLine(at + new Vector2(16 * s, top), at + new Vector2(BoxWidth * s - 16 * s, top), ImGui.GetColorU32(ImGuiCol.Separator));
        if (notice.Length > 0) outer.AddText(at + new Vector2(22 * s, top + high + 4 * s), ImGui.GetColorU32(ImGuiColors.DalamudRed), notice);
        if (results.Count == 0)
        {
            string nothing = T("没有找到相关的插件、设置或命令"); var size = ImGui.CalcTextSize(nothing);
            outer.AddText(at + new Vector2(MathF.Round((BoxWidth * s - size.X) * .5f), MathF.Round(top + (high - size.Y) * .5f)), ImGui.GetColorU32(ImGuiColors.DalamudGrey), nothing);
            return chosen;
        }

        ImGui.SetCursorPos(new Vector2(0, top + s));
        // 细滚动条，不要底槽
        using var slim = ImRaii.PushStyle(ImGuiStyleVar.ScrollbarSize, 7 * s).Push(ImGuiStyleVar.ScrollbarRounding, 4 * s); using var track = ImRaii.PushColor(ImGuiCol.ScrollbarBg, 0u);
        using var child = ImRaii.Child("##results", new Vector2(BoxWidth * s - 3 * s, high - s), false);
        if (!child) return chosen;
        var draw = ImGui.GetWindowDrawList(); var row = RowHeight * s; var width = ImGui.GetContentRegionAvail().X - Edge * 2 * s + 3 * s;
        Scroll(step, row, high - s, s);
        bar = bar < 0 ? tops[selected] : Motion.Follow(bar, tops[selected], .03f);
        var origin = ImGui.GetCursorScreenPos() + new Vector2(Edge * s, 0); var gold = origin + new Vector2(0, MathF.Round(bar));
        art.Pick(draw, gold, gold + new Vector2(width, row), 8 * s);

        // 鼠标动了才跟着鼠标选。只是停在那里时，不能抢走键盘选中的那一行。
        var mouse = ImGui.GetIO(); var moved = !closing && (mouse.MouseDelta != Vector2.Zero || mouse.MouseWheel != 0);
        for (var i = 0; i < results.Count; i++)
        {
            var entry = results[i];
            if (i == 0 || heads[i] != heads[i - 1]) Heading(draw, origin + new Vector2(0, tops[i] - HeadHeight * s), s, heads[i]);
            ImGui.SetCursorPos(new Vector2(Edge * s, tops[i]));
            if (ImGui.InvisibleButton("##row" + i, new Vector2(width, row)) && !closing) { chosen = entry; selected = i; }
            if (moved && ImGui.IsItemHovered()) selected = i;
            if (ImGui.IsItemVisible()) Row(draw, entry, origin + new Vector2(0, tops[i]), new(width, row), s);
        }
        // 让列表知道最后一行下面还有留白
        ImGui.SetCursorPos(new Vector2(0, total - 2 * s)); ImGui.Dummy(new Vector2(1, s));
        return chosen;
    }

    private static void Heading(ImDrawListPtr draw, Vector2 at, float s, string text)
        => draw.AddText(ImGui.GetFont(), MathF.Round(ImGui.GetFontSize() * .82f), new(at.X + 12 * s, MathF.Round(at.Y + 11 * s)), ImGui.GetColorU32(ImGuiColors.DalamudOrange), text);

    // 只在用键盘翻到看不见的地方时才滚动，并且平滑过去；用滚轮时不插手
    private void Scroll(int step, float row, float room, float s)
    {
        if (step != 0)
        {
            var now = scroll >= 0 ? scroll : ImGui.GetScrollY();
            // 往上翻到一组的第一行时，连组名一起露出来
            var first = selected == 0 || heads[selected] != heads[selected - 1];
            var above = selected == 0 ? 0 : tops[selected] - (first ? HeadHeight * s : 0); var below = tops[selected] + row + Edge * s;
            scroll = Math.Clamp(above < now ? above : below > now + room ? below - room : now, 0, Math.Max(0, total - room));
        }
        if (ImGui.GetIO().MouseWheel != 0) scroll = -1;
        if (scroll < 0) return;
        // 重新搜索后直接回到顶部，不用滑
        var next = bar < 0 ? scroll : Motion.Follow(ImGui.GetScrollY(), scroll, .045f);
        ImGui.SetScrollY(next); if (Math.Abs(next - scroll) < .5f) scroll = -1;
    }

    private void Row(ImDrawListPtr draw, Entry entry, Vector2 min, Vector2 size, float s)
    {
        var max = min + size; var middle = MathF.Round((min.Y + max.Y) * .5f); var line = ImGui.GetTextLineHeight();
        var center = new Vector2(min.X + 25 * s, middle);
        if (Picture(entry) is { } picture) { var half = new Vector2(14 * s); draw.AddImageRounded(picture, center - half, center + half, Vector2.Zero, Vector2.One, ImGui.GetColorU32(Vector4.One), 6 * s); }
        else art.Symbol(draw, entry.Mark, center, 28 * s);

        var right = max.X - 14 * s; var text = MathF.Round(middle - line * .5f);
        if (entry.Get is { } get)
        {
            var key = entry.Key; var on = get() ? 1f : 0;
            var knob = knobs[key] = Motion.Calm || !knobs.TryGetValue(key, out var was) ? on : Math.Clamp(was + ImGui.GetIO().DeltaTime / (on > .5f ? .1f : -.1f), 0, 1);
            GameArt.Switch(draw, new(right - 15 * s, middle), Motion.Ease(knob), !closing && ImGui.IsItemHovered()); right -= 44 * s;
        }
        // 名称在左、说明靠右。名称优先，说明只用剩下的地方。
        var title = min.X + 50 * s; var name = Math.Min(ImGui.CalcTextSize(entry.Title).X, right - title);
        Short.Draw(draw, new(title, text), right, entry.Title, ImGui.GetColorU32(ImGuiCol.Text));
        var room = right - title - name - 24 * s;
        if (room < 60 * s) return;
        var where = Math.Min(room, ImGui.CalcTextSize(entry.Where).X);
        Short.Draw(draw, new(right - where, text), right + 1, entry.Where, ImGui.GetColorU32(ImGuiColors.DalamudGrey));
    }

    // 卫月更新后取图标的方法对不上时，改用默认图标，搜索照常能用
    private static bool plainIcons;

    private static ImTextureID? Picture(Entry entry)
    {
        if (plainIcons || entry.Owner is not { } plugin) return null;
        try { return Compat.Icon(Service<PluginImageCache>.Get(), plugin, plugin.Manifest)?.Handle; }
        catch (Exception exception) when (CoreWindows.Outdated(exception))
        {
            plainIcons = true;
            return null;
        }
    }
}
