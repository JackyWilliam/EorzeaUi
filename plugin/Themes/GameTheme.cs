using System.Numerics;

namespace EorzeaUi.Themes;

// 样式颜色的底子。整张样式表有五十多种颜色，都从这十几种调出来（EorzeaStyle）。
internal sealed record Palette
{
    // 窗口、弹出层、控件悬停时的底色
    public required Vector4 Surface { get; init; }
    public required Vector4 Raised { get; init; }
    public required Vector4 Hover { get; init; }
    public required Vector4 FrameHover { get; init; }

    public required Vector4 Text { get; init; }
    public required Vector4 Muted { get; init; }

    // 插件取“白色”“浅白”“灰”“浅灰”时给它的颜色，要在窗口底上看得清。只有浅色底的主题用到，没写的用次要文字色
    public required Vector4 Word { get; init; }
    public Vector4? Soft { get; init; }
    public Vector4? Grey { get; init; }
    public Vector4? Dim { get; init; }

    // 描边、强调、选中、进度条、提醒
    public required Vector4 Rim { get; init; }
    public required Vector4 Bronze { get; init; }
    public required Vector4 Accent { get; init; }
    public required Vector4 Glow { get; init; }
    public required Vector4 Bar { get; init; }
    public required Vector4 Alert { get; init; }
}

// 各种底的平均颜色，量自贴图中间那一块；W 是平均不透明度。判断字和底分不分得清时用。
internal sealed record Tones
{
    public required Vector4 Window { get; init; }

    // 正在操作的窗口。透明系列里它只是叠在普通底上的一层淡光
    public required Vector4 Focused { get; init; }

    // 窗口底上面那层上下亮、中间暗的渐变。只有透明系列有
    public Vector4? Gradation { get; init; }

    public required Vector4 Menu { get; init; }
    public required Vector4 Panel { get; init; }
    public required Vector4 Button { get; init; }
    public required Vector4 Plate { get; init; }
    public required Vector4 DropDown { get; init; }
    public required Vector4 Tab { get; init; }
    public required Vector4 TabOn { get; init; }
    public required Vector4 Field { get; init; }
    public required Vector4 FieldOn { get; init; }
    public required Vector4 RowOn { get; init; }
    public required Vector4 RowHover { get; init; }
    public required Vector4 Header { get; init; }
    public required Vector4 List { get; init; }
}

// 游戏没有现成贴图、由我们手画的东西用的颜色
internal sealed record Ink
{
    // 圆按钮上的图标，和它边缘那圈刻痕
    public required Vector4 Icon { get; init; }
    public required Vector3 IconShade { get; init; }

    // “已开启”的图标，取自游戏圆按钮贴图
    public Vector4 IconOn { get; init; } = new(1, .94f, .16f, 1);

    // 直接画在窗口底上的关闭叉和展开箭头要乘上的颜色。浅底的透明系列里贴图是白的，看不见，要压深
    public Vector4 Mark { get; init; } = Vector4.One;

    // 按钮、下拉栏、标签这类要写白字的贴图乘上的颜色。透明白和透明粉的按钮本身很浅，白字看不清，压深一点
    public Vector4 Face { get; init; } = Vector4.One;

    // 插件指定的按钮颜色叠上去的浓度。按钮本身是彩色的主题，叠淡了会混成脏色
    public float Meaning { get; init; } = .45f;

    // 按钮右端的小字（快捷键）
    public required Vector4 Note { get; init; }

    // 空白圆按钮的底。空表示长条按钮两头本来就是圆的，拼起来就是一个圆
    public Vector4? Disc { get; init; }

    // 列表行指着时的描边，竖分隔的暗线和亮线
    public required Vector4 RowEdge { get; init; }
    public required Vector4 GrooveDark { get; init; }
    public required Vector4 GrooveLight { get; init; }

    // 开关的胶囊，开和关各有底色和上半截的亮面，外加描边。圆点是白的，开的底色不能太浅
    public required Vector4 SwitchOn { get; init; }
    public required Vector4 SwitchOnShine { get; init; }
    public required Vector4 SwitchOff { get; init; }
    public required Vector4 SwitchShine { get; init; }
    public required Vector4 SwitchEdge { get; init; }

    // 这一处最该点的那个按钮，叠在按钮贴图上
    public required Vector4 Main { get; init; }

    // 要引起注意的数字标签，上面写白字
    public required Vector4 Badge { get; init; }
    public required Vector4 BadgeEdge { get; init; }

    // 快捷搜索的底和选中行
    public required Vector4 Slab { get; init; }
    public required Vector4 Pick { get; init; }

    // 看不清的字要加深时，最深加到哪种颜色
    public required Vector4 Deep { get; init; }

    // 国服安装器的强调色，它自己会按深浅再调
    public required Vector4 Accent { get; init; }
}

// 游戏的一套界面主题。加一套新主题只要在 GameThemes 里加一份数据，绘制代码不用动。
internal sealed class GameTheme
{
    // 只用来写日志和给测试命名，和游戏颜色表里的列名一致
    public required string Name { get; init; }

    // 贴图放在 ui/uld 下的哪个子目录，空的是默认目录
    public required string Folder { get; init; }

    // 底是浅色的，字要用深色
    public required bool Bright { get; init; }

    // 控件的圆角程度：1 是圆头，0 是直角。手画的悬停光要和贴图的形状一致
    public required float Round { get; init; }

    public required Palette Palette { get; init; }
    public required Tones Tones { get; init; }
    public required Ink Ink { get; init; }

    // 正在操作的窗口那张贴图几乎全透明，只有发光的边，要先铺普通底
    public bool Veiled => Tones.Focused.W < .5f;

    // 窗口底上还要再盖一层渐变
    public bool Graded => Tones.Gradation is not null;
}
