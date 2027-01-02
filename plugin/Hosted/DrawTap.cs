using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace EorzeaUi.Hosted;

// 一笔直接画上去的图形或文字。返回 true 表示已经换成别的画法，原来那一笔不用再画。
internal interface IDrawWatcher
{
    bool Filled(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color, float rounding, ImDrawFlags flags);

    bool Outline(ImDrawListPtr draw, Vector2 min, Vector2 max, uint color, float rounding);

    bool Dot(ImDrawListPtr draw, Vector2 center, float radius, uint color);

    // 文字只换颜色和字体，内容和位置不动
    bool Text(ImDrawListPtr draw, ImFontPtr font, float size, Vector2 at, uint color, ReadOnlySpan<byte> text);
}

// 只在画某个窗口的那一小段时间里，把 ImGui 绑定库函数表中的几个绘制函数换成我们的，画完马上还原。
// 不用挂钩：挂钩会让所有插件的每一笔都绕一圈，而这里只关心一个窗口；也不改任何机器码，还原就是把地址写回去。
internal sealed unsafe class DrawTap
{
    private delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, Vector2, uint, float, int, void> filled;
    private delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, Vector2, uint, float, int, float, void> outline;
    private delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, float, uint, int, void> dot;
    private delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, uint, byte*, byte*, void> plain;
    private delegate* unmanaged[Cdecl]<ImDrawList*, ImFont*, float, Vector2, uint, byte*, byte*, float, Vector4*, void> sized;

    // 换上去的是静态函数，要靠它找到正在画的是哪一个
    private static DrawTap? current;

    private readonly void** table;
    private readonly List<(int Slot, nint Original, nint Ours)> slots = [];
    private readonly Action<Exception> fail;
    private IDrawWatcher? watcher;

    public DrawTap(nint cimgui, Action<Exception> fail)
    {
        this.fail = fail;
        table = FindTable(out var length);
        if (table == null) return;

        // 表里的先后随绑定库版本变，所以按函数地址去找，不写死序号
        filled = (delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, Vector2, uint, float, int, void>)Claim(cimgui, length, "ImDrawList_AddRectFilled", (nint)(delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, Vector2, uint, float, int, void>)&OnFilled);
        outline = (delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, Vector2, uint, float, int, float, void>)Claim(cimgui, length, "ImDrawList_AddRect", (nint)(delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, Vector2, uint, float, int, float, void>)&OnOutline);
        dot = (delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, float, uint, int, void>)Claim(cimgui, length, "ImDrawList_AddCircleFilled", (nint)(delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, float, uint, int, void>)&OnDot);
        plain = (delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, uint, byte*, byte*, void>)Claim(cimgui, length, "ImDrawList_AddText_Vec2", (nint)(delegate* unmanaged[Cdecl]<ImDrawList*, Vector2, uint, byte*, byte*, void>)&OnPlain);
        sized = (delegate* unmanaged[Cdecl]<ImDrawList*, ImFont*, float, Vector2, uint, byte*, byte*, float, Vector4*, void>)Claim(cimgui, length, "ImDrawList_AddText_FontPtr", (nint)(delegate* unmanaged[Cdecl]<ImDrawList*, ImFont*, float, Vector2, uint, byte*, byte*, float, Vector4*, void>)&OnSized);
    }

    // 找不到函数表时什么都不换，窗口照原样画
    public bool Ready => slots.Count == 5;

    // 从调用到释放之间画的东西，都先问过 watcher
    public Scope Watch(IDrawWatcher watcher) => new(this, watcher);

    public readonly ref struct Scope : IDisposable
    {
        private readonly DrawTap tap;
        private readonly DrawTap? outer;
        private readonly IDrawWatcher? before;

        public Scope(DrawTap tap, IDrawWatcher watcher)
        {
            this.tap = tap;
            outer = current;
            before = tap.watcher;
            tap.watcher = watcher;
            current = tap;
            foreach (var (slot, _, ours) in tap.slots) tap.table[slot] = (void*)ours;
        }

        public void Dispose()
        {
            // 画到一半出错也会走到这里，函数表一定要还原，否则之后所有窗口都会绕进来
            foreach (var (slot, original, _) in tap.slots) tap.table[slot] = (void*)original;
            tap.watcher = before;
            current = outer;
        }
    }

    // 绑定库把函数表放在一个不公开的静态字段里。只在启动时读一次，读不到就放弃，不影响其他功能。
    private static void** FindTable(out int length)
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        length = 0;
        var holder = typeof(ImGui).GetField("funcTable", any)?.GetValue(null);
        if (holder is null) return null;
        if (holder.GetType().GetField("_vtable", any)?.GetValue(holder) is not Pointer address) return null;
        if (holder.GetType().GetProperty("Length", any)?.GetValue(holder) is not int count) return null;
        length = count;
        return (void**)Pointer.Unbox(address);
    }

    private nint Claim(nint cimgui, int length, string export, nint ours)
    {
        if (!NativeLibrary.TryGetExport(cimgui, export, out var original)) return 0;
        for (var slot = 0; slot < length; slot++)
        {
            if ((nint)table[slot] != original) continue;
            slots.Add((slot, original, ours));
            return original;
        }
        return 0;
    }

    // 我们自己画贴图时也会用到这些函数，那时不能再问一遍，否则会没完没了地绕回来
    private IDrawWatcher? Borrow()
    {
        var asked = watcher;
        watcher = null;
        return asked;
    }

    // 异常穿过原生代码会让游戏直接崩溃，所以在这里截住，那一笔改回原来的画法
    private bool Broken(Exception exception)
    {
        fail(exception);
        return false;
    }

    private static ReadOnlySpan<byte> Words(byte* begin, byte* end)
        => end != null ? new(begin, (int)(end - begin)) : MemoryMarshal.CreateReadOnlySpanFromNullTerminated(begin);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFilled(ImDrawList* draw, Vector2 min, Vector2 max, uint color, float rounding, int flags)
    {
        var tap = current!;
        var asked = tap.Borrow();
        var done = false;
        try { done = asked?.Filled(new(draw), min, max, color, rounding, (ImDrawFlags)flags) == true; }
        catch (Exception exception) { done = tap.Broken(exception); }
        finally { tap.watcher = asked; }
        if (!done) tap.filled(draw, min, max, color, rounding, flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnOutline(ImDrawList* draw, Vector2 min, Vector2 max, uint color, float rounding, int flags, float thickness)
    {
        var tap = current!;
        var asked = tap.Borrow();
        var done = false;
        try { done = asked?.Outline(new(draw), min, max, color, rounding) == true; }
        catch (Exception exception) { done = tap.Broken(exception); }
        finally { tap.watcher = asked; }
        if (!done) tap.outline(draw, min, max, color, rounding, flags, thickness);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDot(ImDrawList* draw, Vector2 center, float radius, uint color, int segments)
    {
        var tap = current!;
        var asked = tap.Borrow();
        var done = false;
        try { done = asked?.Dot(new(draw), center, radius, color) == true; }
        catch (Exception exception) { done = tap.Broken(exception); }
        finally { tap.watcher = asked; }
        if (!done) tap.dot(draw, center, radius, color, segments);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnPlain(ImDrawList* draw, Vector2 at, uint color, byte* begin, byte* end)
    {
        var tap = current!;
        var asked = tap.Borrow();
        var done = false;
        try { done = asked?.Text(new(draw), ImGui.GetFont(), ImGui.GetFontSize(), at, color, Words(begin, end)) == true; }
        catch (Exception exception) { done = tap.Broken(exception); }
        finally { tap.watcher = asked; }
        if (!done) tap.plain(draw, at, color, begin, end);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSized(ImDrawList* draw, ImFont* font, float size, Vector2 at, uint color, byte* begin, byte* end, float wrap, Vector4* clip)
    {
        var tap = current!;
        // 自动换行和限定范围的文字要由 ImGui 排版，原样画
        var simple = wrap <= 0 && clip == null;
        var asked = tap.Borrow();
        var done = false;
        try { done = simple && asked?.Text(new(draw), new(font), size, at, color, Words(begin, end)) == true; }
        catch (Exception exception) { done = tap.Broken(exception); }
        finally { tap.watcher = asked; }
        if (!done) tap.sized(draw, font, size, at, color, begin, end, wrap, clip);
    }
}
