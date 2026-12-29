using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;

namespace EorzeaUi.Windows;

// 卫月刚启动时，插件和仓库各自加载到哪里。两边卫月的加载过程相同。
internal static class Loading
{
    // moving 是正在加载的那个插件。installed 由调用方给，不能在这里向卫月要：有的版本这时取列表会卡死。
    public static InstallerWork Describe(PluginManager manager, IEnumerable<LocalPlugin> installed, string moving)
    {
        if (!manager.PluginsReady && manager.ReposReady)
            return new(T("正在加载已安装的插件"), moving, Count(installed, x => x.State is PluginState.Loaded or PluginState.LoadError or PluginState.Loading, x => x.State == PluginState.Loading));
        if (manager.PluginsReady && !manager.ReposReady)
            return new(T("正在加载插件仓库"), "", Count(manager.Repos, x => x.IsEnabled, x => x.IsEnabled && x.State is not (PluginRepositoryState.Success or PluginRepositoryState.Fail)));
        return new(T("正在加载插件和仓库"), "", null);
    }

    private static (int, int)? Count<TItem>(IEnumerable<TItem> items, Func<TItem, bool> counted, Func<TItem, bool> pending)
    {
        var all = items.ToList(); var total = all.Count(counted);
        return total == 0 ? null : (total - all.Count(pending), total);
    }
}
