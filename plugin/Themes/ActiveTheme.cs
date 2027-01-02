using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EorzeaUi.Themes;

// 游戏此刻正在用的界面主题
internal static unsafe class ActiveTheme
{
    // 不读设置里的选项：设置可能已经改了、界面还没换过去。这里读的是游戏自己画界面时用的那个编号。
    // 界面还没建好时返回空
    public static int? Read()
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkUIColorHolder == null)
        {
            return null;
        }

        return stage->AtkUIColorHolder->ActiveColorThemeType;
    }
}
