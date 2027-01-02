using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Style;
using System.Numerics;

namespace EorzeaUi.Themes;

// 把一套主题穿上：画控件的颜色、ImGui 样式、判断“插件自己改过颜色没有”的基准，三样必须同时换，
// 差一样就会出现旧颜色配新贴图，或者把没改过颜色的窗口当成插件自选的。
internal sealed class Wardrobe
{
    private readonly GameArt art;
    private StyleModelV1 style;

    public Wardrobe(GameArt art, GameTheme theme)
    {
        this.art = art;
        style = Cut(theme);
    }

    // 本皮肤样式的颜色，按 ImGui 的颜色编号排
    public Vector4[] Base { get; private set; } = [];

    public void Wear(GameTheme theme) => style = Cut(theme);

    public void Apply() => style.Apply();

    // 当前生效的是不是这套样式。登录时的角色样式、关闭样式编辑器都会让卫月重新套用用户的样式
    public bool IsOn
    {
        get
        {
            var current = ImGui.GetStyle();
            return current.Colors[(int)ImGuiCol.WindowBg] == Base[(int)ImGuiCol.WindowBg] && current.FramePadding == style.FramePadding;
        }
    }

    private StyleModelV1 Cut(GameTheme theme)
    {
        var made = EorzeaStyle.Build(theme);
        art.Theme = theme;
        Base = [.. Enumerable.Range(0, (int)ImGuiCol.Count).Select(i => made.Colors[((ImGuiCol)i).ToString()])];
        return made;
    }
}
