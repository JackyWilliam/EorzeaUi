using System.Numerics;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Windowing;

namespace EorzeaUi.Hosted;

// 托管卫月自己的窗口：内容、点击、数据都由它自己管，这里只在它画的时候换画法。
// 国服的安装器几天就重写一次内部结构，照着它的类另画一份，每次更新都会整页失效；这样做它怎么改都能用。
internal sealed class HostSkin(Func<nint> cimgui, GameArt art, Func<IDisposable> large, Action<Exception> report)
{
    // 安装器的强调色都从这个蓝色推出来：文字用它掺三成半正文色，按钮用它压暗三成。换成它以后得到的是游戏里的橙褐色
    private static readonly Vector4 Accent = new(.80f, .33f, 0, 1);

    private readonly HostPainter painter = new(art, new(), new(large));
    private DrawTap? tap;
    private bool broken;

    public IHostSkin Painter => painter;

    public Action Wrap(IWindow window) => () => Draw(window);

    private void Draw(IWindow window)
    {
        // 皮肤让开时（比如正在编辑样式）要看到的就是用户自己的样式
        if (!art.Skinned || broken)
        {
            window.Draw();
            return;
        }

        tap ??= new(cimgui(), Fail);
        var blue = ImGuiColors.TankBlue;
        ImGuiColors.TankBlue = Accent;
        painter.Begin();
        try
        {
            using (tap.Watch(painter)) window.Draw();
        }
        finally
        {
            painter.End();
            ImGuiColors.TankBlue = blue;
        }
    }

    // 换画法出错时窗口本身没坏，这次运行里不再换，照它原来的样子画
    private void Fail(Exception exception)
    {
        if (broken) return;
        broken = true;
        report(exception);
    }
}
