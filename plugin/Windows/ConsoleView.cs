using System.Diagnostics;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Serilog.Events;

namespace EorzeaUi.Windows;

// 日志窗口：上面是筛选，中间是日志，下面是命令行和常用操作。原版把九个只有图标的按钮挤在一行。
// 日志的接收、筛选、复制、命令补全和历史都沿用原窗口，换回原版时筛选条件也还在。
internal sealed class ConsoleView(ConsoleWindow window)
{
    private static readonly LogEventLevel[] Levels = Enum.GetValues<LogEventLevel>();

    public void Draw()
    {
        var s = ImGuiHelpers.GlobalScale; var style = ImGui.GetStyle();
        var wide = ImGui.GetContentRegionAvail().X > 640 * s;
        Toolbar(wide);
        if (window.showFilterToolbar) Filters(wide);
        Problem(T("搜索"), window.exceptionLogFilter); Problem(T("高亮"), window.exceptionLogHighlight);
        var tight = Tight(); var below = ImGui.GetFrameHeight() * (tight ? 3 : 2) + style.ItemSpacing.Y * (tight ? 6 : 5);
        // 两个滚动条始终显示：随内容出现和消失会让日志区高度变化，自动滚到底就会跳。
        using (var log = ImRaii.Child("##log", new Vector2(0, -below), true, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.AlwaysVerticalScrollbar | ImGuiWindowFlags.AlwaysHorizontalScrollbar)) if (log) Lines();
        CommandLine();
        ImGui.Separator();
        Footer(tight);
    }

    private void Toolbar(bool wide)
    {
        var s = ImGuiHelpers.GlobalScale; var gap = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(Room(130) * s);
        if (Level("##level", EntryPoint.LogLevelSwitch.MinimumLevel) is { } level)
        {
            EntryPoint.LogLevelSwitch.MinimumLevel = level; window.configuration.LogLevel = level; window.configuration.QueueSave(); window.QueueRefilter();
        }
        ImGui.SameLine();
        var filters = window.pluginFilters.Count > 0 ? F($"筛选 {window.pluginFilters.Count}") : T("筛选");
        string settings = T("设置");
        var room = ImGui.GetContentRegionAvail().X - ImGuiHelpers.GetButtonSize(filters).X - ImGuiHelpers.GetButtonSize(settings).X - gap * 2;
        ImGui.SetNextItemWidth(wide ? (room - gap) * .6f : room);
        if (ImGui.InputTextWithHint("##filter", T("搜索日志，支持正则"), ref window.textFilter, 2048, ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue) || ImGui.IsItemDeactivatedAfterEdit()) window.RecompileLogFilter();
        ImGui.SameLine();
        if (wide) { ImGui.SetNextItemWidth((room - gap) * .4f); Highlight(); ImGui.SameLine(); }
        if (ImGui.Button(filters + "###filters")) window.showFilterToolbar = !window.showFilterToolbar;
        ImGui.SameLine();
        if (ImGui.Button(settings)) ImGui.OpenPopup("##settings");
        var open = ImGui.BeginPopup("##settings");
        if (open) { Settings(); ImGui.EndPopup(); }
        else if (window.settingsPopupWasOpen) window.logLinesLimit = window.configuration.LogLinesLimit; // 没点应用就关掉，改到一半的数字作废
        window.settingsPopupWasOpen = open;
    }

    private void Highlight()
    {
        if (!ImGui.InputTextWithHint("##highlight", T("高亮关键词"), ref window.textHighlight, 2048, ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue) && !ImGui.IsItemDeactivatedAfterEdit()) return;
        window.compiledLogHighlight = null; window.exceptionLogHighlight = null;
        try { if (window.textHighlight.Length > 0) window.compiledLogHighlight = new Regex(window.textHighlight, RegexOptions.IgnoreCase); }
        catch (ArgumentException exception) { window.exceptionLogHighlight = exception; }
        foreach (var entry in window.logText) entry.HighlightMatches = null;
    }

    private static LogEventLevel? Level(string id, LogEventLevel current)
    {
        LogEventLevel? chosen = null;
        using var combo = ImRaii.Combo(id, Name(current));
        if (combo) foreach (var level in Levels) if (ImGui.Selectable(Name(level), level == current)) chosen = level;
        return chosen;
        static string Name(LogEventLevel level) => level switch { LogEventLevel.Verbose => T("全部级别"), LogEventLevel.Fatal => T("只看致命"), _ => F($"{ConsoleWindow.GetTextForLogEventLevel(level)}及以上") };
    }

    private void Settings()
    {
        var config = window.configuration;
        if (ImGui.Checkbox(T("启动时打开这个窗口"), ref window.autoOpen)) { config.LogOpenAtStartup = window.autoOpen; config.QueueSave(); }
        ImGui.Text(T("保留行数")); ImGui.SetNextItemWidth(260 * ImGuiHelpers.GlobalScale);
        ImGui.SliderInt("##lines", ref window.logLinesLimit, ConsoleWindow.LogLinesMinimum, ConsoleWindow.LogLinesMaximum, "%d", ImGuiSliderFlags.Logarithmic);
        if (!ImGui.Button(T("应用"))) return;
        config.LogLinesLimit = window.logLinesLimit = Math.Max(ConsoleWindow.LogLinesMinimum, window.logLinesLimit);
        config.QueueSave(); ImGui.CloseCurrentPopup();
    }

    // 只看某些插件的日志，每个插件可以单独定级别和正则。
    private void Filters(bool wide)
    {
        var s = ImGuiHelpers.GlobalScale; ConsoleWindow.PluginFilterEntry? removed = null;
        if (!wide) { ImGui.SetNextItemWidth(-1); Highlight(); }
        foreach (var filter in window.pluginFilters)
        {
            using var id = ImRaii.PushId(filter.Source);
            if (ImGui.Button("X", new Vector2(ImGui.GetFrameHeight()))) removed = filter;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("不再单独筛选这个插件"));
            ImGui.SameLine(); ImGui.AlignTextToFramePadding(); ImGui.Text(filter.Source);
            ImGui.SameLine(210 * s); ImGui.SetNextItemWidth(Room(130) * s);
            if (Level("##level", filter.Level) is { } level) { filter.Level = level; window.QueueRefilter(); }
            ImGui.SameLine(); ImGui.SetNextItemWidth(-1);
            var pattern = filter.Filter;
            if (ImGui.InputTextWithHint("##pattern", T("只看匹配的内容，支持正则"), ref pattern, 2048, ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue) || ImGui.IsItemDeactivatedAfterEdit())
            {
                filter.Filter = pattern;
                if (filter.FilterException is null) window.QueueRefilter();
            }
            Problem(filter.Source, filter.FilterException);
        }
        if (removed is not null) { window.pluginFilters.Remove(removed); window.QueueRefilter(); }

        ImGui.SetNextItemWidth(200 * s);
        using (var combo = ImRaii.Combo("##add", T("只看某个插件"), ImGuiComboFlags.HeightLarge)) if (combo) AddFilter();
        Short.Flow(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(T("始终显示未处理的异常")).X, ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.Checkbox(T("始终显示未处理的异常"), ref window.filterShowUncaughtExceptions)) window.QueueRefilter();
    }

    private void AddFilter()
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##find", T("搜索插件"), ref window.pluginFilter, 200);
        // DalamudInternal 是卫月自身日志的来源名。
        var sources = Service<PluginManager>.Get().InstalledPlugins.Select(plugin => plugin.Manifest.InternalName).Order().Prepend("DalamudInternal")
            .Where(name => name.Contains(window.pluginFilter, StringComparison.OrdinalIgnoreCase) && window.pluginFilters.All(filter => filter.Source != name)).ToList();
        if (sources.Count == 0) ImGui.TextColored(ImGuiColors.DalamudGrey, T("没有可添加的插件"));
        foreach (var name in sources)
        {
            if (!ImGui.Selectable(name == "DalamudInternal" ? T("卫月自身") : name)) continue;
            window.pluginFilters.Add(new() { Source = window.selectedSource = name, Filter = string.Empty, Level = LogEventLevel.Debug }); window.QueueRefilter();
        }
    }

    private static void Problem(string where, Exception? exception)
    {
        if (exception is not null) ImGui.TextColored(ImGuiColors.DalamudRed, F($"{where}的正则写错了：{exception.Message}"));
    }

    private void Lines()
    {
        var entries = window.filteredLogEntries;
        if (entries.Count == 0) { ImGui.TextColored(ImGuiColors.DalamudGrey, window.logText.Count == 0 ? T("还没有日志") : T("没有符合条件的日志")); return; }
        var s = ImGuiHelpers.GlobalScale; var last = 0f; var lineHeight = 0f;
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero)) using (ImRaii.PushFont(InterfaceManager.MonoFont))
        {
            var draw = ImGui.GetWindowDrawList(); var ink = ImGui.GetColorU32(ImGuiCol.Text); var mark = ImGui.GetColorU32(ImGuiColors.DalamudOrange); var rule = ImGui.GetColorU32(ImGuiColors.DalamudGrey with { W = .22f });
            var left = ImGui.GetCursorPosX(); var level = left + ImGui.CalcTextSize("00:00:00.000").X + 12 * s; var body = level + Levels.Max(x => ImGui.CalcTextSize(ConsoleWindow.GetTextForLogEventLevel(x)).X) + 12 * s;
            window.clipperPtr.Begin(entries.Count);
            while (window.clipperPtr.Step())
            {
                for (var i = window.clipperPtr.DisplayStart; i < window.clipperPtr.DisplayEnd; i++)
                {
                    // 缓冲满了以后旧行会被挤掉。减去这一帧挤掉的行数，画面上的内容才不会往上窜。
                    var entry = entries[Math.Max(i - window.newRolledLines, 0)];
                    var at = ImGui.GetCursorScreenPos();
                    Row(entry); window.HandleCopyMode(i, entry);
                    // 一条日志可能有很多行，细线只画在每条的开头
                    if (!entry.IsMultiline) draw.AddLine(at, new(ImGui.GetItemRectMax().X, at.Y), rule);
                    if (!entry.IsMultiline)
                    {
                        ImGui.SameLine(left); ImGui.TextColored(ImGuiColors.DalamudGrey, entry.TimestampString);
                        ImGui.SameLine(level); ImGui.TextColored(Ink(entry.Level), ConsoleWindow.GetTextForLogEventLevel(entry.Level));
                    }
                    ImGui.SameLine(body);
                    entry.HighlightMatches ??= (window.compiledLogHighlight ?? window.compiledLogFilter)?.Matches(entry.Line);
                    if (entry.HighlightMatches is { } matches) window.DrawHighlighted(entry.Line, matches, ink, mark); else ImGui.Text(entry.Line);
                    lineHeight = ImGui.GetCursorPosY() - last; last = ImGui.GetCursorPosY();
                }
            }
            window.clipperPtr.End();
        }
        var bottom = ImGui.GetScrollY() >= ImGui.GetScrollMaxY();
        if (!window.autoScroll || !bottom) ImGui.SetScrollY(ImGui.GetScrollY() - lineHeight * window.newRolledLines);
        else ImGui.SetScrollHereY(1);
    }

    // 整行的底色：错误偏红、警告偏黄，选中复制的行用列表的金色。
    private static void Row(ConsoleWindow.LogEntry entry)
    {
        Vector4 back = entry.SelectedForCopy ? new(1, .78f, .25f, .6f) : entry.Level switch
        {
            LogEventLevel.Fatal => new(.80f, .12f, .06f, .38f), LogEventLevel.Error => new(.80f, .12f, .06f, .2f), LogEventLevel.Warning => new(.95f, .62f, .05f, .22f), _ => Vector4.Zero,
        };
        using var a = ImRaii.PushColor(ImGuiCol.Header, back); using var b = ImRaii.PushColor(ImGuiCol.HeaderHovered, back with { W = back.W + .06f }); using var c = ImRaii.PushColor(ImGuiCol.HeaderActive, back with { W = back.W + .1f });
        ImGui.Selectable("###row", true, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap);
    }

    private static Vector4 Ink(LogEventLevel level) => level switch
    {
        LogEventLevel.Error or LogEventLevel.Fatal => ImGuiColors.DalamudRed, LogEventLevel.Warning => ImGuiColors.DalamudOrange, _ => ImGuiColors.DalamudGrey,
    };

    private void CommandLine()
    {
        string send = T("发送");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ImGuiHelpers.GetButtonSize(send).X - ImGui.GetStyle().ItemSpacing.X);
        var hint = window.lastCmdSuccess switch { true => T("已执行。继续输入命令"), false => T("上一条没有执行成功，原因见日志"), null => T("输入命令，Tab 补全，↑ ↓ 翻历史") };
        bool entered;
        using (ImRaii.PushColor(ImGuiCol.TextDisabled, ImGuiColors.DalamudRed, window.lastCmdSuccess == false))
            entered = ImGui.InputTextWithHint("##command", hint, ref window.commandText, 255,
                ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CallbackCompletion | ImGuiInputTextFlags.CallbackHistory | ImGuiInputTextFlags.CallbackEdit, window.CommandInputCallback);
        ImGui.SetItemDefaultFocus();
        // 回车后光标留在输入框，可以接着输
        if (entered) ImGui.SetKeyboardFocusHere(-1);
        ImGui.SameLine();
        if (!ImGui.Button(send) && !entered || window.commandText.Length == 0) return;
        // 把输入的命令也记进日志，和它的结果排在一起
        ConsoleWindow.NewLogEntries.Enqueue((window.commandText, new LogEvent(DateTimeOffset.Now, LogEventLevel.Information, null, new MessageTemplate(string.Empty, []), [])));
        window.ProcessCommand();
    }

    // 底部左边四个控件加上右端的结束按钮，一行放不放得下。结束按钮按两种说法里长的算，点过一次后不会突然换行
    private static bool Tight()
    {
        var style = ImGui.GetStyle();
        var left = new[] { T("清空"), T("复制全部") }.Sum(x => ImGuiHelpers.GetButtonSize(x).X) + new[] { T("选行复制"), T("自动滚动") }.Sum(x => ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize(x).X);
        var kill = new[] { T("再点一次，立即结束"), T("结束游戏") }.Max(x => ImGuiHelpers.GetButtonSize(x).X);
        return left + kill + style.ItemSpacing.X * 4 > ImGui.GetContentRegionAvail().X;
    }

    private void Footer(bool tight)
    {
        if (ImGui.Button(T("清空"))) window.QueueClear();
        ImGui.SameLine();
        if (ImGui.Button(T("复制全部"))) window.CopyFilteredLogEntries(false);
        ImGui.SameLine();
        if (ImGui.Checkbox(T("选行复制"), ref window.copyMode) && !window.copyMode) foreach (var entry in window.filteredLogEntries) entry.SelectedForCopy = false;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("勾选后，在日志上按住鼠标拖动，松手即复制"));
        ImGui.SameLine();
        if (ImGui.Checkbox(T("自动滚动"), ref window.autoScroll)) { window.configuration.LogAutoScroll = window.autoScroll; window.configuration.QueueSave(); }

        // 强制结束游戏进程，不会保存任何东西，所以保留原版的两步确认。
        var kill = window.killGameArmed ? T("再点一次，立即结束") : T("结束游戏");
        var end = ImGui.GetWindowContentRegionMax().X - ImGuiHelpers.GetButtonSize(kill).X; if (tight) ImGui.SetCursorPosX(end); else ImGui.SameLine(end);
        using var red = ImRaii.PushColor(ImGuiCol.Button, new Vector4(.62f, .12f, .08f, 1), window.killGameArmed);
        if (!ImGui.Button(kill + "###kill")) return;
        if (window.killGameArmed) Process.GetCurrentProcess().Kill(); else window.killGameArmed = true;
    }
}
