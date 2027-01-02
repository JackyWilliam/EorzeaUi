using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace EorzeaUi.Windows;

// 各窗口左侧边栏共用的一行。普通列表项的悬停底色和边栏底色太接近，行与行之间还有一段指着没反应的空隙，
// 所以边栏的行紧挨着排、占满整行，悬停时加深并把文字往右推一点，选中的那一行保持金色并带箭头。
internal sealed class Nav(GameArt art)
{
    // 每一行亮起的程度，移开后很快淡掉。直接跳变在快速划过时会闪。
    private readonly Dictionary<uint, float> lit = [];

    public static float RowHeight => 26 * GameArt.Scale;

    // 要引起注意的实底小标签：橙底白字，颜色与开关打开时的橙色同一系，压深一点才看得清白字。at 是右端中点。
    public static float BadgeWidth(string text) => ImGui.CalcTextSize(text).X + 14 * GameArt.Scale;

    public static void Badge(ImDrawListPtr draw, Vector2 at, string text)
    {
        var s = GameArt.Scale; var high = ImGui.GetTextLineHeight() + 2 * s; Vector2 max = new(at.X, MathF.Round(at.Y + high * .5f)), min = new(max.X - BadgeWidth(text), max.Y - high);
        draw.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(.80f, .36f, .05f, 1)), high * .5f);
        draw.AddRect(min, max, ImGui.GetColorU32(new Vector4(.42f, .2f, .06f, .8f)), high * .5f);
        draw.AddText(new(min.X + 7 * s, min.Y + s), ImGui.GetColorU32(Vector4.One), text);
    }

    // 刚画的这一行名称是否省略了一截
    public bool Cut { get; private set; }

    // caret：null 是普通一行，true/false 是展开/收起的分组。tail 是右端的数量，badge 把它画成醒目的标签，brief 是名称放不下时改用的短标签，icon 画在名称前面。
    public bool Item(string label, bool selected, bool? caret = null, float indent = 0, string? tail = null, Vector4? ink = null, bool badge = false, string? brief = null, FontAwesomeIcon? icon = null)
    {
        var s = GameArt.Scale; var id = ImGui.GetID(label); var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, RowHeight); var max = min + size;
        bool pressed;
        // 底色和文字都由这里画，原来的那份藏起来；用 Selectable 是为了保留键盘和手柄操作。
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
        using (ImRaii.PushColor(ImGuiCol.Header, 0u)) using (ImRaii.PushColor(ImGuiCol.HeaderHovered, 0u)) using (ImRaii.PushColor(ImGuiCol.HeaderActive, 0u))
            pressed = ImGui.Selectable("##" + label, false, ImGuiSelectableFlags.None, size);
        bool hovered = ImGui.IsItemHovered(), held = hovered && ImGui.IsItemActive();
        var amount = Math.Clamp(lit.GetValueOrDefault(id) + ImGui.GetIO().DeltaTime / (hovered ? .06f : -.12f), 0, 1);
        lit[id] = amount; Cut = false;
        if (!ImGui.IsItemVisible()) return pressed;

        var draw = ImGui.GetWindowDrawList(); var middle = (min.Y + max.Y) * .5f;
        if (art.Skinned) art.NavRow(draw, min, max, selected, held ? 1.25f : amount);
        else Plain(draw, min, max, selected, held, amount);
        var x = min.X + (8 + indent) * s + 4 * s * amount;
        if (caret is { } open)
        {
            if (art.Skinned) art.Arrow(draw, new(x + 4 * s, middle), open ? ImGuiDir.Down : ImGuiDir.Right, GameArt.ArrowKind.Dark, .8f * s);
            else ImGuiP.RenderArrow(draw, new(x - 2 * s, middle - ImGui.GetFontSize() * .4f), ImGui.GetColorU32(ImGuiCol.Text), open ? ImGuiDir.Down : ImGuiDir.Right, .8f);
            x += 14 * s;
        }
        if (icon is { } picture)
        {
            Symbol(draw, picture, new(x + 9 * s, middle), selected, ink);
            x += 24 * s;
        }
        // 指着时文字会往右让一点，按让过去以后的位置算放不放得下
        var name = label.Split("##")[0]; float room = max.X - 8 * s, start = x + 4 * s * (1 - amount);
        if (brief is not null && badge && start + ImGui.CalcTextSize(name).X > room - BadgeWidth(tail!) - 6 * s) tail = brief;
        if (tail is not null)
        {
            var width = badge ? BadgeWidth(tail) : ImGui.CalcTextSize(tail).X;
            if (badge) Badge(draw, new(room, middle), tail);
            else draw.AddText(new(room - width, middle - ImGui.GetTextLineHeight() * .5f), ImGui.GetColorU32(ImGuiCol.TextDisabled), tail);
            room -= width + 6 * s;
        }
        var shown = Short.Fit(name, room - start); Cut = shown != name;
        if (Cut && hovered) ImGui.SetTooltip(name);
        draw.PushClipRect(min, new(room, max.Y), true);
        draw.AddText(new(x, middle - ImGui.GetTextLineHeight() * .5f), ImGui.GetColorU32(ink ?? ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), shown);
        draw.PopClipRect();
        return pressed;
    }

    // 边栏收起后的一行：只有图标，要提醒时右上角加一个点
    public bool Mini(FontAwesomeIcon icon, string label, bool selected, Vector4? ink, bool dot)
    {
        var s = GameArt.Scale;
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, RowHeight);
        bool pressed;
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
        using (ImRaii.PushColor(ImGuiCol.Header, 0u).Push(ImGuiCol.HeaderHovered, 0u).Push(ImGuiCol.HeaderActive, 0u))
        {
            pressed = ImGui.Selectable("##" + label, false, ImGuiSelectableFlags.None, size);
        }
        if (!ImGui.IsItemVisible()) return pressed;

        var id = ImGui.GetID(label);
        var hovered = ImGui.IsItemHovered();
        var amount = Math.Clamp(lit.GetValueOrDefault(id) + ImGui.GetIO().DeltaTime / (hovered ? .06f : -.12f), 0, 1);
        lit[id] = amount;
        var draw = ImGui.GetWindowDrawList();
        if (art.Skinned) art.NavRow(draw, min, min + size, selected, amount);
        else Plain(draw, min, min + size, selected, false, amount);
        var middle = min + size * .5f;
        Symbol(draw, icon, middle, selected, ink);
        if (dot) draw.AddCircleFilled(middle + new Vector2(9, -7) * s, 3.5f * s, ImGui.GetColorU32(new Vector4(.80f, .36f, .05f, 1)), 16);
        return pressed;
    }

    private static void Symbol(ImDrawListPtr draw, FontAwesomeIcon icon, Vector2 middle, bool selected, Vector4? ink)
    {
        using var font = ImRaii.PushFont(UiBuilder.IconFont);
        var text = icon.ToIconString();
        var size = ImGui.GetFontSize() * .86f;
        var room = ImGui.CalcTextSize(text) * .86f;
        var color = ink ?? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] with { W = selected ? 1 : .72f };
        draw.AddText(ImGui.GetFont(), size, middle - room * .5f, ImGui.GetColorU32(color), text);
    }

    // 皮肤没开时用当前样式的颜色，编辑样式时正好能看到这几个颜色的效果。
    internal static void Plain(ImDrawListPtr draw, Vector2 min, Vector2 max, bool selected, bool held, float amount)
    {
        var colors = ImGui.GetStyle().Colors; var rounding = Math.Min(ImGui.GetStyle().FrameRounding, (max.Y - min.Y) * .5f);
        if (selected) draw.AddRectFilled(min, max, ImGui.GetColorU32(colors[(int)ImGuiCol.Header]), rounding);
        if (amount <= 0) return;
        var glow = colors[(int)(held ? ImGuiCol.HeaderActive : ImGuiCol.HeaderHovered)];
        draw.AddRectFilled(min, max, ImGui.GetColorU32(glow with { W = glow.W * Math.Min(1, amount) }), rounding);
    }
}
