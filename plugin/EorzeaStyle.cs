using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Style;

// 「艾欧泽亚」：FF14 浅色主题的羊皮纸底、青铜描边、金色选中光。
// 插件版的基础样式：颜色与导入串相同，尺寸向 DACT 看齐。
internal static class EorzeaStyle
{
    // 前八色与 DACT 的艾欧泽亚皮肤（DactTheme.cs）保持同值，两边同屏时不会有色差。
    public static readonly Vector4 Surface = Rgb(0xF4DAB5), Raised = Rgb(0xF9E6C8), Hover = Rgb(0xE8CAA0),
        Bronze = Rgb(0x765534), Accent = Rgb(0x805228), Text = Rgb(0x493728), Muted = Rgb(0x74604C), Rim = Rgb(0xA3865A);

    // DACT 的选中态靠游戏贴图发金光；Dalamud 样式不能带贴图，用这个金色代替。
    private static readonly Vector4 Glow = Rgb(0xF2BE5C);

    // 两边卫月给这个属性标的类型不同，国服也改过；直接写会绑死在编译时的那一种上，对不上就整个插件都加载不了，所以按名字取
    private static StyleModelV1 Standard => (StyleModelV1)typeof(StyleModelV1).GetProperty(nameof(StyleModelV1.DalamudStandard))!.GetValue(null)!;

    public static StyleModelV1 Build(bool wide = false)
    {
        var s = (StyleModelV1)StyleModel.Deserialize(Standard.Serialize())!;
        s.Name = "艾欧泽亚 Eorzea";

        // 全局样式作用于所有插件，改尺寸会挤坏写死布局的窗口，所以沿用原版 Dalamud Standard 的数值。
        // 必须逐项写出：国服分支的 DalamudStandard 属性已换成 Tropical Sanctuary 的大边距，不能当原版用。
        s.Alpha = 1;
        s.WindowPadding = new(8, 8); s.WindowTitleAlign = new(0, .5f); s.WindowMenuButtonPosition = ImGuiDir.Right;
        s.FramePadding = new(4, 3); s.ItemSpacing = new(8, 4); s.ItemInnerSpacing = new(4, 4); s.CellPadding = new(4, 2);
        s.TouchExtraPadding = Vector2.Zero; s.IndentSpacing = 21; s.ScrollbarSize = 16; s.ScrollbarRounding = 9; s.GrabMinSize = 13;
        s.LogSliderDeadzone = 4; s.TabBorderSize = 0; s.ChildBorderSize = 1;
        s.ButtonTextAlign = new(.5f, .5f); s.SelectableTextAlign = Vector2.Zero; s.DisplaySafeAreaPadding = new(3, 3);

        s.WindowRounding = 8; s.WindowBorderSize = 1;
        s.ChildRounding = 4;
        s.PopupRounding = 6; s.PopupBorderSize = 1;
        // DACT 用 12，但 ImGui 复选框共用这个圆角，12 会变成圆形，和单选框分不清。
        s.FrameRounding = 6; s.FrameBorderSize = 1;
        s.GrabRounding = 5; s.TabRounding = 5;

        // 纸面不透明，背后的模糊看不见，只会白耗显卡。
        s.WindowBlurStrength = 0;
        s.WindowBlurTint = s.WindowBlurTintActive = s.WindowBlurLuminosity = Vector4.Zero;

        foreach (var (key, value) in Colors()) s.Colors[key] = value;
        s.BuiltInColors = PluginColors();
        if (wide) Widen(s);
        return s;
    }

    // 用户自己样式的颜色。浅色文字的菜单里用它，和没装皮肤时一样看得清；用户的样式本身就是深色字时，换成卫月自带的。
    public static Vector4[] Plain(StyleModelV1? user)
    {
        var spare = Standard.Colors;
        var from = user is not null && user.Colors.TryGetValue("Text", out var ink) && ink.X + ink.Y + ink.Z > 1.8f ? user.Colors : spare;
        return [.. Enumerable.Range(0, (int)ImGuiCol.Count).Select(i => ((ImGuiCol)i).ToString()).Select(name => from.TryGetValue(name, out var color) || spare.TryGetValue(name, out color) ? color : Vector4.One)];
    }

    private static void Widen(StyleModelV1 s)
    {
        s.Name = "艾欧泽亚";
        // 16px 字号下控件高 28，与 DACT 相同；左右 12 是 DACT 下拉框的文字边距，也让标签文字避开贴图的斜角。
        // 按钮文字由插件自己居中绘制，不受内边距影响，固定大小的小图标按钮不会被挤坏。
        s.FramePadding = new(12, 6);
        s.FrameRounding = 8; s.GrabRounding = 8; s.TabRounding = 0; s.PopupRounding = 9;
        // 复选框与文字、标签与标签之间都是 4，取自游戏布局文件；滚动条去掉 ImGui 的内缩后正好是游戏的 8 宽，旋钮和滑块最小 16。
        s.WindowPadding = new(12, 8); s.ItemSpacing = new(8, 6); s.ItemInnerSpacing = new(4, 4); s.CellPadding = new(8, 5);
        s.ScrollbarSize = 14; s.GrabMinSize = 16;
        // 正文颜色用游戏浅色主题的文字色（UIColor 1）。插件版不再要求与 DACT 的面板同色。
        s.Colors["Text"] = GameText;
    }

    public static readonly Vector4 GameText = Rgb(0x4C342F);

    private static Dictionary<string, Vector4> Colors() => new()
    {
        ["Text"] = Text,
        ["TextDisabled"] = Muted,
        ["WindowBg"] = Surface,
        ["ChildBg"] = Vector4.Zero,
        ["PopupBg"] = Raised,
        ["Border"] = A(Rim, .85f),
        ["BorderShadow"] = Vector4.Zero,
        ["FrameBg"] = Raised,
        ["FrameBgHovered"] = Rgb(0xFFF3DC),
        ["FrameBgActive"] = Mix(Raised, Glow, .35f),
        // 标题文字与正文共用 Text，标题栏只能用浅底，靠深浅区分窗口是否有焦点。
        ["TitleBg"] = Mix(Surface, Hover, .6f),
        ["TitleBgActive"] = Mix(Hover, Rim, .35f),
        ["TitleBgCollapsed"] = A(Hover, .92f),
        ["MenuBarBg"] = Hover,
        ["ScrollbarBg"] = A(Hover, .45f),
        ["ScrollbarGrab"] = Rim,
        ["ScrollbarGrabHovered"] = Mix(Rim, Accent, .5f),
        ["ScrollbarGrabActive"] = Accent,
        ["CheckMark"] = Accent,
        ["SliderGrab"] = Mix(Rim, Accent, .5f),
        ["SliderGrabActive"] = Accent,
        ["Button"] = Hover,
        ["ButtonHovered"] = Mix(Hover, Glow, .55f),
        ["ButtonActive"] = Mix(Hover, Accent, .22f),
        ["Header"] = A(Glow, .50f),
        ["HeaderHovered"] = A(Glow, .72f),
        ["HeaderActive"] = A(Glow, .95f),
        ["Separator"] = A(Rim, .65f),
        ["SeparatorHovered"] = Accent,
        ["SeparatorActive"] = Bronze,
        ["ResizeGrip"] = A(Rim, .40f),
        ["ResizeGripHovered"] = A(Accent, .70f),
        ["ResizeGripActive"] = Accent,
        ["Tab"] = Mix(Surface, Hover, .85f),
        ["TabHovered"] = Mix(Surface, Glow, .60f),
        ["TabActive"] = Mix(Surface, Glow, .85f),
        ["TabUnfocused"] = Mix(Surface, Hover, .60f),
        ["TabUnfocusedActive"] = Mix(Surface, Glow, .45f),
        ["DockingPreview"] = A(Glow, .70f),
        ["DockingEmptyBg"] = Hover,
        ["PlotLines"] = Accent,
        ["PlotLinesHovered"] = Rgb(0xB5521B),
        // 进度条的文字压在条上且用 Text，条必须是中浅色。
        ["PlotHistogram"] = Rgb(0xDDA645),
        ["PlotHistogramHovered"] = Glow,
        ["TableHeaderBg"] = Hover,
        ["TableBorderStrong"] = Rim,
        ["TableBorderLight"] = A(Rim, .45f),
        ["TableRowBg"] = Vector4.Zero,
        ["TableRowBgAlt"] = A(Accent, .07f),
        ["TextSelectedBg"] = A(Glow, .65f),
        ["DragDropTarget"] = Rgb(0xB5521B),
        ["NavHighlight"] = Accent,
        ["NavWindowingHighlight"] = A(Bronze, .70f),
        ["NavWindowingDimBg"] = A(Rgb(0x20140A), .30f),
        ["ModalWindowDimBg"] = A(Rgb(0x20140A), .45f),
    };

    // 插件通过 ImGuiColors 取的语义色。原值是给深色底配的亮色，放在纸面上看不清，
    // 所以保留色相、整体压深，"白色"改为墨棕。
    private static DalamudColors PluginColors() => new()
    {
        DalamudRed = Rgb(0xB3261E), DalamudGrey = Rgb(0x6A5745), DalamudGrey2 = Rgb(0x6A5745), DalamudGrey3 = Rgb(0x705C48),
        DalamudWhite = Text, DalamudWhite2 = Rgb(0x5A4634),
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
