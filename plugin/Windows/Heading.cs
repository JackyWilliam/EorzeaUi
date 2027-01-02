using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EorzeaUi.Windows;

// 比正文大一号的标题。把普通字号放大来写边缘发虚，所以借用快捷搜索那份本来就大的字体，缩小着写。
internal sealed class Heading(Func<IDisposable> large)
{
    public static float Size => MathF.Round(ImGui.GetFontSize() * 1.25f);

    public void Draw(ImDrawListPtr draw, float size, Vector2 at, uint color, string text)
    {
        using var crisp = large();
        draw.AddText(ImGui.GetFont(), size, at, color, text);
    }

    // 占一行，超出 room 的部分省略。返回画了多宽
    public float Line(string text, float room)
    {
        var grow = Size / ImGui.GetFontSize();
        var fit = Short.Fit(text, room / grow);
        var width = ImGui.CalcTextSize(fit).X * grow;
        Draw(ImGui.GetWindowDrawList(), Size, ImGui.GetCursorScreenPos(), ImGui.GetColorU32(ImGuiCol.Text), fit);
        ImGui.Dummy(new(width, Size));
        if (fit != text && ImGui.IsItemHovered()) ImGui.SetTooltip(text);
        return width;
    }
}
