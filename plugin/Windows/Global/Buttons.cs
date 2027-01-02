using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace EorzeaUi.Windows;

// 安装器里反复用到的几种按钮。列表每行都有好几个，全画成游戏的深色圆按钮会喧宾夺主，所以次要的只留图标。
internal static class Buttons
{
    // 主要操作的橙色；皮肤会把它叠在游戏按钮上
    private static readonly Vector4 Accent = new(.95f, .52f, .10f, .9f);

    // 皮肤把绿色底的图标按钮画成“已开启”，套一圈金环
    private static readonly Vector4 On = new(.36f, .72f, .36f, 1);

    // 卫月的图标按钮会把传进去的大小再乘一次界面缩放，先除掉
    private static Vector2 Square => new(ImGui.GetFrameHeight() / ImGuiHelpers.GlobalScale);

    // 没有底的图标，指着时才有一层浅色
    public static bool Flat(string id, FontAwesomeIcon icon, string about)
    {
        using var bare = Bare();
        var pressed = ImGuiComponents.IconButton(id, icon, size: Square);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(about);
        return pressed;
    }

    // 卫月自己画的图标按钮也要去掉底时，套在外面用
    public static ImRaii.ColorDisposable Bare()
    {
        var ink = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        return ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero)
            .Push(ImGuiCol.ButtonHovered, ink with { W = .12f })
            .Push(ImGuiCol.ButtonActive, ink with { W = .2f })
            .Push(ImGuiCol.Border, Vector4.Zero);
    }

    // 带底的图标，可以表示开着
    public static bool Round(string id, FontAwesomeIcon icon, bool on, string about)
    {
        Vector4? color = on ? On : null;
        var pressed = ImGuiComponents.IconButton(id, icon, color, color, color, Square);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(about);
        return pressed;
    }

    // 这一处最该点的那个按钮
    public static ImRaii.ColorDisposable Main() => ImRaii.PushColor(ImGuiCol.Button, Accent);
}
