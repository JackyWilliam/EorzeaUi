using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal.Windows.Settings;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace EorzeaUi.Windows;

// 设置窗口：左边分类，右边内容，底部是写明后果的保存和关闭按钮。原版的保存是顶部一条只有图标的长按钮，
// 而且不保存就关掉时没有任何提示。每个设置项本身的绘制、校验和保存都沿用原窗口。
internal sealed class SettingsView(SettingsWindow window, Nav side, QuickSearch quick)
{
    private SettingsTab? active;
    // 右边显示的是我们自己加的“快捷搜索”页。原来的分类照旧开着，切回去时状态不变。
    private bool own;

    public void ShowSearchPage() { own = true; window.searchInput = string.Empty; }

    public void Draw()
    {
        var style = ImGui.GetStyle();
        var footer = ImGui.GetFrameHeight() + style.ItemSpacing.Y * 3;
        var searching = !string.IsNullOrWhiteSpace(window.searchInput);
        if (window.setActiveTab is { } requested) { Select(requested); own = false; window.setActiveTab = null; }
        // 原窗口关闭时会把所有分类标为未打开，重新打开后要再走一遍打开流程，字体预览等才会恢复。
        Select(active ?? window.tabs[0]);

        using (ImRaii.Group())
        {
            quick.Button();
            using var nav = ImRaii.Child("##nav", new Vector2(QuickSearch.Width, -footer), true, ImGuiWindowFlags.AlwaysUseWindowPadding);
            if (nav) foreach (var tab in window.tabs)
            {
                var pressed = side.Item(ShortName(tab), !searching && !own && tab == active);
                if (ShortName(tab) != tab.Title && ImGui.IsItemHovered()) ImGui.SetTooltip(tab.Title);
                if (!pressed) continue;
                Select(tab); own = false; window.searchInput = string.Empty; quick.StopRecording();
            }
            if (nav) { ImGui.Separator(); if (side.Item("快捷搜索", !searching && own)) ShowSearchPage(); }
        }
        ImGui.SameLine();
        using (ImRaii.Group())
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##search", "搜索所有设置", ref window.searchInput, 100, ImGuiInputTextFlags.AutoSelectAll);
            using var content = ImRaii.Child("##content" + (searching ? "search" : own ? "own" : active!.Title), new Vector2(0, -footer), true, ImGuiWindowFlags.AlwaysUseWindowPadding);
            if (content) { if (searching) Results(); else if (own) quick.Page(); else active!.Draw(); }
        }
        if (!searching && !own) active!.PostDraw();
        Footer(own && !searching);
    }

    // 侧栏里统一用两个字，与“常规”“插件”一样长
    internal static string ShortName(SettingsTab tab) => tab.Kind switch { SettingsOpenKind.LookAndFeel => "外观", SettingsOpenKind.Experimental => "实验", _ => tab.Title };

    private void Select(SettingsTab tab)
    {
        if (active != tab && active is { IsOpen: true }) { active.IsOpen = false; active.OnClose(); }
        active = tab;
        if (tab.IsOpen) return;
        tab.IsOpen = true; tab.OnOpen();
    }

    private void Results()
    {
        var any = false;
        foreach (var tab in window.tabs)
        {
            var found = tab.Entries.Where(entry => entry.IsVisible && entry.MatchesSearch(window.searchInput)).ToList();
            if (found.Count == 0) continue;
            any = true;
            ImGui.TextColored(ImGuiColors.DalamudOrange, ShortName(tab)); ImGui.Separator();
            foreach (var entry in found) { entry.Draw(); ImGuiHelpers.ScaledDummy(4); }
            ImGuiHelpers.ScaledDummy(8);
        }
        // 我们自己的那一页不在原窗口的清单里，单独比对
        if (new[] { "快捷搜索", "快捷键", "键位", "按键", "hotkey", "DACT" }.Any(word => word.Contains(window.searchInput.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            any = true;
            ImGui.TextColored(ImGuiColors.DalamudOrange, "快捷搜索"); ImGui.Separator(); quick.Keys(); ImGuiHelpers.ScaledDummy(8);
        }
        if (!any) ImGui.TextColored(ImGuiColors.DalamudGrey, "没有匹配的设置");
    }

    private void Footer(bool instant)
    {
        ImGui.Separator();
        var invalid = window.tabs.Any(tab => tab.Entries.Any(entry => !entry.IsValid));
        using (ImRaii.Disabled(invalid))
        {
            if (ImGui.Button("保存")) window.Save();
            ImGui.SameLine();
            if (ImGui.Button("保存并关闭")) { window.Save(); window.IsOpen = false; }
        }
        ImGui.SameLine(); ImGui.AlignTextToFramePadding();
        if (invalid) ImGui.TextColored(ImGuiColors.DalamudRed, "有设置填写有误，改正后才能保存");
        else ImGui.TextColored(ImGuiColors.DalamudGrey, instant ? "这一页改完马上生效" : "改完记得保存");
        const string close = "不保存，关闭";
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - ImGuiHelpers.GetButtonSize(close).X);
        if (ImGui.Button(close)) window.IsOpen = false;
    }
}
