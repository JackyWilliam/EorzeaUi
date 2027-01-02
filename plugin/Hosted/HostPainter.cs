using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using EorzeaUi.Windows;

namespace EorzeaUi.Hosted;

// 皮肤画到按钮和弹窗时会来问：这一个属于托管的窗口吗，该画成什么样
internal interface IHostSkin
{
    // 正在画托管的窗口
    bool Drawing { get; }

    // 侧栏那种占满一行的按钮；空表示不是。值是选没选中
    bool? Row(Vector4 fill, Vector4 hover);

    // 按钮底色的意思换成皮肤认得的颜色；空就是普通按钮
    Vector4? Meaning(Vector4 fill);

    // 输入框的底色
    bool Input(uint color);

    // 刚画好一个深色按钮，接下来写在它上面的字要用浅色。small 是只放得下一个图标的那种
    void Dark(Vector2 min, Vector2 max, bool small, bool lit);

    // 托管窗口的正中，它的对话框都放在这里
    Vector2 Center { get; }
}

// 把国服安装器手画的每一笔认出来，换成游戏的样子。只看颜色的名字和形状，不看是哪一页、哪个类画的，
// 所以他加页面、换排版都能跟着变；认不出来的那一笔照原样画。
internal sealed class HostPainter(GameArt art, HostPalette palette, Heading heading) : IDrawWatcher, IHostSkin
{
    // 皮肤用绿色底表示“已开启”的图标按钮，画成套金环的样子
    private static readonly Vector4 On = new(.36f, .72f, .36f, 1);
    private static readonly Vector4 Danger = new(.86f, .16f, .10f, 1);

    private readonly record struct Box(nint Draw, Vector2 Min, Vector2 Max, uint Color, float Rounding, ImDrawFlags Flags);

    private bool started;
    private Box? track;
    private Box? trough;
    private Box? field;
    private (Vector2 Min, Vector2 Max, bool Small, bool Lit)? dark;
    private (Vector2 Min, Vector2 Max)? gold;
    private float sideEnd;

    // 侧栏底部那张“当前方案”卡片，平时是输入框的底色，指着时换一种，要靠编号认出还是它
    private uint card;

    public bool Drawing { get; private set; }

    public Vector2 Center { get; private set; }

    public void Begin()
    {
        Drawing = true;
        Center = ImGui.GetWindowPos() + ImGui.GetWindowSize() * .5f;
        (started, track, trough, field, dark, gold) = (false, null, null, null, null, null);
        sideEnd = 0;
    }

    public void End()
    {
        Settle();
        Drawing = false;
    }

    public bool? Row(Vector4 fill, Vector4 hover)
    {
        if (palette.Is(fill, "Selected") && palette.Is(hover, "Selected")) return true;
        return fill.W == 0 && palette.Is(hover, "RowHover") ? false : null;
    }

    public bool Input(uint color) => palette.Is(color, "Control") || palette.Is(color, "Hover") || palette.Is(color, "Pressed");

    public Vector4? Meaning(Vector4 fill)
    {
        if (palette.Is(fill, "Control")) return null;
        if (palette.Is(fill, "Selected")) return On;
        if (palette.Is(fill, "AccentFill")) return art.Theme.Ink.Main;
        // 危险按钮的底是很淡的错误色，直接叠在深色按钮上看不出来
        if (palette["Error"] is { } error && Vector3.Distance(new(fill.X, fill.Y, fill.Z), new(error.X, error.Y, error.Z)) < .01f) return Danger;
        return fill;
    }

    public void Dark(Vector2 min, Vector2 max, bool small, bool lit) => dark = (min, max, small, lit);

    public bool Filled(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color, float rounding, ImDrawFlags flags)
    {
        Start();
        var s = GameArt.Scale;
        var size = max - min;
        if (Progress(draw, min, max, color)) return true;
        Settle();

        // 两头全圆、宽是高的两倍左右：开关的底。先不画，等后面的圆点来了才知道开到哪里
        if (rounding >= size.Y * .49f && size.Y is var high && high > 12 * s && high < 26 * s && size.X > high * 1.6f && size.X < high * 2.3f)
        {
            track = Keep(draw, min, max, color, rounding, flags);
            return true;
        }

        // 进度条的底槽：很矮很长的一条，后面会接着画已完成的那一截
        if (size.Y <= 5 * s && size.X > 40 * s && palette.Is(color, "Hover"))
        {
            trough = Keep(draw, min, max, color, rounding, flags);
            return true;
        }

        if (size.Y < 14 * s) return false;

        // 整块的面板和一行的悬停底有时算出来是同一种颜色，靠高矮区分：列表里最高的一行也不到这么高
        if (size.Y > 160 * s && Panel(draw, min, max, color, rounding, flags)) return true;
        if (Card(draw, min, max, color)) return true;
        if (palette.Is(color, "Selected"))
        {
            art.NavRow(draw, min, max, true, 0);
            gold = (min, max);
            return true;
        }
        if (palette.Is(color, "RowHover") || palette.Is(color, "Hover"))
        {
            // 悬停的底是给一行字高的边栏配的，铺在两行高的插件条目上太重，减半
            art.NavRow(draw, min, max, false, size.Y > 40 * s ? .5f : 1);
            return true;
        }
        if (palette.Is(color, "Control")) return Control(draw, min, max, flags);
        return Panel(draw, min, max, color, rounding, flags);
    }

    // 侧栏和详情栏的底：照原样铺，在和列表相接的那一边加一道竖着的刻痕
    private bool Panel(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color, float rounding, ImDrawFlags flags)
    {
        if (palette.Is(color, "Sunken"))
        {
            sideEnd = max.X;
            draw.AddRectFilled(min, max, color, rounding, flags);
            art.Groove(draw, max.X, min.Y, max.Y);
            return true;
        }
        if (palette.Is(color, "Raised"))
        {
            draw.AddRectFilled(min, max, color, rounding, flags);
            art.Groove(draw, min.X, min.Y, max.Y);
            return true;
        }
        return false;
    }

    public bool Outline(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color, float rounding)
    {
        Settle();
        // 正在输入的搜索框原来描一圈强调色，换成游戏输入框的金边
        if (field is not { } box || box.Min != min || box.Max != max) return false;
        art.Focus(draw, min, max);
        return true;
    }

    public bool Dot(ImDrawListPtr draw, Vector2 center, float radius, uint color)
    {
        if (track is not { } box)
        {
            Settle();
            return false;
        }
        track = null;
        var half = (box.Max.Y - box.Min.Y) * .5f;
        var on = Math.Clamp((center.X - box.Min.X - half) / (box.Max.X - box.Min.X - half * 2), 0, 1);
        art.Switch(draw, (box.Min + box.Max) * .5f, on, ImGui.IsItemHovered());
        return true;
    }

    public bool Text(ImDrawListPtr draw, ImFontPtr font, float size, Vector2 at, uint color, ReadOnlySpan<byte> text)
    {
        Start();
        Settle();
        if (text.IsEmpty) return false;
        var words = Encoding.UTF8.GetString(text);
        var icon = words[0] is >= '\ue000' and <= '\uf8ff';
        var room = ImGui.CalcTextSize(words) * (size / ImGui.GetFontSize());

        var middle = at + room * .5f;
        if (dark is { } button && Inside(button.Min, button.Max, middle))
        {
            // 只有一个图标的按钮，这时才知道是哪个图标，整个换成游戏的圆按钮
            if (icon && button.Small) art.Icon(draw, words[0], button.Min, button.Max, ImGui.IsItemActive(), ImGui.IsItemHovered(), ImGui.GetStyle().Alpha < .7f, button.Lit, null);
            else Light(draw, font, size, at, color, words);
            return true;
        }

        if (gold is { } row && Inside(row.Min, row.Max, middle) && OnChosen(color) is { } ink)
        {
            draw.AddText(font, size, at, ImGui.GetColorU32(ink), words);
            return true;
        }

        // 侧栏里“可更新”的数量换成醒目的小标签
        if (at.X < sideEnd && palette.Is(color, "AccentText") && words.All(char.IsAsciiDigit))
        {
            art.Badge(draw, new(at.X + room.X + 4 * GameArt.Scale, at.Y + room.Y * .5f), words);
            return true;
        }

        // 页面标题是把普通字号放大来写的，边缘发虚，改用本来就大的字体
        if (!icon && size > ImGui.GetFontSize() * 1.1f)
        {
            heading.Draw(draw, size, at, color, words);
            return true;
        }
        return false;
    }

    // 写在选中行上的字要换成的颜色，空就是不用换
    private Vector4? OnChosen(uint color)
    {
        if (palette["Text"] is not { } text) return null;

        // 强调色和选中行的底是同一种颜色，分不清，用正文颜色
        if (palette.Is(color, "AccentText")) return text;

        // 深色主题的选中行比窗口底亮得多，调淡过的次要文字在上面看不清
        var faded = palette.Is(color, "TextSecondary") || palette.Is(color, "TextMuted");
        return faded && !art.Theme.Bright ? text with { W = .92f } : null;
    }

    // 他每帧开头先算颜色再画，所以等第一笔来了再读
    private void Start()
    {
        if (started) return;
        started = true;
        palette.Read(art.Theme.Bright);
    }

    private static Box Keep(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color, float rounding, ImDrawFlags flags)
    {
        unsafe { return new((nint)draw.Handle, min, max, color, rounding, flags); }
    }

    // 记下来的那一笔没有等到后半截，说明认错了，补画回去
    private unsafe void Settle()
    {
        if (track is { } box)
        {
            track = null;
            new ImDrawListPtr((ImDrawList*)box.Draw).AddRectFilled(box.Min, box.Max, box.Color, box.Rounding, box.Flags);
        }
        if (trough is not { } empty) return;
        trough = null;
        Gauge(new((ImDrawList*)empty.Draw), empty, 0);
    }

    private bool Progress(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color)
    {
        if (trough is not { } box || min != box.Min || Math.Abs(max.Y - box.Max.Y) > .5f) return false;
        trough = null;
        Gauge(draw, box, (max.X - min.X) / (box.Max.X - box.Min.X));
        return true;
    }

    // 原来只有几个像素高，换成游戏的读条，至少 9 像素才看得出外框
    private void Gauge(ImDrawListPtr draw, Box box, float done)
    {
        var grow = new Vector2(0, Math.Max(0, 9 * GameArt.Scale - (box.Max.Y - box.Min.Y)) * .5f);
        art.Gauge(draw, box.Min - grow, box.Max + grow, done);
    }

    private bool Control(ImDrawListPtr draw, Vector2 min, Vector2 max, ImDrawFlags flags)
    {
        var s = GameArt.Scale;
        // 贴着窗口底边的任务栏：上沿加一条游戏的分隔线
        if ((flags & ImDrawFlags.RoundCornersBottom) != 0 && (flags & ImDrawFlags.RoundCornersTop) == 0)
        {
            art.Line(draw, min.X + 6 * s, max.X - 6 * s, min.Y - 2 * s);
            return true;
        }
        if (max.Y - min.Y > 40 * s)
        {
            art.Sheet(draw, GameArt.Paper.Panel, min, max, 1);
            return true;
        }
        art.Field(draw, min, max, false, false, false);
        field = Keep(draw, min, max, 0, 0, flags);
        return true;
    }

    // 底色正好铺满刚登记的那个看不见的按钮，说明它是能点的卡片，不是输入框
    private bool Card(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color)
    {
        if (ImGui.GetItemRectMin() != min || ImGui.GetItemRectMax() != max) return false;
        var id = ImGuiP.GetItemID();
        if (palette.Is(color, "Control")) card = id;
        else if (id != card || !palette.Is(color, "Hover") && !palette.Is(color, "Pressed")) return false;
        art.Button(draw, min, max, ImGui.IsItemActive(), ImGui.IsItemHovered(), false, null);
        dark = (min, max, false, false);
        return true;
    }

    private static bool Inside(Vector2 min, Vector2 max, Vector2 at)
        => at.X >= min.X && at.X <= max.X && at.Y >= min.Y && at.Y <= max.Y;

    // 深色按钮上的浅色字。红字在深棕底上看不清，换成浅一些的红
    private void Light(ImDrawListPtr draw, ImFontPtr font, float size, Vector2 at, uint color, string words)
    {
        var alpha = (color >> 24) / 255f;
        draw.AddText(font, size, at + new Vector2(0, 1), ImGui.ColorConvertFloat4ToU32(new(.12f, .08f, .04f, .55f * alpha)), words);
        draw.AddText(font, size, at, ImGui.ColorConvertFloat4ToU32(new(1, 1, 1, alpha)), words);
    }
}
