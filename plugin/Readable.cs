using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EorzeaUi;

// 文字和底色分不清时自动换深浅：底太深换浅字，底太浅换深字。
// 插件是按自己的配色写死颜色的，皮肤把底换成游戏的窗口和按钮后就会对不上；逐个控件去猜管不完，
// 所以等一帧画完，照实际的绘制先后算出每段字下面到底是什么颜色，再决定要不要改。
// 只改看不清的，看得清的一律不动；底下是图片、说不准颜色的也不动。
internal sealed unsafe class Readable(GameArt art)
{
    // 低于这个数才算看不清：纸面上最淡的正常灰字也有 2.8；深底上同样的数值看着更暗，所以标准高一些。
    private static float Faint(float back) => back < .2f ? 3.5f : 2.4f;
    // 深色主题上，白字有这么清楚就用白字，不换成深字。旁边的字都是白的，单独一段变黑会很突兀
    private const float Plenty = 3;
    // 改过以后，带颜色的字要达到的清楚程度
    private const float Legible = 4;
    // 平常底色的明度，用来估计“这个字原本有多清楚”，改完尽量保持主次
    private float Paper => Light(art.Theme.Ink.Slab);

    private readonly record struct Surface(Vector2 Min, Vector2 Max, Vector4 Color);
    private readonly record struct Run(int Start, int End);
    private readonly Dictionary<nint, List<Run>> texts = [];
    private readonly List<Surface> surfaces = [];
    private Dictionary<ulong, string> names = [];

    // 图片这类说不准颜色的底，用不可能出现的透明度做记号
    private static readonly Vector4 Unknown = new(0, 0, 0, -1);

    public void Note(ImDrawListPtr draw, int start)
    {
        if (draw.VtxBuffer.Size == start) return;
        if (!texts.TryGetValue((nint)draw.Handle, out var runs)) texts[(nint)draw.Handle] = runs = [];
        runs.Add(new(start, draw.VtxBuffer.Size));
    }

    // 绘制列表随窗口增减，攒多了整个清掉，平时只清内容、留着容器
    public void Clear()
    {
        if (texts.Count > 256) texts.Clear(); else foreach (var runs in texts.Values) runs.Clear();
    }

    public void Apply(IEnumerable<ImGuiWindowPtr> roots)
    {
        names = art.Textures();
        foreach (var root in roots) { surfaces.Clear(); Walk(root); }
    }

    // 子窗口画在上级窗口之上，所以带着上级的底继续往下算，出来时再还原
    private void Walk(ImGuiWindowPtr window)
    {
        var depth = surfaces.Count;
        Scan(new(window.DrawList));
        ref var children = ref window.DC.ChildWindows;
        for (var i = 0; i < children.Size; i++) if (children[i].Active && !children[i].Hidden) Walk(children[i]);
        surfaces.RemoveRange(depth, surfaces.Count - depth);
    }

    private void Scan(ImDrawListPtr draw)
    {
        var vertices = new Span<ImDrawVert>(draw.VtxBuffer.Data, draw.VtxBuffer.Size); var indices = new ReadOnlySpan<ushort>(draw.IdxBuffer.Data, draw.IdxBuffer.Size);
        texts.TryGetValue((nint)draw.Handle, out var runs); var done = -1; var sheet = ""; var last = -1;
        foreach (ref var command in new Span<ImDrawCmd>(draw.CmdBuffer.Data, draw.CmdBuffer.Size))
        {
            if (command.ElemCount == 0 || command.UserCallback != null || (ulong)command.IdxOffset + command.ElemCount > (ulong)indices.Length) continue;
            Vector2 low = new(command.ClipRect.X, command.ClipRect.Y), high = new(command.ClipRect.Z, command.ClipRect.W);
            var part = indices.Slice((int)command.IdxOffset, (int)command.ElemCount); var name = names.GetValueOrDefault(command.TextureId.Handle);
            for (var i = 0; i + 2 < part.Length;)
            {
                // 同一次绘制的三角形共用一段连续的顶点，下一次绘制从更大的序号开始，据此分开各个形状
                int first = part[i], top = Math.Max(first, Math.Max(part[i + 1], part[i + 2])), next = i + 3;
                var at = (int)command.VtxOffset + first;
                var run = runs is null ? -1 : Find(runs, at); if (run >= 0 && runs![run].End > vertices.Length) run = -1;
                if (run >= 0)
                {
                    // 一段字可能因为字体分几张贴图而隔成几条命令，只在第一次碰到时判断
                    if (run != done) { done = run; Judge(vertices, runs!, run, low, high); }
                    var stop = runs![run].End - (int)command.VtxOffset; while (next < part.Length && part[next] >= first && part[next] < stop) next += 3;
                    i = next; continue;
                }
                while (next + 2 < part.Length && Math.Min(part[next], Math.Min(part[next + 1], part[next + 2])) <= top) { top = Math.Max(top, Math.Max(part[next], Math.Max(part[next + 1], part[next + 2]))); next += 3; }
                Shape(vertices, part[i..next], (int)command.VtxOffset, name, low, high, ref sheet, ref last);
                i = next;
            }
        }
    }

    private static int Find(List<Run> runs, int vertex)
    {
        int low = 0, high = runs.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2; var run = runs[middle];
            if (vertex < run.Start) high = middle - 1; else if (vertex >= run.End) low = middle + 1; else return middle;
        }
        return -1;
    }

    // 够大、接近长方形的色块和贴图才算“底”；线条、箭头、小图标不算
    private void Shape(Span<ImDrawVert> vertices, ReadOnlySpan<ushort> part, int offset, string? name, Vector2 low, Vector2 high, ref string sheet, ref int last)
    {
        Vector2 min = new(float.MaxValue), max = new(float.MinValue), uvMin = min, uvMax = max; float area = 0;
        for (var i = 0; i < part.Length; i += 3)
        {
            ref var a = ref vertices[offset + part[i]]; ref var b = ref vertices[offset + part[i + 1]]; ref var c = ref vertices[offset + part[i + 2]];
            min = Vector2.Min(min, Vector2.Min(a.Pos, Vector2.Min(b.Pos, c.Pos))); max = Vector2.Max(max, Vector2.Max(a.Pos, Vector2.Max(b.Pos, c.Pos)));
            uvMin = Vector2.Min(uvMin, Vector2.Min(a.Uv, Vector2.Min(b.Uv, c.Uv))); uvMax = Vector2.Max(uvMax, Vector2.Max(a.Uv, Vector2.Max(b.Uv, c.Uv)));
            Vector2 u = b.Pos - a.Pos, v = c.Pos - a.Pos; area += Math.Abs(u.X * v.Y - u.Y * v.X) * .5f;
        }
        var size = max - min; ref var corner = ref vertices[offset + part[0]];
        // 纸面是一块块拼起来的，一个窗口有几百块，并成一整张，后面查找才快
        var paper = name is not null && GameArt.IsPaper(name);
        if (size.X < 1 || size.Y < 1) return;
        var solid = uvMax - uvMin == Vector2.Zero; var tone = solid || name is null ? null : art.Tone(name, uvMin, uvMax);
        // 游戏的底是九块拼的，中间那条可能只有几像素高，字正好压在上面，所以认得出的底不论大小都算
        if (tone is null && (size.X < 8 || size.Y < 8 || solid && area < size.X * size.Y * .75f)) return;
        min = Vector2.Max(min, low); max = Vector2.Min(max, high); if (min.X >= max.X || min.Y >= max.Y) return;
        var color = ImGui.ColorConvertU32ToFloat4(corner.Col);
        // 四个角颜色不同的渐变块取平均
        if (solid && part.Length == 6) { color = default; foreach (var index in part) color += ImGui.ColorConvertU32ToFloat4(vertices[offset + index].Col) / 6; }
        if (color.W < .02f) return;
        if (!solid) color = tone is { } known ? color * known : Unknown;
        if (paper && last == surfaces.Count - 1 && last >= 0 && sheet == GameArt.SheetOf(name!)) { var whole = surfaces[last]; surfaces[last] = whole with { Min = Vector2.Min(whole.Min, min), Max = Vector2.Max(whole.Max, max) }; return; }
        surfaces.Add(new(min, max, color));
        if (paper) { sheet = GameArt.SheetOf(name!); last = surfaces.Count - 1; }
    }

    // 从上往下叠出这一点的颜色。碰到说不准的，或者叠到最后也没有底，就返回空。
    private Vector4? Under(Vector2 point)
    {
        var sum = Vector3.Zero; var left = 1f;
        for (var i = surfaces.Count - 1; i >= 0; i--)
        {
            var one = surfaces[i];
            if (point.X < one.Min.X || point.X >= one.Max.X || point.Y < one.Min.Y || point.Y >= one.Max.Y) continue;
            if (one.Color.W < 0) return null;
            var alpha = Math.Min(1, one.Color.W); sum += new Vector3(one.Color.X, one.Color.Y, one.Color.Z) * alpha * left; left *= 1 - alpha;
            if (left < .03f) break;
        }
        // 窗口淡入淡出时最底下的纸也是半透明的，按已经叠到的颜色算，免得途中变来变去
        return left > .7f ? null : new Vector4(sum / (1 - left), 1);
    }

    private void Judge(Span<ImDrawVert> vertices, List<Run> runs, int index, Vector2 low, Vector2 high)
    {
        var run = runs[index]; var glyphs = (run.End - run.Start) / 4; if (glyphs == 0) return;
        var packed = vertices[run.Start].Col; if (packed >> 24 < 8) return;
        if (Shadowed(vertices, runs, index)) return;
        var ink = ImGui.ColorConvertU32ToFloat4(packed);
        // 看头、中、尾三处，一段字压在两种底上时按多数算
        Span<float> backs = stackalloc float[3]; int count = 0, faint = 0;
        foreach (var glyph in (ReadOnlySpan<int>)[0, glyphs / 2, glyphs - 1])
        {
            var point = (vertices[run.Start + glyph * 4].Pos + vertices[run.Start + glyph * 4 + 2].Pos) * .5f;
            if (point.X < low.X || point.X >= high.X || point.Y < low.Y || point.Y >= high.Y) continue;
            if (Under(point) is not { } back) return;
            backs[count] = Light(back); if (Ratio(Light(ink), backs[count]) < Faint(backs[count])) faint++; count++;
        }
        if (count == 0 || faint * 2 <= count) return;
        backs = backs[..count]; var fresh = ImGui.ColorConvertFloat4ToU32(Pick(ink, backs)) & 0xFFFFFF;
        foreach (ref var vertex in vertices[run.Start..run.End]) if ((vertex.Col & 0xFFFFFF) == (packed & 0xFFFFFF)) vertex.Col = vertex.Col & 0xFF000000 | fresh;
    }

    // 带阴影或描边的字是同一段字错开一两像素画几遍，靠边缘就能看清，连同阴影都不能改
    private static bool Shadowed(Span<ImDrawVert> vertices, List<Run> runs, int index)
    {
        var run = runs[index]; ref var mine = ref vertices[run.Start];
        for (var i = Math.Max(0, index - 10); i < Math.Min(runs.Count, index + 11); i++)
        {
            var other = runs[i]; if (i == index || other.End - other.Start != run.End - run.Start) continue;
            ref var twin = ref vertices[other.Start]; var apart = Vector2.Abs(twin.Pos - mine.Pos);
            if (twin.Uv == mine.Uv && apart.X <= 3.5f && apart.Y <= 3.5f && (twin.Col & 0xFFFFFF) != (mine.Col & 0xFFFFFF) && twin.Col >> 24 >= 8) return true;
        }
        return false;
    }

    private Vector4 Pick(Vector4 ink, ReadOnlySpan<float> backs)
    {
        var deep = art.Theme.Ink.Deep;
        var mean = 0f; foreach (var back in backs) mean += back / backs.Length;
        // 选能拉开更大差距的那一头
        var up = 1.05f / mean > mean / Light(deep) || !art.Theme.Bright && 1.05f / mean >= Plenty; var most = up ? 1.05f / mean : mean / Light(deep);
        var grey = Math.Max(ink.X, Math.Max(ink.Y, ink.Z)) - Math.Min(ink.X, Math.Min(ink.Y, ink.Z)) < .2f;
        // 正文和灰字：原来在自己的底上有多清楚，换过来还是多清楚，标题和说明才分得出主次。带颜色的字只求看清，尽量留住颜色。
        var usual = up ? Ratio(Light(ink), Paper) : Ratio(Light(ink), .06f);
        var goal = Math.Min(grey ? Math.Max(usual, Legible) : Legible, usual > 7 ? most : most * .8f);
        var end = up ? Vector4.One : grey ? deep : new(0, 0, 0, 1);
        for (var i = 1; i <= 20; i++) { var made = Vector4.Lerp(ink, end, i / 20f); if (Ratio(Light(made), mean) >= goal) return made; }
        return end;
    }

    private static float Ratio(float a, float b) => Math.Max(a, b) / Math.Min(a, b);
    // WCAG 的相对亮度，已经加上公式里的 0.05
    private static float Light(Vector4 c) => .2126f * MathF.Pow(c.X, 2.2f) + .7152f * MathF.Pow(c.Y, 2.2f) + .0722f * MathF.Pow(c.Z, 2.2f) + .05f;
}
