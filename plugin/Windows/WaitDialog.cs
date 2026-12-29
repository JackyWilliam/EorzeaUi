using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace EorzeaUi.Windows;

// 停用、启用、安装、更新插件时的等待对话框。原版会把整个安装器盖成黑色，哪怕只有零点几秒；
// 这里只在中间弹一个游戏样式的小窗口，写明正在处理哪个插件。期间安装器和原版一样不能点。
internal sealed class WaitDialog(IInstallerProgress progress, GameArt art)
{
    // 停用一个插件往往一眨眼就完成。等一小会儿再弹，弹出来就至少停留一会儿，免得只闪一下。
    private const double Delay = .2, Least = .5;
    private const float Width = 340;

    private bool working, visible;
    private double since, shown;
    private float fade;
    // 做完以后对话框还要停留一会儿再淡出，期间写的是最后那一次
    private InstallerWork work;

    // target 是右侧正在看的插件
    public void Draw(string? target)
    {
        var now = ImGui.GetTime(); var busy = false;
        if (progress.Current(target) is { } current) { busy = true; work = current; if (!working) since = now; }
        working = busy;
        if (busy && !visible && now - since >= Delay) { visible = true; shown = now; }
        if (!busy && visible && now - shown >= Least) visible = false;
        fade = Motion.Step(fade, visible, .12f, .1f);
        if (!busy && fade <= 0) return;

        // 盖住整个窗口的透明一层，只用来挡住点击；标题栏留着，窗口还能拖动
        ImGui.SetCursorPos(new(0, ImGui.GetFrameHeight()));
        Vector2 center = ImGui.GetWindowPos() + ImGui.GetWindowSize() * .5f; ImGuiWindowPtr layer = default;
        using (var cover = ImRaii.Child("##wait", ImGui.GetContentRegionAvail(), false, ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            if ((bool)cover && fade > 0)
            {
                layer = ImGuiP.GetCurrentWindow();
                using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * Motion.Ease(fade))) Box(center);
            }
        Motion.Zoom(layer, center, .94f + .06f * Motion.Ease(fade));
    }

    private void Box(Vector2 center)
    {
        var s = GameArt.Scale; var line = ImGui.GetTextLineHeight(); var gap = 9 * s; var pad = 22 * s; var bar = 14 * s;
        // 原版在加载超过 30 秒时给出安全模式的出路，要保留
        var stuck = progress.Stuck; var (title, detail, count) = work;
        string warning = T("有插件一直没有加载完，安装器打不开。\n可以用安全模式重启游戏，再删除那个插件。");
        var note = stuck ? ImGui.CalcTextSize(warning) : default;
        var size = new Vector2(Math.Max(Math.Max(Width * s, ImGui.CalcTextSize(title).X + pad * 2), note.X + pad * 2), pad * 2 + line + gap * 1.5f + bar + (detail.Length > 0 ? line + gap : 0) + (count is null ? 0 : line + gap) + (stuck ? note.Y + ImGui.GetFrameHeight() + gap * 3 : 0));
        Vector2 min = center - size * .5f, max = min + size; min = new(MathF.Round(min.X), MathF.Round(min.Y));
        var draw = ImGui.GetWindowDrawList(); var ink = ImGui.GetColorU32(ImGuiCol.Text); var soft = ImGui.GetColorU32(ImGuiColors.DalamudGrey3);
        if (art.Skinned) art.Sheet(draw, GameArt.Paper.Window, min, max, 1);
        else { draw.AddRectFilled(min, max, ImGui.GetColorU32(ImGuiCol.PopupBg), 6 * s); draw.AddRect(min, max, ImGui.GetColorU32(ImGuiCol.Border), 6 * s); }

        var y = min.Y + pad;
        void Centered(string text, uint color)
        {
            var room = size.X - pad * 2; var width = ImGui.CalcTextSize(text).X;
            draw.PushClipRect(new(min.X + pad, y), new(max.X - pad, y + line + 2 * s), true);
            draw.AddText(new(MathF.Round(min.X + pad + Math.Max(0, (room - width) * .5f)), y), color, text);
            draw.PopClipRect(); y += line;
        }
        Centered(title, ink); y += gap;
        if (detail.Length > 0) { Centered(detail, soft); y += gap; }
        y += gap * .5f;
        // 数不出进度时，一截亮条从左到右反复经过，说明还在进行，不假装知道还剩多少
        var sweep = (float)(ImGui.GetTime() * .75 % 1) * 1.4f;
        var (from, to) = count is { } n ? (0, n.Total == 0 ? 0 : (float)n.Done / n.Total) : Motion.Calm ? (0, 1) : (sweep - .4f, sweep);
        Vector2 left = new(min.X + pad, y), right = new(max.X - pad, y + bar);
        if (art.Skinned) art.Gauge(draw, left, right, to, from);
        else
        {
            draw.AddRectFilled(left, right, ImGui.GetColorU32(ImGuiCol.FrameBg), 3 * s); var width = right.X - left.X;
            draw.AddRectFilled(new(left.X + width * Math.Clamp(from, 0, 1), left.Y), new(left.X + width * Math.Clamp(to, 0, 1), right.Y), ImGui.GetColorU32(ImGuiCol.PlotHistogram), 3 * s);
        }
        y += bar;
        if (count is { } c) { y += gap; Centered($"{c.Done} / {c.Total}", soft); }
        if (!stuck) return;
        y += gap * 1.5f;
        foreach (var text in warning.Split('\n')) { Centered(text, ImGui.GetColorU32(ImGuiColors.ErrorForeground)); y += ImGui.GetStyle().ItemSpacing.Y * .5f; }
        string restart = T("以安全模式重启"); var button = ImGuiHelpers.GetButtonSize(restart);
        ImGui.SetCursorScreenPos(new(center.X - button.X * .5f, y + gap));
        if (!ImGui.Button(restart)) return;
        var config = Service<DalamudConfiguration>.Get(); config.PluginSafeMode = true; config.ForceSave();
        global::Dalamud.Dalamud.RestartGame();
    }
}
