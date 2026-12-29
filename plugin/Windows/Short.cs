using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EorzeaUi.Windows;

// 各语言长短差很多，按中文排好的一行换成俄语、德语就可能放不下。放不下时的几种处理都在这里。
internal static class Short
{
    // 以省略号结尾，不在半个字上切断
    public static string Fit(string text, float room)
    {
        if (ImGui.CalcTextSize(text).X <= room) return text;
        int low = 0, high = text.Length;
        while (low < high) { var middle = (low + high + 1) / 2; if (ImGui.CalcTextSize(text[..middle].TrimEnd() + "…").X <= room) low = middle; else high = middle - 1; }
        if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
        return text[..low].TrimEnd() + "…";
    }

    // 直接画的一行字，right 是能画到的右边界
    public static void Draw(ImDrawListPtr draw, Vector2 at, float right, string text, uint color) => draw.AddText(at, color, Fit(text, right - at.X));

    // 只能占一行的说明。省略了的话，指着能看全文
    public static void Note(string text, Vector4 color, float room)
    {
        var fit = Fit(text, room); ImGui.TextColored(color, fit);
        if (fit != text && ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    // 从光标到右端按钮之前还剩多宽。先算好再写说明，才不会压在按钮上
    public static float Before(float button) => ImGui.GetWindowContentRegionMax().X - button - ImGui.GetStyle().ItemSpacing.X - ImGui.GetCursorPosX();

    // 可以占几行的说明
    public static void Wrapped(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color); ImGui.TextWrapped(text); ImGui.PopStyleColor();
    }

    // 这一行还放得下就接着排，放不下换行
    public static void Flow(float width, float gap)
    {
        if (ImGui.GetItemRectMax().X + gap + width <= ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X) ImGui.SameLine(0, gap);
    }
}
