using System.Runtime.InteropServices;

namespace EorzeaUi;

// 在 cimgui.dll 里定位 ImGui 的内部函数。
// 只拦导出函数不够：Combo、InputInt 等控件在库内部直接调用 BeginCombo、ButtonEx，不经过导出表。
// 导出函数大多只是转发一层，从它的第一条 jmp/call 就能找到真正的入口，不必写死随版本变化的地址。
internal static unsafe class CimguiTargets
{
    public static nint Resolve(nint module, string export)
    {
        if (!NativeLibrary.TryGetExport(module, export, out var address)) return 0;
        var code = (byte*)address;
        if (code[0] == 0xE9) return Inside(module, address + 5 + *(int*)(code + 1));
        for (var i = 0; i < 120; i++)
        {
            // 转发函数的 call 后面必定是 add rsp（48 83 C4）；同时要求目标落在本模块内，避免把数据字节误认成指令。
            // 返回 ImVec2 的函数（如 TabItemCalcSize）要先把结果搬出来，call 后面是 movsd xmm0,[rax]（F2 0F 10 00）。
            if (code[i] == 0xE8 && (code[i + 5] == 0x48 && code[i + 6] == 0x83 && code[i + 7] == 0xC4 || code[i + 5] == 0xF2 && code[i + 6] == 0x0F && code[i + 7] == 0x10 && code[i + 8] == 0x00))
                return Inside(module, address + i + 5 + *(int*)(code + i + 1));
            if (code[i] == 0xC3 && code[i + 1] == 0xCC) break;
        }
        return 0;
    }

    // 有的导出函数和内部函数内容完全一样，编译时被合并成一份，导出地址就是函数本体，没有转发可找。
    public static nint Direct(nint module, string export)
        => !NativeLibrary.TryGetExport(module, export, out var address) ? 0 : *(byte*)address == 0xE9 ? Inside(module, address + 5 + *(int*)(address + 1)) : address;

    private static nint Inside(nint module, nint target)
    {
        var pe = (byte*)module + *(int*)((byte*)module + 0x3C);
        var size = *(uint*)(pe + 24 + 56);
        return target > module && target < module + (nint)size ? target : 0;
    }
}
