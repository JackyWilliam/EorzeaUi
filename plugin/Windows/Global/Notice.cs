using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace EorzeaUi.Windows;

// 一条提示：淡色的底、图标、一句话，右端可以带一个操作。
internal static class Notice
{
    internal enum Tone { Info, Warning, Error }

    // 点了右端的操作时返回 true。about 是指着时看的详细内容
    public static bool Draw(Tone tone, string text, string? action = null, string? about = null)
    {
        var s = GameArt.Scale;
        var (icon, color) = tone switch
        {
            Tone.Error => (FontAwesomeIcon.ExclamationTriangle, ImGuiColors.ErrorForeground),
            Tone.Warning => (FontAwesomeIcon.ExclamationTriangle, ImGuiColors.WarningForeground),
            _ => (FontAwesomeIcon.InfoCircle, ImGuiColors.DalamudOrange),
        };

        // 先量出文字占几行，底才知道画多高
        var from = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var button = action is null ? 0 : ImGuiHelpers.GetButtonSize(action).X + 8 * s;
        var left = 30 * s;
        var room = Math.Max(40 * s, width - left - button - 8 * s);
        var high = ImGui.CalcTextSize(text, false, room).Y;
        var size = new Vector2(width, Math.Max(ImGui.GetFrameHeight(), high + 8 * s) + 4 * s);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(from, from + size, ImGui.GetColorU32(color with { W = .12f }), 6 * s);
        draw.AddRect(from, from + size, ImGui.GetColorU32(color with { W = .35f }), 6 * s);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var symbol = icon.ToIconString();
            draw.AddText(from + new Vector2(15 * s, size.Y * .5f) - ImGui.CalcTextSize(symbol) * .5f, ImGui.GetColorU32(color), symbol);
        }

        ImGui.SetCursorScreenPos(from + new Vector2(left, (size.Y - high) * .5f));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + room);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        if (about is not null && ImGui.IsItemHovered()) ImGui.SetTooltip(about);

        var pressed = false;
        if (action is not null)
        {
            ImGui.SetCursorScreenPos(new(from.X + width - button, from.Y + (size.Y - ImGui.GetFrameHeight()) * .5f));
            pressed = ImGui.Button(action);
        }
        ImGui.SetCursorScreenPos(from);
        ImGui.Dummy(size);
        return pressed;
    }
}
