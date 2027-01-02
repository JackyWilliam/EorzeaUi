using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace EorzeaUi.Windows;

// 本插件自己的设置：皮肤开关、搜索开关和快捷键。
internal sealed class OptionsWindow : Window
{
    private readonly Options options;
    private readonly QuickSearch quick;
    private readonly Action save;

    public OptionsWindow(Options options, QuickSearch quick, Action save) : base("FFUI", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
    {
        this.options = options; this.quick = quick; this.save = save;
    }

    public override void Draw()
    {
        RespectCloseHotkey = !quick.KeepOpen;
        var skin = options.Skin;
        if (ImGui.Checkbox(T("使用 FF14 界面"), ref skin)) { options.Skin = skin; save(); }
        QuickSearch.Note(T("包括控件皮肤和重新排版的窗口。也可以输入 /ffui 开关。"));
        ImGui.Separator();
        quick.Keys();
        quick.GuideButton();
        ImGui.Separator();
        QuickSearch.Author();
    }

    public override void OnClose() => quick.StopRecording();
}
