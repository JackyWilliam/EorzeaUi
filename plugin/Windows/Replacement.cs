using Dalamud.Interface.Windowing;

namespace EorzeaUi.Windows;

// 一个要换画面的卫月窗口：换成怎么画，以及标题、关闭和换回时各自要多做的事
internal sealed record Replacement(IWindow Window, Action Draw)
{
    public Func<string>? Title { get; init; }

    // 关闭前的收尾
    public Action? Closing { get; init; }

    // 正忙着，这时按 Esc 不能把窗口关掉
    public Func<bool>? Busy { get; init; }

    // 换回原版时的收尾
    public Action? Restore { get; init; }

    // 翻到窗口里的“快捷搜索”设置页；空就是没有这一页
    public Action? ShowSearchPage { get; init; }
}
