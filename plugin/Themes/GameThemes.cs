using System.Numerics;

namespace EorzeaUi.Themes;

// 游戏“界面主题”里的八套，排列顺序就是游戏自己的编号。
// 正文和次要文字取自游戏的颜色表 UIColor（第 1 到 3 行，每套一列），各种底的颜色量自贴图，其余按这套主题的样子配。
internal static class GameThemes
{
    // 输入框聚焦时的金边，透明系列共用
    private static readonly Vector4 Amber = Rgb(255, 187, 34, .13f);

    // 手画的刻痕和分隔，深色底的几套共用
    private static readonly Vector3 Soot = Vector3.Zero;
    private static readonly Vector4 Shade = new(0, 0, 0, .45f);
    private static readonly Vector4 Sheen = new(1, 1, 1, .09f);

    // 深色
    public static readonly GameTheme Dark = new()
    {
        Name = "Dark", Folder = "", Bright = false, Round = 1,
        Palette = new()
        {
            Surface = Hex(0x313031), Raised = Hex(0x424142), Hover = Hex(0x505050), FrameHover = Hex(0x626262),
            Text = Hex(0xFFFFFF), Muted = Hex(0xB4B4B4), Word = Hex(0xFFFFFF),
            Rim = Hex(0x7A7A7A), Bronze = Hex(0xD0AE6C), Accent = Hex(0xE6C07A), Glow = Hex(0x8F7340), Bar = Hex(0xA8741C), Alert = Hex(0xF08E37),
        },
        Tones = new()
        {
            Window = Rgb(49, 48, 49), Focused = Rgb(49, 48, 49), Menu = Rgb(66, 65, 66), Panel = Rgb(59, 59, 59),
            Button = Rgb(67, 66, 66), Plate = Rgb(72, 72, 72), DropDown = Rgb(72, 71, 72), Tab = Rgb(71, 70, 71), TabOn = Rgb(43, 43, 43),
            Field = Rgb(85, 85, 85), FieldOn = Rgb(255, 199, 72, .15f), RowOn = Rgb(247, 186, 99, .19f), RowHover = Rgb(0, 0, 0, .32f), Header = Rgb(73, 73, 73), List = Rgb(74, 74, 74),
        },
        Ink = new()
        {
            Icon = Hex(0xCFCCCF), IconShade = Soot, Note = Hex(0xCFCCCF), RowEdge = new(1, 1, 1, .22f), GrooveDark = Shade, GrooveLight = Sheen,
            SwitchOn = new(.78f, .55f, .18f, 1), SwitchOnShine = new(.90f, .69f, .32f, 1), Main = new(.86f, .58f, .16f, .9f), Badge = new(.72f, .45f, .10f, 1), BadgeEdge = new(0, 0, 0, .5f),
            SwitchOff = new(.36f, .36f, .36f, 1), SwitchShine = new(.44f, .44f, .44f, 1), SwitchEdge = new(0, 0, 0, .6f),
            Slab = Hex(0x313031), Pick = new(.43f, .33f, .16f, .95f), Deep = Hex(0x262626), Accent = new(.96f, .58f, .16f, 1),
        },
    };

    // 浅色
    public static readonly GameTheme Light = new()
    {
        Name = "Light", Folder = "img01/", Bright = true, Round = 1,

        // 与 DACT 的艾欧泽亚皮肤（DactTheme.cs）保持同值，两边同屏时不会有色差
        Palette = new()
        {
            Surface = Hex(0xF4DAB5), Raised = Hex(0xF9E6C8), Hover = Hex(0xE8CAA0), FrameHover = Hex(0xFFF3DC),
            Text = Hex(0x4C342F), Muted = Hex(0x74604C), Word = Hex(0x493728), Soft = Hex(0x5A4634), Grey = Hex(0x6A5745), Dim = Hex(0x705C48),
            Rim = Hex(0xA3865A), Bronze = Hex(0x765534), Accent = Hex(0x805228), Glow = Hex(0xF2BE5C), Bar = Hex(0xDDA645), Alert = Hex(0xB5521B),
        },
        Tones = new()
        {
            Window = Rgb(247, 219, 183), Focused = Rgb(247, 219, 183), Menu = Rgb(214, 178, 148), Panel = Rgb(230, 190, 152),
            Button = Rgb(98, 75, 56), Plate = Rgb(101, 78, 58), DropDown = Rgb(102, 78, 59), Tab = Rgb(100, 78, 58), TabOn = Rgb(61, 43, 23),
            Field = Rgb(204, 170, 136), FieldOn = Rgb(255, 199, 72, .15f), RowOn = Rgb(255, 190, 57, .5f), RowHover = Rgb(165, 81, 0, .19f), Header = Rgb(100, 77, 58), List = Rgb(221, 186, 155),
        },
        Ink = new()
        {
            Icon = new(.91f, .85f, .75f, 1), IconShade = new(.1f, .06f, .03f), Note = new(.91f, .85f, .75f, 1),
            RowEdge = new(.46f, .33f, .2f, .55f), GrooveDark = new(.46f, .33f, .2f, .38f), GrooveLight = new(1, .96f, .88f, .55f),
            SwitchOn = new(.92f, .51f, .07f, 1), SwitchOnShine = new(1, .62f, .16f, 1), Main = new(.95f, .52f, .10f, .9f), Badge = new(.80f, .36f, .05f, 1), BadgeEdge = new(.42f, .2f, .06f, .8f),
            SwitchOff = new(.84f, .78f, .69f, 1), SwitchShine = new(.91f, .86f, .78f, 1), SwitchEdge = new(.45f, .33f, .2f, .55f),
            Slab = new(.968f, .856f, .715f, 1), Pick = new(.97f, .74f, .24f, .92f), Deep = Hex(0x4C342F), Accent = new(.80f, .33f, 0, 1),
        },
    };

    // 最终幻想经典
    public static readonly GameTheme Classic = new()
    {
        Name = "Classic FF", Folder = "img02/", Bright = false, Round = .3f,
        Palette = new()
        {
            Surface = Hex(0x21009C), Raised = Hex(0x3124D6), Hover = Hex(0x3C32E0), FrameHover = Hex(0x5048F0),
            Text = Hex(0xFFFFFF), Muted = Hex(0xC4C4E4), Word = Hex(0xFFFFFF),
            Rim = Hex(0xA8A8C8), Bronze = Hex(0xD8D8E0), Accent = Hex(0xFFD75E), Glow = Hex(0x5C78D8), Bar = Hex(0xA8741C), Alert = Hex(0xFFB060),
        },
        Tones = new()
        {
            Window = Rgb(33, 0, 156), Focused = Rgb(33, 0, 156), Menu = Rgb(49, 36, 214), Panel = Rgb(8, 10, 134),
            Button = Rgb(92, 125, 247), Plate = Rgb(59, 51, 231), DropDown = Rgb(99, 130, 255), Tab = Rgb(45, 38, 202), TabOn = Rgb(16, 10, 120),
            Field = Rgb(51, 51, 238), FieldOn = Rgb(255, 255, 255, .15f), RowOn = Rgb(148, 190, 255, .5f), RowHover = Rgb(0, 4, 57, .5f), Header = Rgb(45, 38, 202), List = Rgb(48, 35, 211),
        },
        Ink = new()
        {
            Meaning = .85f,
            Icon = Hex(0xEFF3FF), IconShade = new(.04f, .04f, .3f), Note = Hex(0xEFF3FF), Disc = Rgb(99, 130, 255), RowEdge = new(.8f, .85f, 1, .45f), GrooveDark = Shade, GrooveLight = new(1, 1, 1, .2f),
            SwitchOn = new(.38f, .51f, 1, 1), SwitchOnShine = new(.58f, .70f, 1, 1), Main = new(.93f, .60f, .10f, .95f), Badge = new(.80f, .30f, .10f, 1), BadgeEdge = new(1, 1, 1, .7f),
            SwitchOff = new(.16f, .14f, .52f, 1), SwitchShine = new(.24f, .22f, .66f, 1), SwitchEdge = new(.8f, .8f, .9f, .7f),
            Slab = Hex(0x21009C), Pick = new(.25f, .33f, .72f, .95f), Deep = Hex(0x0C0038), Accent = new(1, .76f, .25f, 1),
        },
    };

    // 透明蓝
    public static readonly GameTheme ClearBlue = new()
    {
        Name = "Clear Blue", Folder = "img03/", Bright = false, Round = 0,
        Palette = new()
        {
            Surface = Hex(0x1F3464), Raised = Hex(0x1B2A4C), Hover = Hex(0x2A3D6B), FrameHover = Hex(0x3A5190),
            Text = Hex(0xFFFFFF), Muted = Hex(0xB6BDCE), Word = Hex(0xFFFFFF),
            Rim = Hex(0x5C78B4), Bronze = Hex(0x7FA8F0), Accent = Hex(0xA6C4FF), Glow = Hex(0x86623C), Bar = Hex(0xA8741C), Alert = Hex(0xF08E37),
        },
        Tones = new()
        {
            Window = Rgb(24, 28, 49, .88f), Focused = Rgb(41, 117, 222, .11f), Gradation = Rgb(44, 100, 208, .32f), Menu = Rgb(16, 32, 66, .95f), Panel = new(0, 0, 0, .2f),
            Button = Rgb(39, 73, 145), Plate = Rgb(61, 77, 115), DropDown = Rgb(56, 82, 138), Tab = Rgb(52, 75, 128), TabOn = Rgb(16, 42, 102),
            Field = Rgb(51, 68, 102, .93f), FieldOn = Amber, RowOn = Rgb(239, 158, 74, .34f), RowHover = Rgb(115, 150, 214, .34f), Header = Rgb(41, 62, 124), List = Rgb(41, 61, 107, .98f),
        },
        Ink = new()
        {
            Meaning = .72f,
            Icon = Hex(0xCED7EF), IconShade = Soot, Note = Hex(0xCED7EF), Disc = Rgb(66, 81, 115), RowEdge = new(.5f, .66f, .95f, .4f), GrooveDark = Shade, GrooveLight = Sheen,
            SwitchOn = new(.17f, .46f, .94f, 1), SwitchOnShine = new(.38f, .63f, 1, 1), Main = new(.16f, .50f, 1, .95f), Badge = new(.16f, .42f, .88f, 1), BadgeEdge = new(0, 0, 0, .4f),
            SwitchOff = new(.25f, .32f, .47f, 1), SwitchShine = new(.32f, .40f, .57f, 1), SwitchEdge = new(0, 0, 0, .5f),
            Slab = Hex(0x1F3464), Pick = new(.43f, .30f, .17f, .95f), Deep = Hex(0x1A2138), Accent = new(.36f, .66f, 1, 1),
        },
    };

    // 透明白
    public static readonly GameTheme ClearWhite = new()
    {
        Name = "Clear White", Folder = "img04/", Bright = true, Round = 0,
        Palette = new()
        {
            Surface = Hex(0xC7C7CD), Raised = Hex(0xCECECE), Hover = Hex(0xA6A7AC), FrameHover = Hex(0xDCDCDC),
            Text = Hex(0x000000), Muted = Hex(0x474747), Word = Hex(0x1A1A1A),
            Rim = Hex(0x7C7C80), Bronze = Hex(0x5A5A5A), Accent = Hex(0x7A3E00), Glow = Hex(0xE0A050), Bar = Hex(0xDDA645), Alert = Hex(0x9A3A00),
        },
        Tones = new()
        {
            Window = Rgb(181, 182, 189, .88f), Focused = Rgb(198, 195, 198, .11f), Gradation = Rgb(237, 235, 238, .32f), Menu = Rgb(173, 174, 181, .95f), Panel = Rgb(120, 120, 120, .2f),
            Button = Rgb(147, 147, 147), Plate = Rgb(166, 166, 166), DropDown = Rgb(139, 139, 139), Tab = Rgb(133, 133, 133), TabOn = Rgb(87, 87, 87),
            Field = Rgb(187, 187, 187, .93f), FieldOn = Amber, RowOn = Rgb(255, 125, 0, .34f), RowHover = Rgb(140, 142, 140, .34f), Header = Rgb(140, 140, 140), List = Rgb(156, 158, 156, .98f),
        },
        Ink = new()
        {
            Meaning = .72f, IconOn = Hex(0x8A5E00), Face = new(.78f, .78f, .79f, 1), Mark = new(.25f, .25f, .27f, 1),
            Icon = Hex(0x555755), IconShade = new(.9f, .9f, .9f), Note = Hex(0xFFFFFF), Disc = Rgb(195, 193, 195), RowEdge = new(.2f, .2f, .2f, .35f),
            GrooveDark = new(.25f, .25f, .27f, .38f), GrooveLight = new(1, 1, 1, .45f),
            SwitchOn = new(.27f, .29f, .33f, 1), SwitchOnShine = new(.40f, .42f, .47f, 1), Main = new(.20f, .21f, .25f, .95f), Badge = new(.25f, .27f, .31f, 1), BadgeEdge = new(0, 0, 0, .4f),
            SwitchOff = new(.72f, .72f, .74f, 1), SwitchShine = new(.80f, .80f, .82f, 1), SwitchEdge = new(.2f, .2f, .2f, .5f),
            Slab = Hex(0xC7C7CD), Pick = new(.92f, .66f, .36f, .95f), Deep = Hex(0x1A1A1A), Accent = new(.66f, .24f, 0, 1),
        },
    };

    // 透明绿
    public static readonly GameTheme ClearGreen = new()
    {
        Name = "Clear Green", Folder = "img05/", Bright = false, Round = 0,
        Palette = new()
        {
            Surface = Hex(0x356A1D), Raised = Hex(0x2C5222), Hover = Hex(0x2F6B2A), FrameHover = Hex(0x3F8040),
            Text = Hex(0xFFFFFF), Muted = Hex(0xC6D4C2), Word = Hex(0xFFFFFF),
            Rim = Hex(0x6FA850), Bronze = Hex(0x9ED46C), Accent = Hex(0xD2F2A0), Glow = Hex(0x7E6C34), Bar = Hex(0xA8741C), Alert = Hex(0xFFB060),
        },
        Tones = new()
        {
            Window = Rgb(33, 73, 24, .88f), Focused = Rgb(82, 138, 33, .11f), Gradation = Rgb(96, 178, 41, .32f), Menu = Rgb(41, 65, 16, .95f), Panel = new(0, 0, 0, .2f),
            Button = Rgb(72, 125, 19), Plate = Rgb(61, 115, 79), DropDown = Rgb(56, 139, 75), Tab = Rgb(45, 97, 22), TabOn = Rgb(16, 61, 0),
            Field = Rgb(68, 102, 51, .93f), FieldOn = Amber, RowOn = Rgb(239, 158, 74, .34f), RowHover = Rgb(115, 219, 123, .34f), Header = Rgb(40, 124, 60), List = Rgb(41, 106, 57, .98f),
        },
        Ink = new()
        {
            Meaning = .72f,
            Icon = Hex(0xCDE6C5), IconShade = Soot, Note = Hex(0xDDF2D6), Disc = Rgb(57, 101, 41), RowEdge = new(.65f, .9f, .5f, .4f), GrooveDark = Shade, GrooveLight = Sheen,
            SwitchOn = new(.36f, .68f, .12f, 1), SwitchOnShine = new(.54f, .84f, .28f, 1), Main = new(.42f, .74f, .10f, .95f), Badge = new(.24f, .54f, .08f, 1), BadgeEdge = new(0, 0, 0, .4f),
            SwitchOff = new(.22f, .38f, .18f, 1), SwitchShine = new(.29f, .48f, .24f, 1), SwitchEdge = new(0, 0, 0, .5f),
            Slab = Hex(0x356A1D), Pick = new(.42f, .36f, .13f, .95f), Deep = Hex(0x16300F), Accent = new(.62f, .92f, .30f, 1),
        },
    };

    // 透明灰
    public static readonly GameTheme ClearGray = new()
    {
        Name = "Clear Gray", Folder = "img06/", Bright = false, Round = 0,
        Palette = new()
        {
            Surface = Hex(0x3E4349), Raised = Hex(0x383A3E), Hover = Hex(0x4A4D52), FrameHover = Hex(0x5C5F64),
            Text = Hex(0xFFFFFF), Muted = Hex(0xC0C0C0), Word = Hex(0xFFFFFF),
            Rim = Hex(0x7E8288), Bronze = Hex(0xB4B4B4), Accent = Hex(0xE6C07A), Glow = Hex(0x826040), Bar = Hex(0xA8741C), Alert = Hex(0xF08E37),
        },
        Tones = new()
        {
            Window = Rgb(41, 48, 57, .88f), Focused = Rgb(107, 113, 115, .11f), Gradation = Rgb(106, 106, 108, .32f), Menu = Rgb(41, 40, 41, .95f), Panel = new(0, 0, 0, .2f),
            Button = Rgb(101, 101, 101), Plate = Rgb(87, 87, 87), DropDown = Rgb(97, 96, 97), Tab = Rgb(74, 74, 74), TabOn = Rgb(41, 40, 41),
            Field = Rgb(68, 68, 68, .93f), FieldOn = Amber, RowOn = Rgb(239, 158, 74, .34f), RowHover = Rgb(132, 130, 132, .34f), Header = Rgb(82, 82, 82), List = Rgb(75, 77, 75, .98f),
        },
        Ink = new()
        {
            Icon = Hex(0xD6D3D6), IconShade = Soot, Note = Hex(0xE2E0E2), Disc = Rgb(82, 85, 90), RowEdge = new(1, 1, 1, .25f), GrooveDark = Shade, GrooveLight = Sheen,
            SwitchOn = new(.56f, .60f, .66f, 1), SwitchOnShine = new(.70f, .74f, .80f, 1), Main = new(.52f, .57f, .64f, .95f), Badge = new(.44f, .48f, .54f, 1), BadgeEdge = new(0, 0, 0, .4f),
            SwitchOff = new(.25f, .26f, .28f, 1), SwitchShine = new(.32f, .33f, .35f, 1), SwitchEdge = new(0, 0, 0, .5f),
            Slab = Hex(0x3E4349), Pick = new(.43f, .31f, .19f, .95f), Deep = Hex(0x262626), Accent = new(.96f, .58f, .16f, 1),
        },
    };

    // 透明粉
    public static readonly GameTheme ClearPink = new()
    {
        Name = "Clear Pink", Folder = "img07/", Bright = true, Round = 0,
        Palette = new()
        {
            Surface = Hex(0xFAB1E5), Raised = Hex(0xFFC4EE), Hover = Hex(0xF29AD6), FrameHover = Hex(0xFFD8F5),
            Text = Hex(0x4C284C), Muted = Hex(0x664466), Word = Hex(0x4C284C),
            Rim = Hex(0xC0609C), Bronze = Hex(0x9A3E78), Accent = Hex(0x94206A), Glow = Hex(0xF4EE8A), Bar = Hex(0xF0CC58), Alert = Hex(0x9C1A55),
        },
        Tones = new()
        {
            Window = Rgb(255, 178, 231, .88f), Focused = Rgb(255, 255, 255, .11f), Gradation = Rgb(240, 176, 225, .32f), Menu = Rgb(255, 155, 231, .95f), Panel = Rgb(206, 84, 176, .2f),
            Button = Rgb(244, 109, 211), Plate = Rgb(179, 84, 152), DropDown = Rgb(233, 117, 214), Tab = Rgb(240, 122, 208), TabOn = Rgb(206, 83, 173),
            Field = Rgb(238, 136, 204, .93f), FieldOn = Amber, RowOn = Rgb(247, 255, 123, .34f), RowHover = Rgb(214, 85, 181, .34f), Header = Rgb(239, 136, 218), List = Rgb(239, 147, 214, .98f),
        },
        Ink = new()
        {
            Meaning = .72f, Face = new(.82f, .76f, .80f, 1), Mark = new(.46f, .16f, .38f, 1),
            Icon = Hex(0xFFF3F7), IconShade = new(.4f, .1f, .3f), Note = Hex(0xFFFFFF), Disc = Rgb(239, 138, 214), RowEdge = new(.6f, .2f, .46f, .4f),
            GrooveDark = new(.6f, .2f, .46f, .35f), GrooveLight = new(1, 1, 1, .5f),
            SwitchOn = new(.84f, .14f, .55f, 1), SwitchOnShine = new(.95f, .36f, .70f, 1), Main = new(.70f, .06f, .44f, .95f), Badge = new(.74f, .10f, .47f, 1), BadgeEdge = new(.4f, .05f, .28f, .6f),
            SwitchOff = new(.84f, .62f, .77f, 1), SwitchShine = new(.91f, .72f, .85f, 1), SwitchEdge = new(.5f, .15f, .38f, .5f),
            Slab = Hex(0xFAB1E5), Pick = new(.97f, .95f, .55f, .95f), Deep = Hex(0x4C284C), Accent = new(.62f, .05f, .40f, 1),
        },
    };

    // 顺序不能动，下标就是游戏的主题编号
    public static readonly IReadOnlyList<GameTheme> All = [Dark, Light, Classic, ClearBlue, ClearWhite, ClearGreen, ClearGray, ClearPink];

    // 游戏以后出了这里没有的新主题，先用浅色，和以前一样
    public static GameTheme For(int id) => id >= 0 && id < All.Count ? All[id] : Light;

    private static Vector4 Hex(uint c) => new((c >> 16 & 255) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f, 1);

    private static Vector4 Rgb(float r, float g, float b, float a = 1) => new(r / 255, g / 255, b / 255, a);
}
