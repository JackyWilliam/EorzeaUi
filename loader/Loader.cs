using System.Reflection;
using System.Runtime.Loader;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace EorzeaUi;

// 重排窗口要用卫月的内部成员，而国服卫月改过这些内部结构，对着一边编译的程序到另一边会缺方法而加载失败。
// 所以安装包里带两份界面，启动时看清是哪一边的卫月，再加载对应的那份。用户不用选，库链里也只有一个条目。
public sealed class Loader : IDalamudPlugin
{
    private readonly IDalamudPlugin edition;

    public Loader(IDalamudPluginInterface plugin, IGameInteropProvider interop, ITextureProvider provider, IDataManager data, ICommandManager commands, IPluginLog log, IChatGui chat, IClientState client, ICondition condition)
    {
        var dalamud = typeof(IDalamudPluginInterface).Assembly;
        var name = IsChinese(dalamud) ? "EorzeaUi.CN" : "EorzeaUi.Global";
        log.Information("当前是{Side}卫月 {Version}，加载 {Name}", name == "EorzeaUi.CN" ? "国服" : "国际服", dalamud.GetName().Version!, name);
        // 放进和自己相同的加载环境：卫月停用或更新插件时会连同这一份一起卸掉，文件也不会被占住
        var type = AssemblyLoadContext.GetLoadContext(typeof(Loader).Assembly)!.LoadFromAssemblyName(new(name)).GetType("EorzeaUi.Plugin", true)!;
        // 不包装异常，日志里直接看到真正的原因
        edition = (IDalamudPlugin)Activator.CreateInstance(type, BindingFlags.DoNotWrapExceptions, null, [plugin, interop, provider, data, commands, log, chat, client, condition], null)!;
    }

    // 看卫月自己带的东西，不看界面语言、启动器目录或版本号：国际服也能设成中文，版本号两边各走各的。
    // 原来靠国服独有的一项设置来认，2027-01-01 它被删掉，国服就被当成国际服、整个插件都加载不了。
    // 所以改看两处轻易不会动的：官方仓库的地址只有国际服有；“简体中文客户端”是公开给所有插件用的，删了国服插件会大片失效。
    internal static bool IsChinese(Assembly dalamud)
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var official = dalamud.GetType("Dalamud.Plugin.Internal.Types.PluginRepository")?.GetField("MainRepoUrl", any) is not null;
        if (official) return false;
        var client = dalamud.GetType("Dalamud.Game.ClientLanguage");
        return client is not null && Enum.GetNames(client).Contains("ChineseSimplified");
    }

    public void Dispose() => edition.Dispose();
}
