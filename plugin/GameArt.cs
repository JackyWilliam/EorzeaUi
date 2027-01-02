using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using EorzeaUi.Themes;

namespace EorzeaUi;

// 用玩家本机游戏文件里的界面贴图画控件，跟着游戏当前的界面主题换。八套主题的贴图排法完全相同，只是图案和颜色不一样。
// 切片坐标、边距和尺寸都取自游戏自己的界面布局文件（uld），
// 单位是游戏界面 100% 缩放下的像素，不凭眼睛估。插件只带路径和数值，不带任何游戏素材。
internal sealed class GameArt(Func<string, ImTextureID?> resolve)
{
    // 每张贴图在 1 倍坐标下的尺寸；高清版像素翻倍，坐标不变。
    private static readonly Dictionary<string, Vector2> Atlas = new()
    {
        ["ButtonA"] = new(100, 28), ["CheckBoxA"] = new(32, 16), ["RadioButtonA"] = new(32, 16), ["TabButtonA"] = new(88, 52), ["DropDownA"] = new(56, 24),
        ["TextInputA"] = new(72, 24), ["NumericStepperB"] = new(80, 28), ["SliderGaugeHorizontalA"] = new(56, 16), ["ScrollBarA"] = new(8, 16),
        ["ListItemA"] = new(64, 44), ["ListItemB"] = new(48, 52), ["ListA"] = new(32, 48), ["ListB"] = new(32, 64), ["BgParts"] = new(178, 98), ["CircleButtons"] = new(252, 160),
        [Gradation] = new(32, 28), ["WindowA_Button"] = new(60, 28), ["WindowA_Line"] = new(32, 4), ["Parameter_Gauge"] = new(160, 152), ["Title"] = new(256, 152),
        ["WindowA_BgSelected_Corner"] = new(32, 96), ["WindowA_BgSelected_H"] = new(32, 96), ["WindowA_BgSelected_V"] = new(32, 32), ["WindowA_BgSelected_HV"] = new(32, 32),
        ["WindowA_BgNormal_Corner"] = new(32, 96), ["WindowA_BgNormal_H"] = new(32, 96), ["WindowA_BgNormal_V"] = new(32, 32), ["WindowA_BgNormal_HV"] = new(32, 32),
        ["WindowF_BgNormal_Corner"] = new(32, 96), ["WindowF_BgNormal_H"] = new(32, 96), ["WindowF_BgNormal_V"] = new(32, 32), ["WindowF_BgNormal_HV"] = new(32, 32),
        ["WindowH_Bg_Corner"] = new(32, 32), ["WindowH_Bg_H"] = new(16, 32), ["WindowH_Bg_V"] = new(32, 8), ["WindowH_Bg_HV"] = new(16, 8),
        [Night + "WindowH_Bg_Corner"] = new(32, 32), [Night + "WindowH_Bg_H"] = new(16, 32), [Night + "WindowH_Bg_V"] = new(32, 8), [Night + "WindowH_Bg_HV"] = new(16, 8), [Night + "ListItemA"] = new(64, 44),
    };

    public static readonly string[] Files = [.. Atlas.Keys];

    // 正在操作的窗口用的那张底
    private const string Selected = "WindowA_BgSelected";

    // 盖在窗口底上的渐变
    private const string Gradation = "WindowA_Gradation";

    // 带这个前缀的取游戏深色主题的同名贴图，给浅色文字的菜单垫底
    private const string Night = "Night_";

    // 施法条和标题画面不分主题，只在默认目录里；默认目录就是深色主题。
    public static string PathFor(string name, GameTheme theme, bool high)
    {
        // 渐变只有透明系列有，别的主题取默认目录里那张空白的，省得每处都判断有没有这张图
        var shared = name is "Parameter_Gauge" or "Title" || name.StartsWith(Night) || name == Gradation && !theme.Graded;
        return "ui/uld/" + (shared ? "" : theme.Folder) + name.Replace(Night, "") + (high ? "_hr1" : "") + ".tex";
    }

    // 正在用的主题。和贴图要在同一帧换，由 Wardrobe 负责
    public GameTheme Theme { get; set; } = GameThemes.Light;

    // 手画的悬停光、描边要和贴图的圆角一致：有的主题是圆头，有的是直角
    private float Curve(float radius) => radius * Theme.Round;

    // 贴图的哪一块是哪种底，颜色在主题数据里。没列出来的当作说不准。
    private static readonly (string Name, Vector4 At, Func<Tones, Vector4> Color)[] Regions =
    [
        ("ButtonA", new(0, 0, 100, 28), x => x.Button),
        ("BgParts", new(33, 65, 32, 32), x => x.Plate),
        ("BgParts", new(0, 65, 32, 32), x => x.Panel),
        ("BgParts", new(34, 38, 26, 26), x => x.Panel),
        ("DropDownA", new(0, 0, 44, 23), x => x.DropDown),
        ("TabButtonA", new(0, 0, 88, 26), x => x.Tab),
        ("TabButtonA", new(0, 26, 88, 26), x => x.TabOn),
        ("TextInputA", new(24, 0, 24, 24), x => x.Field),
        ("TextInputA", new(0, 0, 24, 24), x => x.FieldOn),
        ("ListItemA", new(0, 0, 64, 22), x => x.RowOn),
        ("ListItemA", new(0, 22, 64, 22), x => x.RowHover),
        ("ListItemB", new(0, 24, 48, 28), x => x.Header),
        ("ListB", new(0, 0, 32, 32), x => x.List),
        (Gradation, new(6, 2, 24, 24), x => x.Gradation ?? default),
    ];

    public static bool IsPaper(string name) => name.StartsWith("Window") && name.Contains("_Bg");
    // 一张纸面由角、边、中间几张贴图拼成，去掉后缀就是同一张
    public static string SheetOf(string name) => name[..name.LastIndexOf('_')];

    public Vector4? Tone(string name, Vector2 uvMin, Vector2 uvMax)
    {
        var tones = Theme.Tones;
        if (IsPaper(name)) return name.StartsWith("WindowH") ? tones.Menu : name.StartsWith(Selected) ? tones.Focused : tones.Window;
        Vector2 size = Atlas[name], min = uvMin * size, max = uvMax * size;
        foreach (var (which, at, color) in Regions) if (which == name && min.X >= at.X - .5f && min.Y >= at.Y - .5f && max.X <= at.X + at.Z + .5f && max.Y <= at.Y + at.W + .5f) return color(tones);
        return null;
    }

    public Dictionary<ulong, string> Textures()
    {
        var found = new Dictionary<ulong, string>(Files.Length);
        foreach (var name in Files) if (resolve(name) is { } texture) found[texture.Handle] = name;
        return found;
    }

    public bool Ready => Files.All(name => resolve(name) is not null);

    // 游戏控件的标准文字是 12 号字，正好对应 ImGui 的 16 像素。字号变大时控件按同一比例放大。
    public static float Scale => Math.Max(.75f, ImGui.GetFontSize() / 16f);

    private static uint U32(Vector4 color) => ImGui.GetColorU32(color);
    private static readonly Vector4 White = Vector4.One;
    // 游戏里禁用的控件：颜色乘 50%；透明度由 ImGui 的禁用状态带上，这里不重复。
    private static Vector4 Tint(bool disabled) => disabled ? new(.5f, .5f, .5f, 1) : White;

    // 上面要写白字的那几种控件
    private Vector4 Face(bool disabled) => Theme.Ink.Face * Tint(disabled);
    // 游戏里悬停是整体加亮 16/255。ImGui 只能把贴图乘暗、不能加亮，用一层同形状的淡白代替。
    private static uint Glow => U32(new(1, 1, 1, .085f));

    private void Part(ImDrawListPtr draw, string name, Vector2 source, Vector2 size, Vector2 min, Vector2 max, Vector4 tint)
    {
        if (resolve(name) is { } texture) draw.AddImage(texture, min, max, source / Atlas[name], (source + size) / Atlas[name], U32(tint));
    }

    // 四角按原尺寸、中间拉伸，与游戏布局文件里的九宫格一致。sides 依次是上、下、左、右。
    private void Nine(ImDrawListPtr draw, string name, Vector2 source, Vector2 size, Vector2 min, Vector2 max, Vector4 sides, float unit, Vector4 tint)
    {
        float Fit(float a, float b, float room) => Math.Min(1, room / Math.Max(1, (a + b) * unit));
        var fy = Fit(sides.X, sides.Y, max.Y - min.Y); var fx = Fit(sides.Z, sides.W, max.X - min.X);
        float[] xs = [min.X, min.X + sides.Z * unit * fx, max.X - sides.W * unit * fx, max.X], ys = [min.Y, min.Y + sides.X * unit * fy, max.Y - sides.Y * unit * fy, max.Y];
        // 放不下时只取两端靠外的部分，不把圆角压扁。
        float[] us = [0, sides.Z, size.X - sides.W, size.X], vs = [0, sides.X, size.Y - sides.Y, size.Y];
        for (var y = 0; y < 3; y++) for (var x = 0; x < 3; x++)
        {
            if (xs[x + 1] - xs[x] <= 0 || ys[y + 1] - ys[y] <= 0) continue;
            Vector2 from = new(us[x], vs[y]), to = new(us[x + 1], vs[y + 1]);
            if (fx < 1) { if (x == 0) to.X = us[1] * fx; else if (x == 2) from.X = size.X - sides.W * fx; }
            if (fy < 1) { if (y == 0) to.Y = vs[1] * fy; else if (y == 2) from.Y = size.Y - sides.Y * fy; }
            if (to.X <= from.X || to.Y <= from.Y) continue;
            Part(draw, name, source + from, to - from, new(xs[x], ys[y]), new(xs[x + 1], ys[y + 1]), tint);
        }
    }

    private void Three(ImDrawListPtr draw, string name, Vector2 source, Vector2 size, Vector2 min, Vector2 max, float left, float right, Vector4 tint)
        => Nine(draw, name, source, size, min, max, new(0, 0, left, right), (max.Y - min.Y) / size.Y, tint);

    // 顺时针转 90 度的次数；游戏也是用同一张箭头贴图旋转出各个方向。
    private void Turned(ImDrawListPtr draw, string name, Vector2 source, Vector2 size, Vector2 min, Vector2 max, int turns, Vector4 tint)
    {
        if (resolve(name) is not { } texture) return;
        Vector2 a = source / Atlas[name], b = (source + size) / Atlas[name];
        Vector2[] uv = [a, new(b.X, a.Y), b, new(a.X, b.Y)];
        Vector2 Uv(int corner) => uv[(corner + 4 - turns) % 4];
        draw.AddImageQuad(texture, min, new(max.X, min.Y), max, new(min.X, max.Y), Uv(0), Uv(1), Uv(2), Uv(3), U32(tint));
    }

    // 按钮。单行按钮始终按游戏的 28 高贴图画（可见部分 20 高），占位更高或更矮都不拉伸，只居中。
    public void Button(ImDrawListPtr draw, Vector2 min, Vector2 max, bool held, bool hovered, bool disabled, Vector4? meaning)
    {
        var s = Scale; var height = max.Y - min.Y;
        if (height > 34 * s) { Plate(draw, min, max, held, hovered, disabled, meaning); return; }
        var unit = Math.Min(s, height / 14);
        var top = (min.Y + max.Y) * .5f - 12 * unit + (held ? s : 0);
        // 贴图左右各有约 3 像素透明边，外扩 2 像素后可见边缘才和其他控件对齐。
        Vector2 from = new(min.X - 2 * unit, top), to = new(max.X + 2 * unit, top + 28 * unit);
        Three(draw, "ButtonA", default, new(100, 28), from, to, 16, 16, Face(disabled));
        Vector2 faceMin = from + new Vector2(3, 2) * unit, faceMax = new(to.X - 3 * unit, top + 22 * unit);
        // 插件自己指定的颜色（红色删除、绿色启用等）是有含义的，叠一层保留下来。
        if (meaning is { } color) draw.AddRectFilled(faceMin, faceMax, U32(color with { W = Theme.Ink.Meaning * color.W }), Curve(10 * unit));
        if (hovered && !disabled) draw.AddRectFilled(faceMin, faceMax, Glow, Curve(10 * unit));
    }

    // 方形底：游戏里传送界面那种高按钮
    public void Plate(ImDrawListPtr draw, Vector2 min, Vector2 max, bool held, bool hovered, bool disabled, Vector4? meaning)
    {
        var s = Scale; var down = new Vector2(0, held ? s : 0);
        min += down - new Vector2(2 * s); max += down + new Vector2(2 * s);
        Nine(draw, "BgParts", new(33, 65), new(32, 32), min, max, new(10), s, Face(disabled));
        Vector2 faceMin = min + new Vector2(3 * s), faceMax = max - new Vector2(3 * s);
        if (meaning is { } color) draw.AddRectFilled(faceMin, faceMax, U32(color with { W = Theme.Ink.Meaning * color.W }), Curve(4 * s));
        if (hovered && !disabled) draw.AddRectFilled(faceMin, faceMax, Glow, Curve(4 * s));
    }

    // 圆形底：游戏的圆按钮都自带图标，没有空白的。长条按钮是圆头的主题，取左右两个圆头拼起来，正好是同一种材质的圆；
    // 直角的主题拼出来是方的，改成画一个和游戏圆按钮同色的圆，那几套的圆按钮本来就是平涂的。
    public void Blank(ImDrawListPtr draw, Vector2 min, Vector2 max, bool held, bool hovered, bool disabled, Vector4? meaning)
    {
        var s = Math.Min(Scale, (max.Y - min.Y) / 18); var unit = 1.06f * s; var center = (min + max) * .5f + new Vector2(0, held ? s : 0);
        if (Theme.Ink.Disc is { } disc)
        {
            draw.AddCircleFilled(center + new Vector2(0, unit), 10.4f * unit, U32(new(0, 0, 0, .28f)), 32);
            draw.AddCircleFilled(center, 10 * unit, U32(disc * Tint(disabled)), 32);
        }
        else Three(draw, "ButtonA", default, new(100, 28), center - new Vector2(13, 12) * unit, center + new Vector2(13, 16) * unit, 16, 16, Tint(disabled));
        if (meaning is { } color) draw.AddCircleFilled(center, 10 * unit, U32(color with { W = Theme.Ink.Meaning * color.W }));
        if (hovered && !disabled) draw.AddCircleFilled(center, 10 * unit, Glow);
    }

    public readonly record struct Round(Vector2 At, float Size);

    // FontAwesome 图标对应的游戏圆形按钮。只收意思相同的；没有对应的（如垃圾桶、文件夹）保留原图标，放在圆形底上。
    private static readonly Dictionary<char, Round> Rounds = Map(
        ("\uf013\uf085\uf0ad\uf1de", 0, 0), ("\uf0b0", 28, 0), ("\uf0dc\uf362\uf0ec\uf160\uf161", 56, 0), ("\uf128\uf059\uf129\uf05a", 84, 0), ("\uf021\uf2f1\uf1b8", 112, 0),
        ("\uf075\uf27a\uf4ad\uf086", 140, 0), ("\uf053\uf060\uf0d9\uf104", 168, 0), ("\uf077\uf062\uf0d8\uf106", 196, 0), ("\uf466\uf49e\uf187", 224, 0),
        ("\uf15b\uf15c\uf03a\uf46d\uf70e\uf328\uf0c5\uf46c", 0, 28), ("\uf044\uf304\uf303\uf040", 28, 28), ("\uf067\uf055\uf0fe", 56, 28), ("\uf054\uf061\uf0da\uf105\uf04b", 84, 28),
        ("\uf001", 112, 28), ("\uf4d8\uf06c", 140, 28), ("\uf522\uf6cf", 168, 28), ("\uf078\uf063\uf0d7\uf107\uf019", 196, 28), ("\uf031", 224, 28),
        ("\uf06e", 0, 56), ("\uf0e0", 28, 56), ("\uf028", 56, 56), ("\uf6a9\uf026", 84, 56), ("\uf21e", 112, 56), ("\uf00c\uf14a\uf058", 140, 56), ("\uf00d\uf057\uf410", 168, 56),
        ("\uf0e2\uf2ea\uf01e\uf2f9\uf1da", 56, 84), ("\uf12a\uf071\uf06a", 112, 84), ("\uf07a\uf4de", 196, 84), ("\uf002", 0, 112), ("\uf576\uf53f", 0, 136), ("\uf007\uf406", 144, 112));

    private static Dictionary<char, Round> Map(params (string Icons, int X, int Y)[] rows)
        => rows.SelectMany(row => row.Icons.Select(icon => (icon, new Round(new(row.X, row.Y), row.Y >= 112 ? 24 : 28)))).ToDictionary(x => x.icon, x => x.Item2);

    // 标题栏上圆按钮的半高：可见的圆和旁边的关闭按钮一样大。游戏没有的图标画在拼出来的圆底上，那种底略大一圈，相应缩小。
    public static Vector2 TitleHalf(char icon) => new((RoundFor(icon) is null ? 7 : 7.4f) * Scale);

    public static Round? RoundFor(char icon) => Rounds.TryGetValue(icon, out var cell) ? cell : null;

    // 圆形图标按钮的位置和贴图坐标。圆心比格子中心高 0.7，按圆心对齐。
    public static (Vector2 Min, Vector2 Max, Vector2 UvMin, Vector2 UvMax) Place(Round cell, Vector2 min, Vector2 max, bool held)
    {
        var s = Math.Min(Scale, (max.Y - min.Y) / 18);
        var at = (min + max) * .5f - new Vector2(cell.Size * .5f, cell.Size * .5f - .7f) * s + new Vector2(0, held ? s : 0);
        return (at, at + new Vector2(cell.Size * s), cell.At / Atlas["CircleButtons"], (cell.At + new Vector2(cell.Size)) / Atlas["CircleButtons"]);
    }

    public void Circle(ImDrawListPtr draw, Round cell, Vector2 min, Vector2 max, bool held, bool hovered, bool disabled)
    {
        var (from, to, _, _) = Place(cell, min, max, held);
        Part(draw, "CircleButtons", cell.At, new(cell.Size), from, to, Tint(disabled));
        if (hovered && !disabled) CircleGlow(draw, from, to);
    }

    // 图标按钮。lit 是游戏的“已开启”样式：套一圈金环、图标变黄（见部队、道具检索的筛选按钮）。
    // 游戏贴图里没有的图标，用图标字体按同样的颜色、大小和阴影画在圆底上。
    public void Icon(ImDrawListPtr draw, char icon, Vector2 min, Vector2 max, bool held, bool hovered, bool disabled, bool lit, Vector4? ink)
    {
        var s = Math.Min(Scale, (max.Y - min.Y) / 18); var center = (min + max) * .5f + new Vector2(0, held ? s : 0); var half = new Vector2(14 * s);
        // 齿轮和漏斗有现成的“已开启”贴图，自带金环。
        if (lit && icon is ('\uf013' or '\uf0b0')) { Part(draw, "CircleButtons", new(icon == '\uf013' ? 0 : 28, 84), new(28), center - half, center + half, Tint(disabled)); return; }
        if (!lit && ink is null && RoundFor(icon) is { } cell) { Circle(draw, cell, min, max, held, hovered, disabled); return; }
        Blank(draw, min, max, held, hovered, disabled, null);
        var font = ImGui.GetFont(); var size = 13 * s; var text = icon.ToString();
        var box = ImGui.CalcTextSize(text) * (size / ImGui.GetFontSize()); var at = center - box * .5f;
        var color = (lit ? Theme.Ink.IconOn : ink ?? Theme.Ink.Icon) * Tint(disabled); var shade = Theme.Ink.IconShade;
        // 游戏的图标边缘有一圈很淡的深色，下方略重，看着像刻在按钮上。
        foreach (var (offset, weight) in ((Vector2, float)[])[(new(-.8f, 0), .28f), (new(.8f, 0), .28f), (new(0, -.8f), .28f), (new(0, 1.2f), .55f)]) draw.AddText(font, size, at + offset * s, U32(new(shade, weight)), text);
        draw.AddText(font, size, at, U32(color), text);
        if (lit) Part(draw, "CircleButtons", new(84, 84), new(28), center - half, center + half, Tint(disabled));
    }

    // 只用来看、不能点的图标。没开皮肤时用图标字体，颜色跟着当前样式。
    public void Symbol(ImDrawListPtr draw, FontAwesomeIcon icon, Vector2 center, float size)
    {
        using var font = ImRaii.PushFont(UiBuilder.IconFont);
        var half = new Vector2(size * .5f); var symbol = (char)icon;
        if (Skinned) { Icon(draw, symbol, center - half, center + half, false, false, false, false, null); return; }
        var text = symbol.ToString(); draw.AddText(center - ImGui.CalcTextSize(text) * .5f, ImGui.GetColorU32(ImGuiCol.TextDisabled), text);
    }

    public static void CircleGlow(ImDrawListPtr draw, Vector2 from, Vector2 to)
        => draw.AddCircleFilled((from + to) * .5f - new Vector2(0, .7f * (to.X - from.X) / 28), (to.X - from.X) * .37f, Glow);

    // 数字框旁的加减按钮
    public void Stepper(ImDrawListPtr draw, bool plus, Vector2 min, Vector2 max, bool held, bool hovered, bool disabled)
    {
        var s = Math.Min(Scale, (max.Y - min.Y) / 20); var center = (min + max) * .5f + new Vector2(0, held ? s : 0);
        Vector2 from = center - new Vector2(14 * s), to = center + new Vector2(14 * s);
        Part(draw, "NumericStepperB", new(plus ? 28 : 0, 0), new(28), from, to, Tint(disabled));
        if (hovered && !disabled) draw.AddRectFilled(from + new Vector2(4 * s), to - new Vector2(4 * s), Glow, Curve(3 * s));
    }

    // 输入框。贴图四周各有 4 像素透明边，左右外扩后可见边缘与控件范围对齐，高度与按钮的可见部分一样是 20。
    public void Field(ImDrawListPtr draw, Vector2 min, Vector2 max, bool hovered, bool focused, bool disabled)
    {
        var s = Scale; var height = max.Y - min.Y;
        // 有些插件的输入框比标准矮，贴图仍按 28 高画，只往上下多出一点。
        var extra = height < 28 * s && height >= 14 * s ? (28 * s - height) * .5f : 0;
        min -= new Vector2(3 * s, extra); max += new Vector2(3 * s, extra);
        Nine(draw, "TextInputA", new(24, 0), new(24), min, max, new(10), s, Tint(disabled));
        if (focused) Nine(draw, "TextInputA", default, new(24), min, max, new(10), s, White);
        else if (hovered && !disabled) draw.AddRectFilled(min + new Vector2(4 * s), max - new Vector2(4 * s), Glow, Curve(3 * s));
    }

    // 正在输入的金边，叠在已经画好的输入框上
    public void Focus(ImDrawListPtr draw, Vector2 min, Vector2 max)
    {
        var s = Scale;
        Nine(draw, "TextInputA", default, new(24), min - new Vector2(3 * s, 0), max + new Vector2(3 * s, 0), new(10), s, White);
    }

    // 竖着的分隔：一道暗线贴一道亮线，和游戏横向分隔线的刻痕是同一种感觉。游戏没有现成的竖线贴图
    public void Groove(ImDrawListPtr draw, float x, float top, float bottom)
    {
        var s = MathF.Max(1, MathF.Round(Scale));
        x = MathF.Round(x);
        draw.AddRectFilled(new(x - s, top), new(x, bottom), U32(Theme.Ink.GrooveDark));
        draw.AddRectFilled(new(x, top), new(x + s, bottom), U32(Theme.Ink.GrooveLight));
    }

    // 下拉框：游戏里是深色胶囊，箭头在左边，收起时朝右、展开时朝下。
    public void DropDown(ImDrawListPtr draw, Vector2 min, Vector2 max, bool arrow, bool open, bool hovered, bool disabled)
    {
        var s = Math.Min(Scale, (max.Y - min.Y) / 18);
        var top = MathF.Round((min.Y + max.Y) * .5f - 11 * s);
        Three(draw, "DropDownA", default, new(44, 23), new(min.X - s, top), new(max.X + 2 * s, top + 23 * s), 16, 16, Face(disabled));
        if (hovered && !disabled) draw.AddRectFilled(new(min.X + s, top + s), new(max.X - s, top + 21 * s), Glow, Curve(10 * s));
        if (arrow) Turned(draw, "DropDownA", new(44, 0), new(12), new(min.X + 6 * s, top + 5 * s), new(min.X + 18 * s, top + 17 * s), open ? 0 : 3, Tint(disabled));
    }

    // 复选框、单选框：贴图固定 16，不随控件高度放大。
    public void Mark(ImDrawListPtr draw, string name, Vector2 center, bool on, bool hovered, bool disabled)
    {
        var half = new Vector2(8 * Scale); center = Whole(center - half) + half;
        // 复选框禁用时游戏只压暗两成，主要靠变淡
        var tint = disabled ? new Vector4(.8f, .8f, .8f, .67f) : White;
        Part(draw, name, default, new(16), center - half, center + half, tint);
        if (on) Part(draw, name, new(16, 0), new(16), center - half, center + half, tint);
        if (hovered && !disabled) draw.AddCircleFilled(center, 7 * Scale, Glow);
    }

    // 要引起注意的实底小标签。at 是右端中点
    public static float BadgeWidth(string text) => ImGui.CalcTextSize(text).X + 14 * Scale;

    public void Badge(ImDrawListPtr draw, Vector2 at, string text)
    {
        var s = Scale;
        var high = ImGui.GetTextLineHeight() + 2 * s;
        var max = new Vector2(at.X, MathF.Round(at.Y + high * .5f));
        var min = new Vector2(max.X - BadgeWidth(text), max.Y - high);
        draw.AddRectFilled(min, max, U32(Theme.Ink.Badge), high * .5f);
        draw.AddRect(min, max, U32(Theme.Ink.BadgeEdge), high * .5f);
        draw.AddText(new(min.X + 7 * s, min.Y + s), U32(White), text);
    }

    // 只有图标的边栏放不下数字，在右上角点一个圆点
    public void Dot(ImDrawListPtr draw, Vector2 center) => draw.AddCircleFilled(center, 3.5f * Scale, U32(Theme.Ink.Badge), 16);

    // 开关：游戏里没有这种控件，照搬 DACT 艾欧泽亚皮肤的画法（DactUi.DrawToggle）：34×20 的胶囊，圆点白色，开和关的颜色跟着主题。
    public void Switch(ImDrawListPtr draw, Vector2 center, bool on, bool hovered) => Switch(draw, center, on ? 1f : 0, hovered);

    // on 是 0 到 1 之间的位置，圆点滑过去的途中颜色也跟着过渡
    public void Switch(ImDrawListPtr draw, Vector2 center, float on, bool hovered)
    {
        var s = Scale; Vector2 size = new Vector2(34, 20) * s, min = Whole(center - size * .5f), max = min + size;
        draw.AddRectFilled(min, max, U32(Vector4.Lerp(Theme.Ink.SwitchOff, Theme.Ink.SwitchOn, on)), 10 * s);
        draw.AddRectFilled(min + new Vector2(s), new(max.X - s, min.Y + size.Y * .55f), U32(Vector4.Lerp(Theme.Ink.SwitchShine, Theme.Ink.SwitchOnShine, on)), 9 * s, ImDrawFlags.RoundCornersTop);
        draw.AddRect(min, max, U32(Theme.Ink.SwitchEdge), 10 * s, ImDrawFlags.None, Math.Max(1, s));
        if (hovered) draw.AddRectFilled(min, max, Glow, 10 * s);
        draw.AddCircleFilled(new(min.X + (10 + 14 * on) * s, min.Y + 10 * s), (hovered ? 8 : 7) * s, U32(White), 20);
    }

    public void Check(ImDrawListPtr draw, Vector2 center)
    {
        var half = new Vector2(8 * Scale);
        Part(draw, "CheckBoxA", new(16, 0), new(16), center - half, center + half, White);
    }

    // 标签：选中的一直保持点亮，悬停只再加亮一点。
    public void Tab(ImDrawListPtr draw, Vector2 min, Vector2 max, bool selected, bool hovered)
    {
        var unit = Math.Min(Scale, (max.Y - min.Y) / 24); var top = MathF.Round((min.Y + max.Y) * .5f - 13 * unit);
        Vector2 from = new(min.X - 2 * unit, top), to = new(max.X + 2 * unit, top + 26 * unit);
        Three(draw, "TabButtonA", new(0, selected ? 26 : 0), new(88, 26), from, to, 16, 16, Face(false));
        if (!hovered) return;
        // 与贴图的六边形同形状
        draw.PathLineTo(from + new Vector2(3, 15) * unit); draw.PathLineTo(from + new Vector2(13, 2) * unit); draw.PathLineTo(new(to.X - 9 * unit, top + 2 * unit));
        draw.PathLineTo(new(to.X - 3 * unit, top + 8 * unit)); draw.PathLineTo(new(to.X - 13 * unit, top + 22 * unit)); draw.PathLineTo(from + new Vector2(9, 22) * unit);
        draw.PathFillConvex(Glow);
    }

    public void Close(ImDrawListPtr draw, Vector2 center, float size, bool held, bool hovered)
    {
        var half = new Vector2(size * .5f);
        Part(draw, "WindowA_Button", default, new(28), center - half, center + half, Theme.Ink.Mark * (held ? new(.75f, .75f, .75f, 1) : hovered ? White : new(.92f, .92f, .92f, 1)));
    }

    // 普通列表项没有渐变过程，指着时直接到位；样子和边栏用同一套，免得一个窗口里有两种悬停。
    public void Row(ImDrawListPtr draw, Vector2 min, Vector2 max, bool selected, bool hovered) => NavRow(draw, min, max, selected, hovered ? 1 : 0);

    // 皮肤是否正在生效。编辑样式时皮肤会让开，新排版的窗口也要跟着用普通颜色。
    public bool Skinned { get; set; }

    // 边栏和列表的一行：选中是金色，指着是灰色。用的是游戏列表项那两张贴图，但面板底色和灰色悬停贴图很接近，只画一层几乎看不出来，所以叠两层再加一圈描边。
    public void NavRow(ImDrawListPtr draw, Vector2 min, Vector2 max, bool selected, float amount)
    {
        var s = Scale;
        // 只拉伸中段：左端 16 是渐变的起头，按行高同比放大会变得很宽，所以用固定比例。
        void Bar(int row, float alpha) => Nine(draw, "ListItemA", new(0, row), new(64, 22), min, max, new(0, 0, 16, 1), s, new(1, 1, 1, Math.Min(1, alpha)));
        if (selected) { Bar(0, 1); Bar(0, .6f); }
        if (amount <= 0) return;
        // 选中的行保持金色，只加描边，免得灰色盖上去反而变暗
        if (!selected) { Bar(22, amount); Bar(22, amount * .9f); }
        var edge = Theme.Ink.RowEdge;
        draw.AddRect(min + new Vector2(s), max - new Vector2(s), U32(edge with { W = edge.W * Math.Min(1, amount) }), Curve(9 * s));
    }

    // 快捷搜索的底：游戏窗口同一张纸纹，大圆角，不要边线，外面一圈柔和的阴影。皮肤关着时用用户自己的窗口底色。
    public void Slab(ImDrawListPtr draw, Vector2 min, Vector2 max, float round)
    {
        var s = Scale;
        // 阴影要画到窗口外面
        draw.PushClipRectFullScreen();
        // ImGui 没有模糊，用一层层略大、很淡的圆角矩形叠出来
        for (var i = 12; i > 0; i--) { var grow = new Vector2(i * 1.8f * s); draw.AddRectFilled(min - grow + new Vector2(0, 7 * s), max + grow + new Vector2(0, 7 * s), U32(new(0, 0, 0, .022f)), round + grow.X); }
        const string paper = "WindowA_BgNormal_HV"; var texture = Skinned ? resolve(paper) : null;
        // 先垫一层和纸纹同色的圆角底，四个角就用它；纸纹是方块，只铺在圆角以外的地方
        draw.AddRectFilled(min, max, U32(texture is null ? ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg] with { W = 1 } : Theme.Ink.Slab), round);
        void Fill(Vector2 low, Vector2 high)
        {
            var tile = Atlas[paper] * s;
            for (var y = low.Y; y < high.Y; y += tile.Y) for (var x = low.X; x < high.X; x += tile.X)
            {
                Vector2 from = new(x, y), to = Vector2.Min(from + tile, high);
                draw.AddImage(texture!.Value, from, to, Vector2.Zero, (to - from) / tile, U32(White));
            }
        }
        // 淡入淡出时是半透明的，再叠一层会和四个角深浅不一；纸纹很淡，那零点一秒不铺看不出来。
        // 透明系列的窗口底本身半透明、也没有纹路，同样不铺
        if (texture is not null && !Theme.Veiled && ImGui.GetStyle().Alpha >= .999f)
        {
            Fill(new(min.X + round, min.Y), new(max.X - round, max.Y));
            Fill(new(min.X, min.Y + round), new(min.X + round, max.Y - round)); Fill(new(max.X - round, min.Y + round), new(max.X, max.Y - round));
        }
        draw.PopClipRect();
    }

    // 输入框前面的放大镜。只是个记号，不能点，所以不用游戏那种圆按钮；用线条画，放大也不发虚。
    public static void Magnifier(ImDrawListPtr draw, Vector2 center, float size)
    {
        var ink = ImGui.GetColorU32(ImGuiCol.TextDisabled); var thick = size * .115f; var ring = size * .34f; var eye = center - new Vector2(size * .10f);
        draw.AddCircle(eye, ring, ink, 32, thick);
        var way = new Vector2(.7071f); draw.AddLine(eye + way * (ring + thick * .3f), eye + way * (ring + size * .36f), ink, thick * 1.25f);
    }

    // 快捷搜索里选中的那一行
    public void Pick(ImDrawListPtr draw, Vector2 min, Vector2 max, float round)
        => draw.AddRectFilled(min, max, Skinned ? U32(Theme.Ink.Pick) : ImGui.GetColorU32(ImGuiCol.Header), round);

    // 深色菜单里的一行，游戏深色主题用的是半透明的金色
    public void NightRow(ImDrawListPtr draw, Vector2 min, Vector2 max)
    {
        for (var i = 0; i < 2; i++) Nine(draw, Night + "ListItemA", default, new(64, 22), min, max, new(0, 0, 16, 1), Scale, White);
    }

    // 分组标题条
    public void Header(ImDrawListPtr draw, Vector2 min, Vector2 max, bool hovered)
    {
        var s = Scale; var center = (min.Y + max.Y) * .5f;
        var half = Math.Max(13 * s, (max.Y - min.Y) * .5f - s);
        Vector2 from = new(min.X - 2 * s, center - half), to = new(max.X + 2 * s, center + half + 2 * s);
        Nine(draw, "ListItemB", new(0, 24), new(48, 28), from, to, new(10, 12, 12, 12), s, Face(false));
        if (hovered) draw.AddRectFilled(from + new Vector2(3, 2) * s, to - new Vector2(3, 4) * s, Glow, Curve(5 * s));
    }

    public enum ArrowKind { Dark, Light, Circle }

    public void Arrow(ImDrawListPtr draw, Vector2 center, ImGuiDir direction, ArrowKind kind, float size)
    {
        var tint = White;
        if (kind == ArrowKind.Circle)
        {
            var half = new Vector2(12 * size);
            Part(draw, "ListItemB", new(direction == ImGuiDir.Down ? 24 : 0, 0), new(24), center - half, center + half, tint);
            return;
        }
        // 两张箭头贴图的原始朝向不同：浅色的朝下，深色的朝右。
        var turns = direction switch { ImGuiDir.Right => 0, ImGuiDir.Down => 1, ImGuiDir.Left => 2, _ => 3 };
        if (kind == ArrowKind.Light) { var half = new Vector2(6 * size); Turned(draw, "DropDownA", new(44, 0), new(12), center - half, center + half, (turns + 3) % 4, tint); }
        else { var half = new Vector2(8 * size); Turned(draw, "ListA", new(16, 0), new(16), center - half, center + half, turns, Theme.Ink.Mark); }
    }

    // 滑条：8 高的槽、绿色填充、金属旋钮。竖滑条是同一套贴图转 90 度。
    public void Slider(ImDrawListPtr draw, Vector2 min, Vector2 max, float grab, bool vertical, bool hovered, bool disabled)
    {
        var s = Scale; var tint = Tint(disabled);
        if (!vertical)
        {
            var y = MathF.Round((min.Y + max.Y) * .5f);
            Three(draw, "SliderGaugeHorizontalA", new(16, 0), new(40, 8), new(min.X, y - 4 * s), new(max.X, y + 4 * s), 8, 8, tint);
            if (grab > min.X + 4 * s) Three(draw, "SliderGaugeHorizontalA", new(16, 8), new(40, 7), new(min.X, y - 4 * s), new(Math.Min(max.X, grab + 4 * s), y + 3 * s), 8, 8, tint);
            Part(draw, "SliderGaugeHorizontalA", default, new(16), new(grab - 8 * s, y - 8 * s), new(grab + 8 * s, y + 8 * s), tint);
            if (hovered && !disabled) draw.AddCircleFilled(new(grab, y), 7 * s, Glow);
            return;
        }
        var x = MathF.Round((min.X + max.X) * .5f);
        void Bar(Vector2 source, float thick, float from, float to)
        {
            var cap = Math.Min(8 * s, (to - from) * .5f);
            foreach (var (u, w, a, b) in new[] { (source.X, 8f, to - cap, to), (source.X + 8, 24f, from + cap, to - cap), (source.X + 32, 8f, from, from + cap) })
                if (b > a) Turned(draw, "SliderGaugeHorizontalA", new(u, source.Y), new(w, thick), new(x - 4 * s, a), new(x + 4 * s, b), 3, tint);
        }
        Bar(new(16, 0), 8, min.Y, max.Y);
        if (grab < max.Y - 4 * s) Bar(new(16, 8), 7, Math.Max(min.Y, grab - 4 * s), max.Y);
        Part(draw, "SliderGaugeHorizontalA", default, new(16), new(x - 8 * s, grab - 8 * s), new(x + 8 * s, grab + 8 * s), tint);
        if (hovered && !disabled) draw.AddCircleFilled(new(x, grab), 7 * s, Glow);
    }

    // 滚动条：游戏只有滑块、没有底槽，宽 8。
    public void ScrollThumb(ImDrawListPtr draw, Vector2 min, Vector2 max, bool vertical, bool hovered)
    {
        var s = Scale; var size = new Vector2(8, 16);
        if (vertical)
        {
            var x = MathF.Round((min.X + max.X) * .5f);
            Nine(draw, "ScrollBarA", default, size, new(x - 4 * s, min.Y), new(x + 4 * s, max.Y), new(4, 4, 0, 0), s, White);
            if (hovered) draw.AddRectFilled(new(x - 3 * s, min.Y + s), new(x + 3 * s, max.Y - s), Glow, Curve(3 * s));
            return;
        }
        var y = MathF.Round((min.Y + max.Y) * .5f); var cap = Math.Min(4 * s, (max.X - min.X) * .5f);
        foreach (var (v, h, a, b) in new[] { (0f, 4f, max.X - cap, max.X), (4f, 8f, min.X + cap, max.X - cap), (12f, 4f, min.X, min.X + cap) })
            if (b > a) Turned(draw, "ScrollBarA", new(0, v), new(8, h), new(a, y - 4 * s), new(b, y + 4 * s), 1, White);
        if (hovered) draw.AddRectFilled(new(min.X + s, y - 3 * s), new(max.X - s, y + 3 * s), Glow, Curve(3 * s));
    }

    public void Line(ImDrawListPtr draw, float left, float right, float y)
        => Three(draw, "WindowA_Line", default, new(32, 4), new(left, MathF.Round(y)), new(right, MathF.Round(y) + 4 * Scale), 12, 12, White);

    // 同一个窗口里反复出现的细分隔。游戏的分隔线自带刻痕，一屏放上五六条就太花
    public static void Rule(ImDrawListPtr draw, float left, float right, float y)
    {
        y = MathF.Round(y);
        draw.AddRectFilled(new(left, y), new(right, y + MathF.Max(1, MathF.Round(Scale))), U32(ImGui.GetStyle().Colors[(int)ImGuiCol.Text] with { W = .13f }));
    }

    // 施法条：暗槽、橙色填充、青铜外框三层，同一张图里每行 20 高、内容上下对齐。
    // from 大于 0 时只亮中间一截，用来表示“正在进行但不知道还要多久”。
    public void Gauge(ImDrawListPtr draw, Vector2 min, Vector2 max, float fraction, float from = 0)
    {
        Vector2 cell = new(160, 20);
        // 外框实际占 x=4..156、y=3..16，换算成外框正好等于控件范围。
        var unit = (max.Y - min.Y) / 13;
        var outer = min - new Vector2(4, 3) * unit; var to = max + new Vector2(4, 4) * unit;
        Three(draw, "Parameter_Gauge", new(0, 100), cell, outer, to, 14, 14, White);
        var inner = min.X + 3 * unit; var width = max.X - min.X - 6 * unit;
        draw.PushClipRect(new(from > 0 ? inner + width * Math.Min(1, from) : min.X, min.Y), new(inner + width * Math.Clamp(fraction, 0, 1), max.Y), true);
        Three(draw, "Parameter_Gauge", new(0, 80), cell, outer, to, 14, 14, White);
        draw.PopClipRect();
        Three(draw, "Parameter_Gauge", default, cell, outer, to, 14, 14, White);
    }

    private static Vector2 Whole(Vector2 at) => new(MathF.Round(at.X), MathF.Round(at.Y));

    // 游戏的几种底：普通窗口（有无焦点两种边框）、提示、右键菜单、下拉列表、窗口里的内嵌面板。
    public enum Paper { Window, Focused, Tip, Menu, Dark, List, Panel }

    // 贴图四周有透明阴影和金属边。让纸面正好等于 ImGui 窗口范围、边框画到外面，内容就不会压住边框。
    public void Sheet(ImDrawListPtr draw, Paper paper, Vector2 min, Vector2 max, float alpha)
    {
        var s = Scale;
        switch (paper)
        {
            case Paper.List: Nine(draw, "ListB", default, new(32), min - new Vector2(4, 2) * s, max + new Vector2(4, 7) * s, new(10, 12, 10, 10), s, new(1, 1, 1, alpha)); break;
            // 透明系列里实心面板和窗口的渐变底不是一个颜色，像贴上去的色块；用游戏自己铺大片内容的半透明凹槽，跟着窗口的颜色走
            case Paper.Panel when Theme.Veiled: Nine(draw, "BgParts", new(34, 38), new(26), min, max, new(6), s, new(1, 1, 1, alpha)); break;
            case Paper.Panel: Nine(draw, "BgParts", new(0, 65), new(32), min - new Vector2(5, 4) * s, max + new Vector2(3, 4) * s, new(10), s, new(1, 1, 1, alpha)); break;
            case Paper.Dark: Frame(draw, Night + "WindowH_Bg_", min - new Vector2(5, 4) * s, max + new Vector2(5, 8) * s, 16, 16, 16, false, alpha); break;
            case Paper.Menu: Frame(draw, "WindowH_Bg_", min - new Vector2(5, 4) * s, max + new Vector2(5, 8) * s, 16, 16, 16, false, alpha); break;
            case Paper.Tip: Frame(draw, "WindowF_BgNormal_", min - new Vector2(5, 5) * s, max + new Vector2(5, 6) * s, 16, 64, 32, true, alpha); break;
            default: WindowSheet(draw, paper == Paper.Focused, min, max, alpha); break;
        }
    }

    // 窗口的底，层次和先后照游戏的布局文件：普通底、正在操作时的边、渐变。
    private void WindowSheet(ImDrawListPtr draw, bool focused, Vector2 min, Vector2 max, float alpha)
    {
        var s = Scale;
        Vector2 from = min - new Vector2(6, 6) * s, to = max + new Vector2(6, 15) * s;

        // 正在操作的窗口套一圈边：浅色和深色是黄铜，经典是银色，这三套自带底；透明系列只是一圈光，要叠在普通底上
        if (!focused || Theme.Veiled) Frame(draw, "WindowA_BgNormal_", from, to, 16, 64, 32, true, alpha);
        if (focused) Frame(draw, Selected + "_", from, to, 16, 64, 32, true, alpha);

        // 整张拉伸铺满，离贴图边缘上左右各 4、下 12
        if (Theme.Graded) Part(draw, Gradation, new(6, 2), new(24, 24), from + new Vector2(4, 4) * s, to - new Vector2(4, 12) * s, new(1, 1, 1, alpha));
    }

    // 四角、上下边、左右边、中间分别在四张贴图里。有纸纹的按原尺寸平铺，拉伸会把纹理放大；纯色的直接拉伸，少画很多块。
    private void Frame(ImDrawListPtr draw, string prefix, Vector2 min, Vector2 max, float side, float top, float bottom, bool tile, float alpha)
    {
        var scale = Scale;
        float w = Math.Min(side * scale, (max.X - min.X) / 2), t = Math.Min(top * scale, (max.Y - min.Y) * (top / (top + bottom))), b = Math.Min(bottom * scale, max.Y - min.Y - t);
        float[] xs = [min.X, min.X + w, max.X - w, max.X], ys = [min.Y, min.Y + t, max.Y - b, max.Y];
        for (var y = 0; y < 3; y++) for (var x = 0; x < 3; x++)
        {
            var name = prefix + (y == 1 ? x == 1 ? "HV" : "V" : x == 1 ? "H" : "Corner"); var atlas = Atlas[name];
            float sw = x == 1 ? atlas.X : w / scale, sh = y == 1 ? atlas.Y : y == 0 ? t / scale : b / scale;
            Vector2 source = new(x == 2 ? atlas.X - sw : 0, y == 2 ? atlas.Y - sh : 0), size = new(sw, sh);
            var tw = x == 1 && tile ? sw * scale : xs[x + 1] - xs[x]; var th = y == 1 && tile ? sh * scale : ys[y + 1] - ys[y];
            if (tw <= 0 || th <= 0) continue;
            for (var ty = ys[y]; ty < ys[y + 1]; ty += th) for (var tx = xs[x]; tx < xs[x + 1]; tx += tw)
            {
                var part = new Vector2(Math.Min(tw, xs[x + 1] - tx), Math.Min(th, ys[y + 1] - ty));
                // 接缝对齐到整像素，纸纹才不会在拼接处发虚。
                Part(draw, name, source, size * part / new Vector2(tw, th), Whole(new(tx, ty)), Whole(new Vector2(tx, ty) + part), new(1, 1, 1, alpha));
            }
        }
    }

    // 标题画面的菜单项：文字背后一团光晕，平时是暗的，指着时是蓝的。左右两端按原尺寸，中间拉长。
    public void TitleGlow(ImDrawListPtr draw, Vector2 min, Vector2 max, bool blue, float alpha)
        => Three(draw, "Title", new(blue ? 0 : 138, 0), new(118, 48), min, max, 58, 58, White with { W = alpha });
}
