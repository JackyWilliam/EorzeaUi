#if !GLOBAL
using System.Collections.Concurrent;
using System.Reflection;
using Dalamud;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Internal.Windows.PluginInstaller.Backend;
using Dalamud.Interface.Internal.Windows.PluginInstaller.Backend.Models;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;

// 国服卫月 15.0.5.0 起，进度记在操作记录里，列表由后端算好再给出来；这里走的都是它自己的入口。
internal sealed class Probe(PluginInstallerWindow window) : IProbe
{
    private readonly List<PluginOperationTracker.OperationHandle> running = [];
    private object? kept;
    private PluginInstallerBackend Backend => window.backend;
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();

    // 每个插件要不要启用记在当前方案里
    public static void Want(ProfileManager profiles, string name, Guid id, bool on) => profiles.ActiveProfile.Model.Plugins.Add(new() { InternalName = name, WorkingPluginID = id, IsEnabled = on });
    // 国服去掉了“新”标记
    public static void See(DalamudConfiguration config, string name) { }

    public void Show(Page page)
    {
        // 没开开发者模式时，卫月会把开发工具那一组弹回“已安装”
        Service<DalamudConfiguration>.Get().DevMode = page == Page.Dev;
        (window.currentGroupKind, window.currentCategoryKind) = page switch
        {
            Page.Updatable => (Group.Installed, Category.UpdateablePlugins), Page.Favorites => (Group.Installed, Category.DisabledPlugins), Page.Collections => (Group.Management, Category.Profiles),
            Page.Available => (Group.Available, Category.All), Page.Dev => (Group.Installed, Category.DevInstalled), Page.News or Page.Changelog => (Group.Management, Category.PluginChangelogs), _ => (Group.Installed, Category.All),
        };
    }

    public string Opened => window.currentGroupKind.ToString();

    public Action Remember()
    {
        var (group, category, sort, dev) = (window.currentGroupKind, window.currentCategoryKind, Config.PluginListSortKind, Config.DevMode);
        return () => { (window.currentGroupKind, window.currentCategoryKind) = (group, category); (Config.PluginListSortKind, Config.DevMode) = (sort, dev); };
    }

    public void Start(Job job)
    {
        Rest();
        var kind = job switch { Job.Disable => PluginOperationKind.Disable, Job.Install => PluginOperationKind.Install, _ => PluginOperationKind.Update };
        // 全部更新时，卫月一开始就把整批都登记好，再一个个做
        Guid? batch = job == Job.UpdateAll ? Guid.NewGuid() : null;
        foreach (var plugin in Backend.runtime.catalog.Installed.Where(x => !x.IsDev).Take(batch is null ? 1 : 3))
            if (Backend.runtime.OperationTracker!.TryBegin(PluginOperationKeys.GetLockKeyForRegular(plugin.InternalName), PluginOperationKeys.GetInstalledPluginKey(plugin.EffectiveWorkingPluginId), plugin.Name, kind, batch, null, out var handle)) running.Add(handle!);
        running[0].UpdateStage(job switch { Job.Disable => PluginOperationStage.Unloading, Job.Install => PluginOperationStage.Downloading, _ => PluginOperationStage.Installing });
    }

    public void Finish() { foreach (var handle in running) { handle.MarkCompleted(); handle.Dispose(); } running.Clear(); }
    public void Rest() { Finish(); Backend.runtime.OperationTracker!.ClearFinished(); }

    // 走新排版自己的那条路，搜索后的排序和分类高亮才一起更新
    public string Search { get => window.searchText; set { window.searchText = value; window.listView.ResetScroll(); } }
    public bool Unsupported { get => window.showUnsupportedPlugins; set => window.showUnsupportedPlugins = value; }
    public void SortByState() => Config.PluginListSortKind = PluginSortKind.EnabledDisabled;
    public void Resort() => Backend.Catalog.NotifyUIPreferencesChanged();
    public void Tell() { Service<ProfileManager>.Get().NotifyDataChanged(); Backend.Catalog.NotifyUIPreferencesChanged(); }

    public IReadOnlyList<LocalPlugin> Installed
    {
        get
        {
            var rows = Backend.Catalog.QueryPlugins(new PluginListQuery(Group.Installed, Category.All, "", Config.PluginListSortKind, true, true, true, PluginGroupMode.None)).Rows;
            return [.. rows.Select(row => Backend.runtime.catalog.InstalledByKey[row.PluginKey])];
        }
    }

    public LocalPlugin Updatable => Backend.runtime.catalog.Updatable[0].InstalledPlugin;
    public bool Attached => Backend.runtime.pluginManager is not null && Backend.runtime.profileManager is not null;
    public bool ChangelogsLoaded => Backend.Changelogs.QueryChangelogs(false, true, "").Count > 0;

    // 图标缓存只有画内容时才用到，去掉它不会影响窗口自己的开关和大小
    public void Break(bool broken)
    {
        kept ??= window.imageCache;
        typeof(PluginInstallerWindow).GetField("imageCache", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, broken ? null : kept);
        if (!broken) kept = null;
    }

    // 国服先放开锁再通知，通知里还会重新算一遍可更新的插件
    public void Change(PluginManager manager) { using (manager.GetSyncScope()) Thread.Sleep(2); manager.NotifyInstalledPluginsChanged(); }

    // 新的合集页左边选合集、右边直接编辑，没有单独的编辑状态
    public void Edit(Guid? collection) => _ = collection;

    public IEnumerable<(string Name, Action Open, string? Leave)> Extra
    {
        get
        {
            void Repositories() => (window.currentGroupKind, window.currentCategoryKind) = (Group.Management, Category.Repositories);
            var plugin = Backend.runtime.catalog.Installed[0]; var key = PluginOperationKeys.GetInstalledPluginKey(plugin.EffectiveWorkingPluginId);
            yield return ("插件仓库", Repositories, null);
            yield return ("编辑仓库", () =>
            {
                Repositories(); var view = window.repoManagerView; var repo = Backend.Repos.GetOverview().Repos.Last();
                (view.editingRepo, view.editingName, view.editingURL, view.pendingModalID) = (repo, repo.CustomName ?? "", repo.URL, "编辑仓库###XlRepoEditModal");
            }, "取消");
            foreach (var tab in Enum.GetValues<Dalamud.Interface.Internal.Windows.PluginInstaller.Views.PluginSettingsView.SettingsTab>()) yield return ("插件设置" + (int)tab, () => window.OpenToSettings(tab), null);
            yield return ("新建方案", window.OpenToCreateProfile, null);
            yield return ("分享码", window.profileModals.ShowImportShareCode, "取消");
            yield return ("新建文件夹", () => window.profileModals.ShowTextPrompt("新建文件夹", "", "创建", _ => { }), "取消");
            yield return ("重置数据", () => window.modalsView.ShowResetConfigModal(key, plugin.Name), "取消");
        }
    }
}

// 预先放好的插件图标和截图，不去网上下载
internal sealed class Pictures
{
    private readonly Dictionary<string, PluginImageCache.IconCacheEntry> icons = [];
    private readonly Dictionary<string, PluginImageCache.ImageCacheEntry> images = [];

    public IEnumerable<(string Name, object Value)> Fields =>
    [
        ("cacheLock", new object()), ("iconEntries", icons), ("imageEntries", images), ("iconLru", new LinkedList<string>()), ("imageLru", new LinkedList<string>()),
        ("pendingDisposals", new ConcurrentQueue<(ulong, IDalamudTextureWrap)>()),
    ];

    public void Icon(string key, IDalamudTextureWrap icon) => icons[key] = new() { Loaded = new(icon, DateTime.Now) };
    // 没有截图的写成“正在下载”，它就不会真的去下载
    public void Images(string key, IDalamudTextureWrap?[] shots) => images[key] = new() { Textures = shots, HasAnyTexture = shots.Length > 0, IsInFlight = shots.Length == 0 };
}
#endif
