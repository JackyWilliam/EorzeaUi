using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace EorzeaUi;

// 快捷搜索的按键，做法与 DACT 的 SearchHotkey 相同：卫月只在 ImGui 输入框打字时才把键盘转给 ImGui，
// 平时收不到按键，所以每帧直接读系统键盘状态，并且只在游戏窗口处于前台、没在游戏里打字时生效。
internal sealed class SearchHotkey(Options options, Func<int, bool>? keyState = null)
{
    private const int Escape = 0x1B;
    // 数字、字母和 F1–F12
    private static readonly int[] Keys = [.. Enumerable.Range('0', 10), .. Enumerable.Range('A', 26), .. Enumerable.Range(0x70, 12)];
    private readonly Func<int, bool> isDown = keyState ?? (key => (GetAsyncKeyState(key) & 0x8000) != 0);
    private bool wasDown, escaping;
    private long escapedAt = -1000;

    // 设置窗口正在录制新按键
    public bool Recording { get; set; }
    // 取消录制的那一下 Esc 还没松开、或刚松开时也算，否则同一下 Esc 会接着关掉窗口。
    // 卫月读的是游戏里的按键状态，比这里晚一两帧才知道松开了，所以多留一小会儿。
    public bool Busy => Recording || escaping || Environment.TickCount64 - escapedAt < 200;

    public static string Name(int key, Modifiers modifiers)
        => string.Concat(Enum.GetValues<Modifiers>().Where(x => x != Modifiers.None && modifiers.HasFlag(x)).Select(x => x + "+")) + (key >= 0x70 ? "F" + (key - 0x6F) : (char)key);

    private Modifiers Held => (isDown(0x11) ? Modifiers.Ctrl : 0) | (isDown(0x10) ? Modifiers.Shift : 0) | (isDown(0x12) ? Modifiers.Alt : 0) | (isDown(0x5B) || isDown(0x5C) ? Modifiers.Win : 0);

    // 每按一次只触发一次。修饰键要完全一致，Ctrl+Shift+T 不会被 Ctrl+T 触发。
    public bool Poll(Func<bool>? ready = null)
    {
        if (escaping) { escapedAt = Environment.TickCount64; escaping = isDown(Escape); }
        if (Recording) { Record(); wasDown = true; return false; } // 刚录好的组合键这时还按着，不能当成又按了一次
        var down = options.Search && isDown(options.Key) && Held == options.Modifiers;
        var pressed = down && !wasDown;
        wasDown = down;
        return pressed && (ready ?? Ready)();
    }

    private void Record()
    {
        if (isDown(Escape)) { Recording = false; escaping = true; return; }
        // 单独一个字母或数字会和打字、技能键冲突，必须带修饰键；F1–F12 可以单独用。
        var held = Held;
        foreach (var key in Keys)
        {
            if (!isDown(key) || held == Modifiers.None && key < 0x70) continue;
            options.Key = key; options.Modifiers = held; Recording = false; return;
        }
    }

    private static unsafe bool Ready()
    {
        _ = GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        if (process != Environment.ProcessId) return false;
        var module = RaptureAtkModule.Instance();
        return module is null || !module->IsTextInputActive();
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
}
