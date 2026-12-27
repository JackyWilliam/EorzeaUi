using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Serilog;

namespace EorzeaUi;

// DACT 对外开放的搜索接口（DACT 仓库的 Plugin/SearchIpc.cs）：设置、页面、帮助和每个悬浮窗的开关。
// 1.0.2.6 和更早的 DACT 没有这个接口，那时 List 返回空，快捷搜索只列出聊天命令能做的功能。
internal sealed class DactSearch(IDalamudPluginInterface plugin)
{
    private readonly ICallGateSubscriber<List<(string Id, int Group, string Title, string Where, string Keywords, bool? On)>> list
        = plugin.GetIpcSubscriber<List<(string, int, string, string, string, bool?)>>("DalamudActCompat.Search.List");
    private readonly ICallGateSubscriber<string, bool> open = plugin.GetIpcSubscriber<string, bool>("DalamudActCompat.Search.Open");
    private readonly ICallGateSubscriber<string, bool, bool> set = plugin.GetIpcSubscriber<string, bool, bool>("DalamudActCompat.Search.Set");

    // 没登录或没绑定时 DACT 也返回空
    public List<(string Id, int Group, string Title, string Where, string Keywords, bool? On)> List() => list.HasFunction ? Call(list.InvokeFunc, []) : [];
    // 搜索框开着时 DACT 可能刚好被停用，接口没了就当作没做成
    public bool Open(string id) => open.HasFunction && Call(() => open.InvokeFunc(id), false);
    public bool Set(string id, bool on) => set.HasFunction && Call(() => set.InvokeFunc(id, on), false);

    // DACT 里的错误会原样抛到这边。只记日志，别的搜索结果还要能用。
    private static T Call<T>(Func<T> call, T otherwise)
    {
        try { return call(); }
        catch (Exception exception) { Log.Error(exception, Lang.T("DACT 的搜索接口出错")); return otherwise; }
    }
}
