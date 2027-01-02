using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace EorzeaUi.Windows;

// 快捷搜索露在外面的部分：各窗口左上角的入口按钮，以及改按键的那几行。只有快捷键和命令的话，没人知道有这个功能。
internal sealed class QuickSearch(Options options, SearchHotkey hotkey, GameArt art, Action open, Action guide, Action save)
{
    // 录制时的 Esc 是取消录制，不能顺带把所在的窗口也关掉，否则设置里没保存的修改就丢了。
    public bool KeepOpen => hotkey.Busy;
    public void StopRecording() => hotkey.Recording = false;

    // 放得下“快捷搜索”加上快捷键，安装器和设置的左栏都用这个宽度
    public static float Width => Room(194) * ImGuiHelpers.GlobalScale;

    public void Button()
    {
        var width = Width;
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Search, T("快捷搜索"), new Vector2(width, ImGui.GetFrameHeight()))) open();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("找插件、卫月设置、聊天命令，装了 DACT 也能搜它的功能") + (options.Search ? "\n" + T("快捷键可以在“卫月设置 → 快捷搜索”里改") : ""));
        if (!options.Search) return;
        // 快捷键直接写在按钮右端，不用悬停就能看到。组合键太长放不下时不写，不去压住名称。
        var keys = SearchHotkey.Name(options.Key, options.Modifiers); var size = MathF.Round(ImGui.GetFontSize() * .82f); var text = ImGui.CalcTextSize(keys) * (size / ImGui.GetFontSize());
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax(); var s = ImGuiHelpers.GlobalScale;
        if (text.X > width - ImGui.CalcTextSize(T("快捷搜索")).X - 48 * s) return;
        var ink = art.Skinned ? art.Theme.Ink.Note with { W = .8f } : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), size, new(MathF.Round(max.X - text.X - 11 * s), MathF.Round((min.Y + max.Y - text.Y) * .5f)), ImGui.GetColorU32(ink), keys);
    }

    public void Open() => open();

    // 现在用的快捷键；没开时为空
    public string? Shortcut => options.Search ? SearchHotkey.Name(options.Key, options.Modifiers) : null;

    // 标题栏右上角的放大镜。窗口里的内容不归我们排的时候，入口放在这里
    public TitleBarButton TitleButton() => new()
    {
        Icon = FontAwesomeIcon.Search,
        IconOffset = new(2, 1),
        Click = _ => open(),
        ShowTooltip = () => ImGui.SetTooltip(T("快捷搜索") + (Shortcut is { } keys ? "  " + keys : "")),
    };

    // 卫月设置里的“快捷搜索”页
    public void Page()
    {
        ImGui.TextWrapped(T("在一个框里找插件、卫月设置和聊天命令，装了 DACT 也能搜到它的功能。"));
        ImGui.TextWrapped(T("点左上角的“快捷搜索”按钮，或者按下面的快捷键打开。"));
        GuideButton();
        ImGuiHelpers.ScaledDummy(4); ImGui.Separator(); ImGuiHelpers.ScaledDummy(4);
        Keys();
        ImGuiHelpers.ScaledDummy(4); ImGui.Separator(); ImGuiHelpers.ScaledDummy(4);
        Author();
    }

    public void GuideButton()
    {
        if (ImGui.Button(T("查看使用说明"))) guide();
    }

    // 本插件的源码库是私有的，给别人的仓库链接用同一作者的 DACT。这一页在卫月设置里，所以要写明是哪个插件的。
    public static void Author()
    {
        ImGui.AlignTextToFramePadding(); ImGui.Text("FFUI");
        Link(T("作者的 GitHub"), "https://github.com/JackyWilliam"); Link(T("DACT 仓库"), "https://github.com/JackyWilliam/DalamudActCompat");
    }

    private static void Link(string name, string url)
    {
        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, name)) Dalamud.Utility.Util.OpenLink(url);
        // 点之前就能看到会打开哪里
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(url);
    }

    // 这几项改完马上生效，不走卫月设置的保存按钮。
    public void Keys()
    {
        var on = options.Search;
        if (ImGui.Checkbox(T("用快捷键打开快捷搜索"), ref on)) { options.Search = on; hotkey.Recording = false; save(); }
        using (ImRaii.Disabled(!on))
        {
            ImGui.AlignTextToFramePadding(); ImGui.Text(T("快捷键")); ImGui.SameLine();
            if (ImGui.Button((hotkey.Recording ? T("按下新的组合键，Esc 取消") : SearchHotkey.Name(options.Key, options.Modifiers)) + "###key", new Vector2(Math.Max(200 * ImGuiHelpers.GlobalScale, ImGuiHelpers.GetButtonSize(T("按下新的组合键，Esc 取消")).X), 0))) hotkey.Recording = !hotkey.Recording;
            var usual = new Options();
            if (options.Key != usual.Key || options.Modifiers != usual.Modifiers)
            {
                ImGui.SameLine();
                if (ImGui.Button(T("恢复默认"))) { options.Key = usual.Key; options.Modifiers = usual.Modifiers; hotkey.Recording = false; save(); }
            }
        }
        Note(T("点一下上面的按钮，再按新的组合键。DACT 的全局搜索默认是 Ctrl+Shift+K，设成一样会同时弹出两个。"));
    }

    public static void Note(string text)
    {
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 400 * ImGuiHelpers.GlobalScale); ImGui.TextColored(ImGuiColors.DalamudGrey, text); ImGui.PopTextWrapPos();
    }
}
