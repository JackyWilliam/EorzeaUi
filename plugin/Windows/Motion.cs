using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;

namespace EorzeaUi.Windows;

// 游戏窗口开关时是整体缩放加淡入淡出。ImGui 没有整窗缩放，所以等这一帧画完，再把窗口的顶点向中心收拢。
// 只改画面不改布局，点击范围和排版都不受影响。
internal static unsafe class Motion
{
    // 卫月设置里的“减少动画”
    public static bool Calm => Service<DalamudConfiguration>.GetNullable()?.ReduceMotions == true;

    // 往 0 或 1 推进一帧。打开时要收集内容，那一帧会比较长，不限制的话动画会直接跳过一大截。
    public static float Step(float value, bool show, float showTime, float hideTime)
        => Calm ? show ? 1 : 0 : Math.Clamp(value + Math.Min(ImGui.GetIO().DeltaTime, 1 / 30f) / (show ? showTime : -hideTime), 0, 1);

    public static float Ease(float value) => 1 - MathF.Pow(1 - value, 3);

    // 每帧向目标靠近，帧率高低不影响快慢
    public static float Follow(float value, float target, float time)
        => Calm || Math.Abs(target - value) < .5f ? target : value + (target - value) * (1 - MathF.Exp(-ImGui.GetIO().DeltaTime / time));

    public static void Zoom(ImGuiWindowPtr window, Vector2 center, float scale)
    {
        if (window.IsNull || scale == 1) return;
        var draw = new ImDrawListPtr(window.DrawList);
        var vertices = (ImDrawVert*)draw.VtxBuffer.Data;
        for (var i = 0; i < draw.VtxBuffer.Size; i++) vertices[i].Pos = center + (vertices[i].Pos - center) * scale;
        var commands = (ImDrawCmd*)draw.CmdBuffer.Data; var middle = new Vector4(center, center.X, center.Y);
        for (var i = 0; i < draw.CmdBuffer.Size; i++) commands[i].ClipRect = middle + (commands[i].ClipRect - middle) * scale;
        var children = window.DC.ChildWindows;
        for (var i = 0; i < children.Size; i++) if (children[i].LastFrameActive == ImGui.GetFrameCount()) Zoom(children[i], center, scale);
    }
}
