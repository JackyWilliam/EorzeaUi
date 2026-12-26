using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Utility.Raii;
using Serilog;
using State = Dalamud.Interface.Internal.Windows.TitleScreenMenuWindow.State;

namespace EorzeaUi.Windows;

// 标题画面左侧的菜单，照游戏标题菜单的样子：每行 50 高、18 号字、文字背后一团暗影，指着时变成蓝光。
// 什么时候出现、有哪些项目、点了做什么，都由原窗口决定。
internal sealed class TitleMenuView(TitleScreenMenuWindow window, GameArt art)
{
    private const float RowHeight = 50, IconSize = 44, TextSize = 18;
    private readonly Dictionary<Guid, float> lit = [];
    private float shown;

    public void Draw()
    {
        if (!window.AllowDrawing || !window.showTsm.Value) { window.RestoreCursorOverride(); return; }
        // 字体里只有菜单项用到的字，项目变了要重建
        if (window.fontRebuildPending && window.titleScreenMenu.PluginEntries.Count > 0)
        {
            window.fontRebuildPending = false;
            if (window.myFontHandle.IsValueCreated) window.privateAtlas.BuildFontsAsync();
        }
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        Cursor(hovered);
        Fade(hovered);
        var entries = Entries();
        if (entries.Count == 0) return;

        var s = ImGui.GetIO().FontGlobalScale;
        using var font = window.myFontHandle.Value.Push();
        var ratio = TextSize * s / ImGui.GetFontSize();
        var width = entries.Max(entry => ImGui.CalcTextSize(entry.Name).X) * ratio;
        // 收起时只留第一个图标，窗口也只有这么大，不挡住游戏的标题画面。
        for (var i = 0; i < (window.state == State.Hide ? 1 : entries.Count); i++) Row(entries[i], i, width, ImGui.CalcTextSize(entries[i].Name).X * ratio, s);
    }

    // 指着菜单时用普通鼠标指针，移开再还给游戏，与原版相同。
    private void Cursor(bool hovered)
    {
        if (!hovered) { window.RestoreCursorOverride(); return; }
        if (Service<InterfaceManager>.GetNullable() is not { OverrideGameCursor: true } manager) return;
        manager.OverrideGameCursor = false; window.restoreCursorOverride = true;
    }

    // 展开到一半就移开时先展开完再收，不然鼠标擦过边缘会闪。状态记在原窗口里，它靠这个决定要不要抢焦点。
    private void Fade(bool hovered)
    {
        if (hovered) window.state = State.Show; else if (window.state == State.Show && shown >= 1) window.state = State.FadeOut;
        var step = window.configuration.ReduceMotions == true ? 1 : ImGui.GetIO().DeltaTime / .3f;
        shown = Math.Clamp(shown + (window.state == State.Show ? step : -step), 0, 1);
        if (window.state == State.FadeOut && shown <= 0) window.state = State.Hide;
    }

    private List<ITitleScreenMenuEntry> Entries()
    {
        var entries = new List<ITitleScreenMenuEntry>();
        foreach (var entry in window.titleScreenMenu.PluginEntries)
        {
            if (!entry.IsShowConditionSatisfied()) continue;
            var ready = entry.Texture.TryGetWrap(out var texture, out var exception);
            // 图片有问题的项目直接移除，与原版相同，否则每帧都会报错。
            if (exception is not null || ready && texture!.Width != 64 && texture.Height != 64)
            {
                Log.Error(exception, "标题菜单项 {Name} 的图片无法使用（需要 64x64），已移除", entry.Name);
                window.titleScreenMenu.RemoveEntry(entry); continue;
            }
            entries.Add(entry);
        }
        return entries;
    }

    private void Row(ITitleScreenMenuEntry entry, int index, float widest, float textWidth, float s)
    {
        var open = window.state != State.Hide; var eased = shown * shown * (3 - 2 * shown);
        ImGui.SetCursorPos(new(0, index * RowHeight * s));
        ImGui.Dummy(new Vector2(open ? widest / s + IconSize + 60 : IconSize + 10, RowHeight) * s);
        var hovered = open && ImGui.IsItemHovered();
        // 完全展开前不响应，避免刚移上去就误点。
        if (hovered && shown >= 1 && ImGui.IsItemClicked()) entry.Trigger();
        var glow = lit[entry.Id] = Math.Clamp(lit.GetValueOrDefault(entry.Id) + (hovered ? 1 : -1) * ImGui.GetIO().DeltaTime / .15f, 0, 1);

        var draw = ImGui.GetWindowDrawList(); var min = ImGui.GetItemRectMin(); var middle = min.Y + RowHeight * s * .5f;
        var icon = new Vector2(min.X + 5 * s, middle - IconSize * s * .5f);
        var text = new Vector2(icon.X + (IconSize + 12) * s, middle - TextSize * s * .5f);
        if (open)
        {
            Vector2 from = new(text.X - 30 * s, middle - 24 * s), to = new(text.X + textWidth + 30 * s, middle + 24 * s);
            art.TitleGlow(draw, from, to, false, eased * (1 - glow));
            art.TitleGlow(draw, from, to, true, eased * glow * .8f);
        }
        // 第一个图标一直看得见，其余随菜单淡入淡出
        var white = ImGui.GetColorU32(new Vector4(1, 1, 1, index == 0 ? 1 : eased));
        draw.AddImage(entry.Texture.GetWrapOrEmpty().Handle, icon, icon + new Vector2(IconSize * s), Vector2.Zero, Vector2.One, white);
        if (!open) return;
        // 白字蓝边，边框颜色是游戏标题菜单用的 UIColor 37
        var edge = ImGui.GetColorU32(new Vector4(0, .6f, 1, .13f * eased)); var font = ImGui.GetFont(); var size = TextSize * s;
        for (var x = -2; x <= 2; x++) for (var y = -2; y <= 2; y++) if (x * x + y * y is > 0 and <= 5) draw.AddText(font, size, text + new Vector2(x, y) * s, edge, entry.Name);
        draw.AddText(font, size, text, ImGui.GetColorU32(new Vector4(1, 1, 1, eased)), entry.Name);
    }
}
