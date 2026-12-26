using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace EorzeaUi.Windows;

// 快捷搜索的使用说明，第一次登录后自动弹一次，像游戏里的操作指南。没有它，新用户不知道有这个功能，更不知道快捷键。
internal sealed class GuideWindow : Window
{
    private const float Wide = 470;
    private readonly Options options;
    private readonly GameArt art;
    private readonly Action search, change, save;

    public GuideWindow(Options options, GameArt art, Action search, Action change, Action save)
        : base("快捷搜索使用说明###EorzeaUiGuide", ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoDocking)
    {
        this.options = options; this.art = art; this.search = search; this.change = change; this.save = save;
        AllowPinning = false; AllowClickthrough = false;
    }

    // 关掉才算看过。弹出来还没看就重载插件或退出游戏，下次会再弹。
    public override void OnClose() { if (options.GuideSeen) return; options.GuideSeen = true; save(); }

    public override void PreDraw()
    {
        var s = ImGuiHelpers.GlobalScale; var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * new Vector2(.5f, .38f), ImGuiCond.Appearing, new Vector2(.5f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(Wide * s, 0), new Vector2(Wide * s, float.MaxValue));
    }

    public override void Draw()
    {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.TextWrapped("不用翻菜单，在一个框里就能找到插件、卫月设置和聊天命令。");
        if (Service<CommandManager>.GetNullable()?.Commands.ContainsKey("/actcompat") == true) ImGui.TextWrapped("已经装了 DACT，它的页面、悬浮窗和设置也能直接搜到。");
        ImGuiHelpers.ScaledDummy(2); ImGui.Separator(); ImGuiHelpers.ScaledDummy(4);

        Step(FontAwesomeIcon.Search, "打开", () =>
        {
            if (options.Search) { Keys(); ImGui.SameLine(0, 10 * s); ImGui.AlignTextToFramePadding(); ImGui.TextColored(ImGuiColors.DalamudGrey, "随时都能按，再按一次关闭"); }
            Soft("也可以点插件安装器、卫月设置左上角的“快捷搜索”");
        });
        Step(FontAwesomeIcon.Pen, "输入", () => { Soft("名字、用途、拼音都行，例如：更新、gengxin、gx"); Soft("没想好就按 ↓，会列出最近用过的和常用的页面"); });
        Step(FontAwesomeIcon.Check, "选择", () => Soft("↑↓ 选择，Enter 打开；带开关的那几行会直接切换"));

        ImGui.Separator(); ImGuiHelpers.ScaledDummy(2);
        if (ImGui.Button("试一试", new Vector2(110 * s, 0))) { IsOpen = false; search(); }
        ImGui.SameLine(); if (ImGui.Button("改快捷键")) { IsOpen = false; change(); }
        const string done = "知道了"; ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - 90 * s);
        if (ImGui.Button(done, new Vector2(90 * s, 0))) IsOpen = false;
        ImGui.TextColored(ImGuiColors.DalamudGrey, "以后想再看，在“卫月设置 → 快捷搜索”里");
    }

    private void Step(FontAwesomeIcon icon, string name, Action body)
    {
        var s = ImGuiHelpers.GlobalScale; var at = ImGui.GetCursorScreenPos(); var high = ImGui.GetFrameHeight(); var left = ImGui.GetCursorPosX();
        art.Symbol(ImGui.GetWindowDrawList(), icon, at + new Vector2(14 * s, high * .5f), 28 * s);
        ImGui.SetCursorPosX(left + 36 * s); ImGui.AlignTextToFramePadding(); ImGui.TextColored(ImGuiColors.DalamudOrange, name);
        ImGui.SameLine(left + 84 * s);
        using (ImRaii.Group()) body();
        ImGuiHelpers.ScaledDummy(6);
    }

    private static void Soft(string text) { ImGui.AlignTextToFramePadding(); ImGui.TextWrapped(text); }

    // 一个个按键的样子
    private void Keys()
    {
        var s = ImGuiHelpers.GlobalScale; var draw = ImGui.GetWindowDrawList(); var high = ImGui.GetFrameHeight(); var line = ImGui.GetTextLineHeight(); var ink = ImGui.GetColorU32(ImGuiCol.Text);
        var at = ImGui.GetCursorScreenPos(); var x = at.X; var parts = SearchHotkey.Name(options.Key, options.Modifiers).Split('+');
        for (var i = 0; i < parts.Length; i++)
        {
            var text = ImGui.CalcTextSize(parts[i]).X; var width = Math.Max(high, text + 16 * s);
            Vector2 min = new(MathF.Round(x), at.Y + s), max = new(MathF.Round(x + width), at.Y + high - s);
            if (art.Skinned) art.Sheet(draw, GameArt.Paper.List, min, max, 1);
            else { draw.AddRectFilled(min, max, ImGui.GetColorU32(ImGuiCol.FrameBg), 4 * s); draw.AddRect(min, max, ImGui.GetColorU32(ImGuiCol.Border), 4 * s); }
            draw.AddText(new(min.X + (max.X - min.X - text) * .5f, at.Y + (high - line) * .5f), ink, parts[i]);
            x = max.X;
            if (i == parts.Length - 1) break;
            draw.AddText(new(x + 5 * s, at.Y + (high - line) * .5f), ImGui.GetColorU32(ImGuiColors.DalamudGrey), "+"); x += 10 * s + ImGui.CalcTextSize("+").X;
        }
        ImGui.Dummy(new(x - at.X, high));
    }
}
