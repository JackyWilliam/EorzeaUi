#if GLOBAL
using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Condition = Dalamud.Interface.Internal.PluginCategoryManager.CategoryInfo.AppearCondition;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;
using Kind = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.LoadingIndicatorKind;
using Sort = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.PluginSortKind;
using Status = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.OperationStatus;

namespace EorzeaUi.Windows;

// 国际服卫月的安装器。数据、安装、更新、启停、右键菜单和弹窗都在 PluginInstallerWindow 一个类里，这里只是转给它。
// 画的时候一直占着它的 listLock。更新插件时后台线程先占住插件列表的锁，再来等 listLock，
// 所以从 Frame 里调用到的任何地方都不能等插件列表的锁（Manager.InstalledPlugins 一类的属性会等），否则两边互相等，游戏卡死。
internal sealed class GlobalInstaller(PluginInstallerWindow window) : IInstaller
{
    public IInstallerPages Pages { get; } = new GlobalPages(window);
    public IInstallerList List { get; } = new GlobalList(window);
    public IInstallerRepos Repos { get; } = new GlobalRepos();
    public IPluginActions Actions { get; } = new GlobalActions(window);
    public IInstallerTools Tools { get; } = new GlobalTools(window);
    public IInstallerProgress Progress { get; } = new GlobalProgress(window);
    public PluginImageCache Images => window.imageCache;
    public Vector2? Least => null;
    public string? NewDalamud => window.staleDalamudNewVersion;

    public void Frame(Action content)
    {
        using var gate = window.listLock.EnterScope();
        content();
    }

    public bool DrawLoading() => window.DrawPluginListLoading();

    public void DrawPopups()
    {
        window.DrawErrorModal(); window.DrawUpdateModal(); window.DrawTestingWarningModal(); window.DrawDeletePluginConfigWarningModal(); window.DrawFeedbackModal();
    }
}

internal sealed class GlobalPages(PluginInstallerWindow window) : IInstallerPages
{
    private PluginCategoryManager Core => window.categoryManager;
    private bool Collections => Group == Group.Installed && Category == Category.PluginProfiles;

    public Group Group => Core.CurrentGroupKind;
    public Category Category => Core.CurrentCategoryKind;
    public bool Valid => Core.IsSelectionValid;
    public PageLook Look => Collections ? new(false, SearchBar.Disabled) : Group == Group.Changelog ? new(false, SearchBar.Log) : new(Category != Category.IconTester, SearchBar.Plugins);

    public IEnumerable<PageGroup> Groups()
    {
        foreach (var group in Core.GroupList)
        {
            if (group.GroupKind == Group.DevTools && !window.hasDevPlugins) continue;
            var count = group.GroupKind switch { Group.Installed => window.pluginListInstalled.Count, Group.Available => window.pluginListAvailable.Count, _ => 0 };
            yield return new(group.GroupKind, group.Name, group.GroupKind == Group, count, group.GroupKind == Group.Installed ? window.pluginListUpdatable.Count : 0);
        }
    }

    public IEnumerable<PageCategory> Categories(Group kind)
    {
        // 更新插件时，后台线程会直接重排“所有插件”的分类，不管这边是不是正在画，所以先复制一份
        foreach (var category in Find(kind).Categories.ToArray())
        {
            var info = Core.CategoryList.First(x => x.CategoryKind == category);
            if (info.Condition == Condition.DoPluginTest && !Service<DalamudConfiguration>.Get().DoPluginTest || info.Condition == Condition.AnyHiddenPlugins && !window.hasHiddenPlugins) continue;
            // 国际服只有少数几种语言翻译了“收藏”这一项
            yield return new(category, category == Category.FavoritePlugins ? T("收藏") : info.Name, Category == category, category == Category.UpdateablePlugins ? window.pluginListUpdatable.Count : 0, Core.IsCategoryHighlighted(category));
        }
    }

    private PluginCategoryManager.GroupInfo Find(Group kind) => Core.GroupList.First(x => x.GroupKind == kind);

    public void Go(Group group) { if (group == Group) Core.CurrentCategoryKind = Find(group).Categories[0]; else Core.CurrentGroupKind = group; }
    public void Go(Category category) => Core.CurrentCategoryKind = category;

    public bool TakeChange()
    {
        if (!Core.IsContentDirty) return false;
        Core.ResetContentDirty();
        return true;
    }

    public void DrawPage()
    {
        if (Collections) DrawCollections();
        else if (Category == Category.IconTester) window.DrawImageTester();
        else window.DrawChangelogList(Category != Category.PluginChangelogs, Category != Category.DalamudChangelogs);
    }

    // 合集页是卫月原来的代码，编辑合集时每画一个插件都要等一次插件列表的锁，一等就可能卡死（卫月国际服原版也会）。
    // 所以只试着拿，拿不到这一帧就不画，下一帧再来。
    private void DrawCollections()
    {
        var gate = Service<PluginManager>.Get().pluginListLock;
        if (!gate.TryEnter()) { ImGui.TextDisabled(T("正在刷新……")); return; }
        try { window.profileManagerWidget.Draw(); }
        finally { gate.Exit(); }
    }
}

internal sealed class GlobalList(PluginInstallerWindow window) : IInstallerList
{
    private static PluginManager Manager => Service<PluginManager>.Get();

    public string Search
    {
        get => window.searchText;
        // 默认会跟着搜索切换排序：搜索时按匹配度，清空后按名称；用户自己选过排序就不再跟着变
        set
        {
            window.searchText = value;
            if (window.adaptiveSort)
            {
                var searching = !string.IsNullOrWhiteSpace(value);
                window.sortKind = searching ? Sort.SearchScore : Sort.Alphabetical;
                window.filterText = searching ? PluginInstallerWindow.Locs.SortBy_SearchScore : PluginInstallerWindow.Locs.SortBy_Alphabetical;
            }
            if (window.adaptiveSort || window.sortKind == Sort.SearchScore) window.ResortPlugins();
            window.UpdateCategoriesOnSearchChange(null);
        }
    }

    public void ClearSearch() => window.ClearSearch();
    public bool Filtered => window.HasActivePluginFilters();
    public void DrawFilter() => window.DrawPluginFilterPopup();

    public void DrawSort(float width)
    {
        (string Name, Sort Kind)[] all =
        [
            (PluginInstallerWindow.Locs.SortBy_SearchScore, Sort.SearchScore), (PluginInstallerWindow.Locs.SortBy_Alphabetical, Sort.Alphabetical), (PluginInstallerWindow.Locs.SortBy_DownloadCounts, Sort.DownloadCount),
            (PluginInstallerWindow.Locs.SortBy_LastUpdate, Sort.LastUpdate), (PluginInstallerWindow.Locs.SortBy_NewOrNot, Sort.NewOrNot), (PluginInstallerWindow.Locs.SortBy_EnabledDisabled, Sort.EnabledDisabled), (PluginInstallerWindow.Locs.SortBy_ProfileOrNot, Sort.ProfileOrNot),
        ];
        ImGui.SetNextItemWidth(width);
        using var combo = ImRaii.Combo("###sort", all.First(x => x.Kind == window.sortKind).Name);
        if (!combo) return;
        foreach (var (name, kind) in all)
        {
            // 没有搜索内容就没有匹配度可比
            if (kind == Sort.SearchScore && string.IsNullOrWhiteSpace(window.searchText)) continue;
            if (!ImGui.Selectable(name, window.sortKind == kind)) continue;
            window.sortKind = kind; window.filterText = name; window.adaptiveSort = false;
            window.ResortPlugins(); window.openPluginCollapsibles.Clear();
        }
    }

    public bool ByState => window.sortKind == Sort.EnabledDisabled && window.categoryManager.CurrentGroupKind != Group.Available;
    public IEnumerable<LocalPlugin> Installed => window.pluginListInstalled;

    public IEnumerable<InstallerRow> Rows(bool grouped)
    {
        if (window.categoryManager.CurrentGroupKind != Group.Available) return InstalledRows();
        return window.GatherProxies().Select(x => new InstallerRow(x.LocalPlugin, x.RemoteManifest, x.LocalPlugin is null ? null : Update(x.LocalPlugin),
            x.LocalPlugin is { IsDev: true } ? RepoNames.Dev : Repo(x.LocalPlugin?.Manifest.InstalledFromUrl ?? x.RemoteManifest!.SourceRepo.PluginMasterUrl)));
    }

    // 卫月把筛选和绘制写在同一个方法里，拿不到筛选结果，所以照它的条件重写一遍
    private IEnumerable<InstallerRow> InstalledRows()
    {
        var (group, category) = (window.categoryManager.CurrentGroupKind, window.categoryManager.CurrentCategoryKind); var dev = group == Group.DevTools;
        foreach (var plugin in window.pluginListInstalled)
        {
            // 更新时旧的那份先被释放，这时问它能不能用会报错；先当作能用，列表里会写“处理中”
            var gone = plugin.disposed;
            if (window.IsManifestFiltered(plugin.Manifest) || !dev && !gone && window.IsInstalledPluginFiltered(plugin, false)) continue;
            var update = Update(plugin); var unsupported = !gone && window.IsInstalledPluginUnsupported(plugin);
            var wanted = dev ? plugin.IsDev : category switch
            {
                Category.IsTesting => Manager.HasTestingOptIn(plugin.Manifest),
                Category.UpdateablePlugins => update is not null,
                Category.EnabledPlugins => plugin.IsWantedByAnyProfile && !unsupported,
                Category.DisabledPlugins => !plugin.IsWantedByAnyProfile && !unsupported,
                Category.IncompatiblePlugins => unsupported,
                Category.FavoritePlugins => Service<DalamudConfiguration>.Get().FavoritePluginInternalName.Contains(plugin.Manifest.InternalName),
                _ => true,
            };
            if (wanted) yield return new(plugin, window.pluginListAvailable.FirstOrDefault(x => x.InternalName == plugin.Manifest.InternalName && x.RepoUrl == plugin.Manifest.RepoUrl), update, plugin.IsDev ? RepoNames.Dev : Repo(plugin.Manifest.InstalledFromUrl));
        }
    }

    private AvailablePluginUpdate? Update(LocalPlugin plugin) => window.pluginListUpdatable.FirstOrDefault(x => x.InstalledPlugin == plugin);
    // 从官方仓库装的插件只记“OFFICIAL”，和仓库列表里的网址对不上，会分成两组
    private static string Repo(string repo) => repo == SpecialPluginSource.MainRepo ? Compat.DefaultRepo : repo;
}

// 国际服没有按仓库分组的功能，分组、展开和收起都由我们自己记，也就没有原版的右键菜单可用
internal sealed class GlobalRepos : IInstallerRepos
{
    private readonly HashSet<string> folded = [];

    public bool Folded(string repo) => folded.Contains(repo);
    public void Fold(string repo, bool fold) { if (fold) folded.Add(repo); else folded.Remove(repo); }
    public bool HasMenu => false;
    public void OpenMenu(string repo) { }
    public void DrawMenu() { }
    public IEnumerable<IGrouping<string, InstallerRow>> Order(IEnumerable<IGrouping<string, InstallerRow>> groups)
        => groups.OrderBy(x => x.Key == RepoNames.Dev ? 0 : x.Key == Compat.DefaultRepo ? 1 : 2).ThenBy(x => RepoNames.Of(x.Key), StringComparer.OrdinalIgnoreCase);
}

internal sealed class GlobalActions(PluginInstallerWindow window) : IPluginActions
{
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();

    public bool Busy => window.AnyOperationInProgress;
    public bool Ready(RemotePluginManifest manifest) => Manager.ReposReady;
    public bool Seen(string name) => window.WasPluginSeen(name);
    public void MarkSeen(InstallerRow row) { Config.SeenPluginInternalName.Add(row.Manifest.InternalName); Config.QueueSave(); }

    public void DrawMenu(InstallerRow row)
    {
        if (row.Local is { } plugin) window.DrawInstalledPluginContextMenu(plugin, row.Remote, Config.PluginTestingOptIns?.FirstOrDefault(x => x.InternalName == plugin.InternalName));
        else window.DrawAvailablePluginContextMenu(row.Remote!);
    }

    public bool? Updated(LocalPlugin plugin) => window.updatedPlugins?.FirstOrDefault(x => x.AffectedPlugin.InternalName == plugin.InternalName) is { } result ? result.Status == PluginUpdateStatus.StatusKind.Success : null;
    public bool Outdated(RemotePluginManifest manifest) => window.IsAvailableManifestOutdated(manifest, Manager.UseTesting(manifest));
    public bool Incompatible(RemotePluginManifest manifest) => window.IsAvailableManifestIncompatible(manifest);
    // 国际服没有这个限制
    public string? InstalledElsewhere(RemotePluginManifest manifest) => null;
    public void Update(AvailablePluginUpdate update) => _ = window.UpdateSinglePlugin(update);
    public void DrawControls(LocalPlugin plugin, AvailablePluginUpdate? update) => window.DrawPluginControlButton(plugin, update);
    // 序号只用来收起原版列表里展开的那一项，新排版没有展开
    public void DrawDelete(LocalPlugin plugin) => window.DrawDeletePluginButton(plugin, -1);
    public bool OwnStartup(LocalDevPlugin plugin) => Service<ProfileManager>.Get().IsInDefaultProfile(plugin.EffectiveWorkingPluginId);
    public void DrawIssues(LocalDevPlugin plugin) => window.DrawDevPluginValidationIssues(plugin);
    public bool CanInstall(RemotePluginManifest manifest) => window.updateStatus != Status.InProgress && window.installStatus != Status.InProgress;
    public void Install(RemotePluginManifest manifest) => window.StartInstall(manifest, Manager.UseTesting(manifest));
    public bool AcceptsFeedback(RemotePluginManifest manifest) => manifest.AcceptsFeedback;
    public void DrawFeedback(RemotePluginManifest manifest) => window.DrawSendFeedbackButton(manifest, false, true);
}

internal sealed class GlobalTools(PluginInstallerWindow window) : IInstallerTools
{
    private static PluginManager Manager => Service<PluginManager>.Get();

    public void DrawUpdateAll() => window.DrawUpdatePluginsButton();
    public void Refresh() => Manager.ReloadAllReposAsync();
    public bool HasDevPlugins => window.hasDevPlugins;
    public void ScanDevPlugins() => Manager.ScanDevPluginsAsync();
    public void Close() => window.IsOpen = false;
}

// 卫月只记正在做哪一类操作，不记对哪个插件、做到第几个，这两样由这里推算
internal sealed class GlobalProgress(PluginInstallerWindow window) : IInstallerProgress
{
    private bool working;
    private string about = "", latest = "";
    private List<AvailablePluginUpdate> batch = [];

    private static PluginManager Manager => Service<PluginManager>.Get();
    private List<LocalPlugin> Installed => window.pluginListInstalled;

    public bool Stuck => !Manager.PluginsReady && DateTime.Now - window.timeLoaded > TimeSpan.FromSeconds(30);

    public InstallerWork? Current(string? target)
    {
        var loading = !Manager.PluginsReady || !Manager.ReposReady; var profiles = Service<ProfileManager>.Get().IsBusy;
        if (!loading && !profiles && !window.AnyOperationInProgress) { working = false; return null; }
        // 原版在画遮罩时顺便改这个值，别处还会读它，所以照旧更新
        if (loading) window.loadingIndicatorKind = Kind.Manager; else if (profiles) window.loadingIndicatorKind = Kind.ProfilesLoading;
        // 安装器里的操作都是对右侧正在看的插件做的
        if (!working) { working = true; about = target ?? ""; latest = T("请稍候……"); batch = window.loadingIndicatorKind == Kind.UpdatingAll ? Batch() : []; }
        return Describe(window.loadingIndicatorKind);
    }

    // “更新插件”按钮会更新的那些，条件与原版相同
    private List<AvailablePluginUpdate> Batch()
    {
        var all = Service<DalamudConfiguration>.Get().UpdateDisabledPluginsOnManualUpdate;
        return [.. window.pluginListUpdatable.Where(x => (all || x.InstalledPlugin.IsWantedByAnyProfile) && !x.InstalledPlugin.IsDev && !x.InstalledPlugin.Manifest.ScheduledForDeletion)];
    }

    private InstallerWork Describe(Kind kind)
    {
        // 两个插件交接的空档里留着上一个名字，文字和窗口高度才不会来回跳
        var moving = latest = Installed.FirstOrDefault(x => x.State is PluginState.Loading or PluginState.Unloading)?.Name ?? latest;
        var detail = about.Length > 0 ? about : moving;
        switch (kind)
        {
            case Kind.EnablingSingle: return new(T("正在启用插件"), detail, null);
            case Kind.DisablingSingle: return new(T("正在停用插件"), detail, null);
            case Kind.UpdatingSingle: return new(T("正在更新插件"), detail, null);
            case Kind.Installing: return new(T("正在安装插件"), detail, null);
            case Kind.UpdatingAll:
                // 卫月没有把进度传出来，按已经换成新版本的插件来数
                var done = batch.Count(update => Installed.Any(x => x.EffectiveWorkingPluginId == update.InstalledPlugin.EffectiveWorkingPluginId && x.EffectiveVersion == update.EffectiveVersion));
                return new(T("正在更新插件"), batch.Count == 1 ? batch[0].InstalledPlugin.Name : moving, batch.Count > 1 ? (done, batch.Count) : null);
            case Kind.ProfilesLoading: return new(T("正在应用插件合集"), moving, null);
            case Kind.Manager: return Loading.Describe(Manager, Installed, moving);
            default: return new(T("请稍候"), detail, null);
        }
    }
}
#endif
