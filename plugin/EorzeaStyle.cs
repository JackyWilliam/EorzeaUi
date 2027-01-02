using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Style;
using EorzeaUi.Themes;

// 把一套游戏主题的配色铺成完整的 ImGui 样式。控件大多用贴图画，这些颜色给贴图管不到的地方和插件自己画的东西用。
// 尺寸不分主题，向 DACT 看齐。
internal static class EorzeaStyle
{
    // 两边卫月给这个属性标的类型不同，国服也改过；直接写会绑死在编译时的那一种上，对不上就整个插件都加载不了，所以按名字取
    private static StyleModelV1 Standard => (StyleModelV1)typeof(StyleModelV1).GetProperty(nameof(StyleModelV1.DalamudStandard))!.GetValue(null)!;

    public static StyleModelV1 Build(GameTheme theme)
    {
        var s = (StyleModelV1)StyleModel.Deserialize(Standard.Serialize())!;
        s.Name = "艾欧泽亚";

        // 必须逐项写出：国服分支的 DalamudStandard 属性已换成 Tropical Sanctuary 的大边距，不能当原版用。
        s.Alpha = 1;
        s.WindowTitleAlign = new(0, .5f); s.WindowMenuButtonPosition = ImGuiDir.Right;
        s.TouchExtraPadding = Vector2.Zero; s.IndentSpacing = 21; s.ScrollbarRounding = 9;
        s.LogSliderDeadzone = 4; s.TabBorderSize = 0; s.ChildBorderSize = 1;
        s.ButtonTextAlign = new(.5f, .5f); s.SelectableTextAlign = Vector2.Zero; s.DisplaySafeAreaPadding = new(3, 3);
        s.WindowRounding = 8; s.WindowBorderSize = 1;
        s.ChildRounding = 4; s.PopupBorderSize = 1; s.FrameBorderSize = 1;

        // 16px 字号下控件高 28，与 DACT 相同；左右 12 是 DACT 下拉框的文字边距，也让标签文字避开贴图的斜角。
        // 按钮文字由插件自己居中绘制，不受内边距影响，固定大小的小图标按钮不会被挤坏。
        s.FramePadding = new(12, 6);
        s.FrameRounding = 8; s.GrabRounding = 8; s.TabRounding = 0; s.PopupRounding = 9;

        // 复选框与文字、标签与标签之间都是 4，取自游戏布局文件；滚动条去掉 ImGui 的内缩后正好是游戏的 8 宽，旋钮和滑块最小 16。
        s.WindowPadding = new(12, 8); s.ItemSpacing = new(8, 6); s.ItemInnerSpacing = new(4, 4); s.CellPadding = new(8, 5);
        s.ScrollbarSize = 14; s.GrabMinSize = 16;

        // 窗口底是贴图画的，卫月的背后模糊对它不起作用，只会白耗显卡。
        s.WindowBlurStrength = 0;
        s.WindowBlurTint = s.WindowBlurTintActive = s.WindowBlurLuminosity = Vector4.Zero;

        foreach (var (key, value) in Colors(theme.Palette)) s.Colors[key] = value;

        s.BuiltInColors = theme.Bright ? DeepColors(theme.Palette) : PaleColors(s.BuiltInColors, theme.Palette);
        return s;
    }

    // 用户自己样式的颜色。浅色文字的菜单里用它，和没装皮肤时一样看得清；用户的样式本身就是深色字时，换成卫月自带的。
    public static Vector4[] Plain(StyleModelV1? user)
    {
        var spare = Standard.Colors;
        var from = user is not null && user.Colors.TryGetValue("Text", out var ink) && ink.X + ink.Y + ink.Z > 1.8f ? user.Colors : spare;
        return [.. Enumerable.Range(0, (int)ImGuiCol.Count).Select(i => ((ImGuiCol)i).ToString()).Select(name => from.TryGetValue(name, out var color) || spare.TryGetValue(name, out color) ? color : Vector4.One)];
    }

    private static Dictionary<string, Vector4> Colors(Palette p) => new()
    {
        ["Text"] = p.Text,
        ["TextDisabled"] = p.Muted,
        ["WindowBg"] = p.Surface,
        ["ChildBg"] = Vector4.Zero,
        ["PopupBg"] = p.Raised,
        ["Border"] = A(p.Rim, .85f),
        ["BorderShadow"] = Vector4.Zero,
        ["FrameBg"] = p.Raised,
        ["FrameBgHovered"] = p.FrameHover,
        ["FrameBgActive"] = Mix(p.Raised, p.Glow, .35f),
        // 标题文字与正文共用 Text，标题栏只能用浅底，靠深浅区分窗口是否有焦点。
        ["TitleBg"] = Mix(p.Surface, p.Hover, .6f),
        ["TitleBgActive"] = Mix(p.Hover, p.Rim, .35f),
        ["TitleBgCollapsed"] = A(p.Hover, .92f),
        ["MenuBarBg"] = p.Hover,
        ["ScrollbarBg"] = A(p.Hover, .45f),
        ["ScrollbarGrab"] = p.Rim,
        ["ScrollbarGrabHovered"] = Mix(p.Rim, p.Accent, .5f),
        ["ScrollbarGrabActive"] = p.Accent,
        ["CheckMark"] = p.Accent,
        ["SliderGrab"] = Mix(p.Rim, p.Accent, .5f),
        ["SliderGrabActive"] = p.Accent,
        ["Button"] = p.Hover,
        ["ButtonHovered"] = Mix(p.Hover, p.Glow, .55f),
        ["ButtonActive"] = Mix(p.Hover, p.Accent, .22f),
        ["Header"] = A(p.Glow, .50f),
        ["HeaderHovered"] = A(p.Glow, .72f),
        ["HeaderActive"] = A(p.Glow, .95f),
        ["Separator"] = A(p.Rim, .65f),
        ["SeparatorHovered"] = p.Accent,
        ["SeparatorActive"] = p.Bronze,
        ["ResizeGrip"] = A(p.Rim, .40f),
        ["ResizeGripHovered"] = A(p.Accent, .70f),
        ["ResizeGripActive"] = p.Accent,
        ["Tab"] = Mix(p.Surface, p.Hover, .85f),
        ["TabHovered"] = Mix(p.Surface, p.Glow, .60f),
        ["TabActive"] = Mix(p.Surface, p.Glow, .85f),
        ["TabUnfocused"] = Mix(p.Surface, p.Hover, .60f),
        ["TabUnfocusedActive"] = Mix(p.Surface, p.Glow, .45f),
        ["DockingPreview"] = A(p.Glow, .70f),
        ["DockingEmptyBg"] = p.Hover,
        ["PlotLines"] = p.Accent,
        ["PlotLinesHovered"] = p.Alert,
        // 进度条的文字压在条上且用 Text，条必须是中浅色。
        ["PlotHistogram"] = p.Bar,
        ["PlotHistogramHovered"] = p.Glow,
        ["TableHeaderBg"] = p.Hover,
        ["TableBorderStrong"] = p.Rim,
        ["TableBorderLight"] = A(p.Rim, .45f),
        ["TableRowBg"] = Vector4.Zero,
        ["TableRowBgAlt"] = A(p.Accent, .07f),
        ["TextSelectedBg"] = A(p.Glow, .65f),
        ["DragDropTarget"] = p.Alert,
        ["NavHighlight"] = p.Accent,
        ["NavWindowingHighlight"] = A(p.Bronze, .70f),
        ["NavWindowingDimBg"] = A(Rgb(0x20140A), .30f),
        ["ModalWindowDimBg"] = A(Rgb(0x20140A), .45f),
    };

    // 深色底用的语义色。卫月的原值就是给深色底配的，只换两样：灰色改用这套主题的次要文字色，国服的灰偏蓝，放在绿底、蓝底上发脏；
    // 正红在深蓝底上发暗，调亮一些。
    private static DalamudColors PaleColors(DalamudColors? usual, Palette p)
    {
        var colors = usual ?? new();
        colors.DalamudGrey = colors.DalamudGrey2 = p.Muted;
        colors.DalamudGrey3 = Mix(p.Muted, p.Surface, .15f);
        colors.DalamudRed = colors.ErrorForeground = Rgb(0xFF7068);
        return colors;
    }

    // 浅色底用的语义色。卫月的原值放在浅底上看不清，所以保留色相、整体压深，"白色"改成深色。
    private static DalamudColors DeepColors(Palette p) => new()
    {
        DalamudRed = Rgb(0xB3261E), DalamudGrey = p.Grey ?? p.Muted, DalamudGrey2 = p.Grey ?? p.Muted, DalamudGrey3 = p.Dim ?? p.Muted,
        DalamudWhite = p.Word, DalamudWhite2 = p.Soft ?? p.Muted,
        DalamudOrange = Rgb(0x9A4A00), DalamudYellow = Rgb(0x785600), DalamudViolet = Rgb(0x6B3FA0),
        TankBlue = Rgb(0x1F5C9E), HealerGreen = Rgb(0x2C6A28), DPSRed = Rgb(0x9E2A22),
        ParsedGrey = Rgb(0x666058), ParsedGreen = Rgb(0x2B6B17), ParsedBlue = Rgb(0x0F55B5), ParsedPurple = Rgb(0x7A2BB5),
        ParsedOrange = Rgb(0xA04400), ParsedPink = Rgb(0xA82C78), ParsedGold = Rgb(0x755607),
        InfoForeground = Rgb(0x1C5490), InfoBackground = A(Rgb(0x7FAFDB), .35f),
        SuccessForeground = Rgb(0x27611F), SuccessBackground = A(Rgb(0x8DBB74), .40f),
        WarningForeground = Rgb(0x7F4100), WarningBackground = A(Rgb(0xF0B040), .40f),
        ErrorForeground = Rgb(0xA0201A), ErrorBackground = A(Rgb(0xE59A85), .40f),
        AttentionForeground = Rgb(0x7F4100), AttentionBackground = A(Rgb(0xF0B040), .40f),
    };

    private static Vector4 Rgb(uint c) => new((c >> 16 & 255) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f, 1);
    private static Vector4 A(Vector4 c, float alpha) => c with { W = alpha };
    private static Vector4 Mix(Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, t);
}
