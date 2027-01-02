using Dalamud.Bindings.ImGui;

namespace EorzeaUi.Windows;

// 卫月的样式编辑器开着没有。编辑期间皮肤要让开，才看得到改出来的样子；
// 国际服的编辑器还会把当前画面的颜色存进用户自己的预设，不让开就把皮肤颜色存进去了。
internal static class StyleEditing
{
    // 依次是国服旧版、国服 2027-01-02 起、国际服的标题。### 后面是窗口的固定代号，前面的字怎么改都认得
    private static readonly string[] Titles = ["Dalamud 样式编辑器", "###XlStyleEditor", "Dalamud Style Editor"];

    public static bool Active => Titles.Any(IsOpen);

    private static bool IsOpen(string title)
    {
        var window = ImGuiP.FindWindowByName(title);
        return !window.IsNull && window.WasActive;
    }
}
