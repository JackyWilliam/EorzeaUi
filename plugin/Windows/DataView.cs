using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.Data;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Serilog;

namespace EorzeaUi.Windows;

// 开发者工具（/xldata）：左边是能搜索、分好组的工具列表，右边是工具本身。原版把四十多个工具按拼音排成一长列，
// 顶上四个按钮只有图标，其中一个连说明都没有。每个工具里面的内容仍由卫月自己画。
internal sealed class DataView(DataWindow window, Nav side)
{
    // 按类型名对应，不直接引用类型：卫月更新时增删工具，这里不会跟着出错，没列到的归到“其他”并用原名。
    private static readonly (string Title, (string Type, string Name)[] Tools)[] Groups =
    [
        ("游戏界面", [("AddonInspectorWidget", "Addon 检查器"), ("AddonWidget", "Addon 信息"), ("AddonLifecycleWidget", "Addon 生命周期"), ("AtkArrayDataBrowserWidget", "Atk 数组"), ("UldWidget", "ULD 布局"), ("TexWidget", "贴图"), ("IconBrowserWidget", "图标"), ("UiColorWidget", "界面颜色"), ("DtrBarWidget", "状态栏"), ("FlyTextWidget", "飘字"), ("ToastWidget", "浮窗提示")]),
        ("角色与场景", [("ObjectTableWidget", "对象表"), ("TargetWidget", "目标"), ("PartyListWidget", "小队"), ("BuddyListWidget", "伙伴"), ("ConditionWidget", "状态条件"), ("GaugeWidget", "职业量谱"), ("InventoryWidget", "物品栏"), ("GameInventoryTestWidget", "物品变动"), ("FateTableWidget", "FATE"), ("AetherytesWidget", "以太之光"), ("MarketBoardWidget", "市场布告板")]),
        ("文字与字体", [("SeStringCreatorWidget", "文本生成"), ("SeStringRendererTestWidget", "文本渲染"), ("NounProcessorWidget", "名词处理"), ("LogMessageMonitorWidget", "系统消息"), ("SeFontTestWidget", "游戏符号"), ("GamePrebakedFontsTestWidget", "游戏字体"), ("FontAwesomeTestWidget", "图标字体")]),
        ("插件与卫月", [("ExceptionWidget", "插件报错"), ("CommandWidget", "命令"), ("PluginIpcWidget", "插件 IPC"), ("DataShareWidget", "数据共享"), ("ConfigurationWidget", "卫月配置"), ("ServicesWidget", "服务"), ("TaskSchedulerWidget", "任务"), ("AudioWidget", "音频"), ("StartInfoWidget", "启动信息"), ("ImGuiWidget", "通知测试")]),
        ("底层", [("AddressesWidget", "地址"), ("AddressSpaceWidget", "地址空间"), ("HookWidget", "Hook 测试"), ("NetworkMonitorWidget", "网络"), ("KeyStateWidget", "键盘"), ("GamepadWidget", "手柄"), ("VfsWidget", "文件读写")]),
    ];

    private const string Rest = "其他";
    private readonly HashSet<string> open = [];
    private IDataWindowWidget? shown;
    private string find = "";

    internal static (string Group, string Name) Describe(IDataWindowWidget widget)
    {
        var type = widget.GetType().Name;
        foreach (var (title, tools) in Groups) foreach (var tool in tools) if (tool.Type == type) return (title, T(tool.Name));
        return (Rest, widget.DisplayName);
    }

    public void Draw()
    {
        var s = ImGuiHelpers.GlobalScale;
        // 用 /xldata 加名称打开时，左边也要展开到对应的那一项
        if (shown != window.CurrentWidget) { shown = window.CurrentWidget; open.Add(Describe(shown).Group); }
        if (!window.selectionCollapsed)
        {
            using (ImRaii.Group())
            {
                ImGui.SetNextItemWidth(Room(180) * s);
                ImGui.InputTextWithHint("##find", T("搜索工具"), ref find, 60, ImGuiInputTextFlags.AutoSelectAll);
                using var nav = ImRaii.Child("##nav", new Vector2(Room(180) * s, 0), true, ImGuiWindowFlags.AlwaysUseWindowPadding);
                if (nav) Navigation();
            }
            ImGui.SameLine();
        }
        using (ImRaii.Group()) { var copy = Toolbar(); Content(copy); }
    }

    private void Navigation()
    {
        var all = window.orderedModules.Select(widget => (Widget: widget, Info: Describe(widget))).ToList();
        // 列表按常用程度排，不按名称排
        var order = Groups.SelectMany(group => group.Tools.Select(tool => tool.Type)).ToList();
        if (find.Trim() is { Length: > 0 } words)
        {
            var found = all.Where(x => Matches(x.Widget, x.Info, words)).ToList();
            foreach (var (widget, info) in found) Entry(widget, info.Name, 0);
            if (found.Count == 0) ImGui.TextColored(ImGuiColors.DalamudGrey, T("没有匹配的工具"));
            return;
        }
        foreach (var title in Groups.Select(group => group.Title).Append(Rest))
        {
            var tools = all.Where(x => x.Info.Group == title).OrderBy(x => order.IndexOf(x.Widget.GetType().Name)).ToList();
            if (tools.Count == 0) continue;
            var expanded = open.Contains(title);
            if (side.Item(T(title) + "##" + title, false, expanded, tail: tools.Count.ToString()) && !open.Remove(title)) open.Add(title);
            if (expanded) foreach (var (widget, info) in tools) Entry(widget, info.Name, 14);
            ImGui.Separator();
        }
    }

    // 原名、命令里的简称、分组名也能搜到，习惯了 /xldata 简称的人照样能用
    private static bool Matches(IDataWindowWidget widget, (string Group, string Name) info, string words)
    {
        string[] texts = [info.Name, T(info.Group), widget.DisplayName, .. widget.CommandShortcuts ?? []];
        return texts.Any(text => text.Contains(words, StringComparison.OrdinalIgnoreCase));
    }

    private void Entry(IDataWindowWidget widget, string name, float indent)
    {
        if (side.Item($"{name}##{widget.GetType().Name}", window.CurrentWidget == widget, indent: indent)) window.CurrentWidget = widget;
        if (!ImGui.IsItemHovered()) return;
        var command = widget.CommandShortcuts is [var first, ..] ? $"/xldata {first}" : "";
        var original = widget.DisplayName == name ? "" : widget.DisplayName; var full = side.Cut ? name : "";
        if (command.Length + original.Length > 0) ImGui.SetTooltip(string.Join("\n", new[] { full, original, command }.Where(x => x.Length > 0)));
    }

    // 返回这一帧是否要把内容复制到剪贴板
    private bool Toolbar()
    {
        var hide = window.selectionCollapsed ? T("展开列表") : T("收起列表"); string copy = T("复制内容"), pop = T("单独窗口"), reload = T("重新读取");
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var buttons = new[] { hide, copy, pop, reload }.Sum(text => ImGuiHelpers.GetButtonSize(text).X) + gap * 3;
        var name = Describe(window.CurrentWidget).Name; var start = ImGui.GetCursorPosX(); var room = ImGui.GetContentRegionAvail().X;
        // 放不下就不写名称，左边列表里本来就标着选中的是哪个
        if (ImGui.CalcTextSize(name).X + gap * 2 + buttons <= room) { ImGui.AlignTextToFramePadding(); ImGui.TextColored(ImGuiColors.DalamudOrange, name); ImGui.SameLine(); ImGui.SetCursorPosX(start + room - buttons); }
        if (ImGui.Button(hide)) window.selectionCollapsed = !window.selectionCollapsed;
        Next(copy);
        var wanted = ImGui.Button(copy);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("把下面显示的文字复制到剪贴板"));
        Next(pop);
        if (ImGui.Button(pop) && window.popOutWindows.All(other => other.Widget != window.CurrentWidget))
            window.popOutWindows.Add(new WidgetPopOutWindow(window.windowSystem, window.CurrentWidget) { OnCloseAction = closed => window.popOutWindows.Remove(closed) });
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("把这个工具放到单独的窗口里"));
        Next(reload);
        if (ImGui.Button(reload)) { window.isLoaded = false; window.Load(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("重新读取所有工具的数据"));
        return wanted;
        void Next(string text) => Short.Flow(ImGuiHelpers.GetButtonSize(text).X, gap);
    }

    private void Content(bool copy)
    {
        using var content = ImRaii.Child("##content", Vector2.Zero, true, ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!content) return;
        if (copy) ImGui.LogToClipboard();
        // 工具大多直接读游戏内存，出错只影响它自己，不能让整个新窗口跟着退回原版
        try
        {
            if (window.CurrentWidget.Ready) window.CurrentWidget.Draw(); else ImGui.TextColored(ImGuiColors.DalamudGrey, T("数据还没准备好"));
            window.isExcept = false;
        }
        catch (Exception exception)
        {
            if (!window.isExcept) Log.Error(exception, "Could not draw data"); // 只记第一次，否则每帧一条
            window.isExcept = true;
            ImGui.TextColored(ImGuiColors.DalamudRed, T("这个工具出错了")); ImGui.TextWrapped(exception.ToString());
        }
        if (copy) ImGui.LogFinish();
    }
}
