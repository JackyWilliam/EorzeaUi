using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;

namespace EorzeaUi.Hosted;

// 国服安装器把用到的颜色按用途起了名字（Selected 选中、Control 输入框、Sunken 侧栏……），画什么都从里面取。
// 所以看颜色就知道画的是哪种东西。这里按名字读出来；他以后加颜色、改数值都不要紧，改了名字的那一种就照原样画。
internal sealed class HostPalette
{
    private const string Theme = "Dalamud.Interface.Internal.Windows.PluginInstaller.Design.InstallerTheme";

    // 安装器的强调色都从这个蓝色推出来。外面的插件不能改它，所以也按名字去找，找不到就保持蓝色
    private static readonly PropertyInfo? Blue = typeof(ImGuiColors).GetProperty("TankBlue") is { } blue && blue.GetSetMethod(true) is not null ? blue : null;

    private readonly Dictionary<string, PropertyInfo> named = [];
    private Dictionary<string, Vector4> colors = [];

    public HostPalette()
    {
        var theme = typeof(ImGuiColors).Assembly.GetType(Theme);
        if (theme is null) return;
        foreach (var property in theme.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (property.PropertyType == typeof(Vector4) && property.CanRead) named[property.Name] = property;
        }
    }

    // 换掉强调色，返回原来的，画完要还回去
    public static Vector4 Swap(Vector4 accent)
    {
        if (Blue is null) return accent;
        var before = (Vector4)Blue.GetValue(null)!;
        Blue.SetValue(null, accent);
        return before;
    }

    // 安装器每帧开头会重新算一遍颜色，所以要在它算完以后、动笔之前来读。bright 是底色偏浅的主题
    public void Read(bool bright)
    {
        if (bright)
        {
            Soften("TextSecondary", .88f);
            Soften("TextMuted", .74f);
        }

        colors = named.ToDictionary(x => x.Key, x => (Vector4)x.Value.GetValue(null)!);
    }

    public Vector4? this[string name] => colors.TryGetValue(name, out var color) ? color : null;

    // 画的时候颜色会乘上当前的透明度（淡入淡出、禁用），比较时也照样乘
    public bool Is(uint color, string name) => colors.TryGetValue(name, out var known) && ImGui.GetColorU32(known) == color;

    public bool Is(Vector4 color, string name) => colors.TryGetValue(name, out var known) && ImGui.ColorConvertFloat4ToU32(known) == ImGui.ColorConvertFloat4ToU32(color);

    // 次要文字原来是把正文颜色调淡。深色底上够清楚，浅色底上就太淡了，这里加深一点。
    private void Soften(string name, float least)
    {
        if (!named.TryGetValue(name, out var property) || property.SetMethod is null) return;
        var color = (Vector4)property.GetValue(null)!;
        if (color.W < least) property.SetValue(null, color with { W = least });
    }
}
