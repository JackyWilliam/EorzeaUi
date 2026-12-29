using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Serilog;

[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("Dalamud")]

namespace System.Runtime.CompilerServices
{
    // 运行时认这个特性名，放行对 Dalamud 内部成员的访问；.NET 没有公开它，需要自己声明。
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
    {
        public string AssemblyName { get; } = assemblyName;
    }
}

namespace EorzeaUi.Windows
{
    // 顶替卫月自带窗口在窗口列表里的位置：开关、焦点、大小、打开和关闭时的处理全部转给原窗口，只有画面换成新的排版。
    // 这样命令、标题菜单和其他插件照旧操作原窗口，换回去时也不丢状态。不用 Harmony 打补丁，
    // 因为再带一份 Harmony 会多挂一层 JIT 钩子，国服卫月已经为此和加固插件冲突过。
    internal sealed class RelayWindow(IWindow inner, Action draw, Action<Exception> fail, Action? closing = null, Func<string>? title = null, Func<bool>? busy = null, Vector2? least = null) : IWindow
    {
        private int failures;
        private long pause;

        // 插件正在更新或卸载的那一瞬间，它的数据会读不了。报一次错不代表新窗口不能用，隔半秒再试；连着几次都不行才换回原版。
        public void Draw()
        {
            if (Environment.TickCount64 < pause) { ImGui.TextDisabled(T("正在刷新……")); return; }
            try { draw(); failures = 0; }
            catch (Exception exception)
            {
                if (++failures >= 5) { fail(exception); return; }
                pause = Environment.TickCount64 + 500;
                Log.Warning(exception, T("FFUI 的窗口没画完，稍后重试"));
            }
        }

        public string? Namespace { get => inner.Namespace; set => inner.Namespace = value; }
        // “###”后面才是窗口的身份，只换前面显示的字，位置和大小的记录仍然对得上
        public string WindowName { get => title is null || inner.WindowName.IndexOf("###") is var at && at < 0 ? inner.WindowName : title() + inner.WindowName[at..]; set => inner.WindowName = value; }
        public bool IsFocused { get => inner.IsFocused; set => inner.IsFocused = value; }
        public bool IsHovered { get => inner.IsHovered; set => inner.IsHovered = value; }
        public bool RespectCloseHotkey { get => inner.RespectCloseHotkey && busy?.Invoke() != true; set => inner.RespectCloseHotkey = value; }
        public bool InhibitAtkCollision { get => inner.InhibitAtkCollision; set => inner.InhibitAtkCollision = value; }
        public bool DisableWindowSounds { get => inner.DisableWindowSounds; set => inner.DisableWindowSounds = value; }
        public uint OnOpenSfxId { get => inner.OnOpenSfxId; set => inner.OnOpenSfxId = value; }
        public uint OnCloseSfxId { get => inner.OnCloseSfxId; set => inner.OnCloseSfxId = value; }
        public bool DisableFadeInFadeOut { get => inner.DisableFadeInFadeOut; set => inner.DisableFadeInFadeOut = value; }
        public Vector2? Position { get => inner.Position; set => inner.Position = value; }
        public ImGuiCond PositionCondition { get => inner.PositionCondition; set => inner.PositionCondition = value; }
        // 原窗口的排版可能比新排版窄，而且每帧都会重设自己的大小范围，只能在读的时候放宽到新排版要的最小值
        public Vector2? Size { get => least is { } wide && inner.Size is { } size ? Vector2.Max(size, wide) : inner.Size; set => inner.Size = value; }
        public ImGuiCond SizeCondition { get => inner.SizeCondition; set => inner.SizeCondition = value; }
        public WindowSizeConstraints? SizeConstraints { get => least is { } wide && inner.SizeConstraints is { } limits ? limits with { MinimumSize = Vector2.Max(limits.MinimumSize, wide) } : inner.SizeConstraints; set => inner.SizeConstraints = value; }
        public bool? Collapsed { get => inner.Collapsed; set => inner.Collapsed = value; }
        public ImGuiCond CollapsedCondition { get => inner.CollapsedCondition; set => inner.CollapsedCondition = value; }
        public ImGuiWindowFlags Flags { get => inner.Flags; set => inner.Flags = value; }
        public bool ForceMainWindow { get => inner.ForceMainWindow; set => inner.ForceMainWindow = value; }
        public float? BgAlpha { get => inner.BgAlpha; set => inner.BgAlpha = value; }
        public bool ShowCloseButton { get => inner.ShowCloseButton; set => inner.ShowCloseButton = value; }
        public bool AllowPinning { get => inner.AllowPinning; set => inner.AllowPinning = value; }
        public bool AllowClickthrough { get => inner.AllowClickthrough; set => inner.AllowClickthrough = value; }
        public bool AllowBackgroundBlur { get => inner.AllowBackgroundBlur; set => inner.AllowBackgroundBlur = value; }
        public bool IsPinned { get => inner.IsPinned; set => inner.IsPinned = value; }
        public bool IsClickthrough { get => inner.IsClickthrough; set => inner.IsClickthrough = value; }
        public bool IsTopMost { get => inner.IsTopMost; set => inner.IsTopMost = value; }
        public List<TitleBarButton> TitleBarButtons { get => inner.TitleBarButtons; set => inner.TitleBarButtons = value; }
        public bool IsOpen { get => inner.IsOpen; set => inner.IsOpen = value; }
        public bool RequestFocus { get => inner.RequestFocus; set => inner.RequestFocus = value; }
        public void Toggle() => inner.Toggle();
        public void BringToFront() => inner.BringToFront();
        public void PreOpenCheck() => inner.PreOpenCheck();
        public bool DrawConditions() => inner.DrawConditions();
        public void PreDraw() => inner.PreDraw();
        public void PostDraw() => inner.PostDraw();
        public void OnOpen() => inner.OnOpen();
        // 新排版自己的收尾要先做，原窗口关闭时可能正要用到它整理好的数据
        public void OnClose()
        {
            try { closing?.Invoke(); }
            catch (Exception exception) { fail(exception); }
            inner.OnClose();
        }
        public void OnSafeToRemove() => inner.OnSafeToRemove();
        public void Update() => inner.Update();
    }
}
