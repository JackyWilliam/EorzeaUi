#if GLOBAL
using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Serilog;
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
    public IPluginActions Actions { get; } = new GlobalActions(window);
    public IInstallerTools Tools { get; } = new GlobalTools(window);
    public IInstallerProgress Progress { get; } = new GlobalProgress(window);
    public PluginImageCache Images => window.imageCache;
    public string? NewDalamud => window.staleDalamudNewVersion;

    public void Frame(Action content)
    {
        using var gate = window.listLock.EnterScope();
        content();
    }

    public bool Ready => Service<PluginManager>.Get() is { PluginsReady: true, ReposReady: true };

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

    public PageLook Look
    {
        get
        {
            var title = Name(Group, Category);
            if (Collections) return new(false, SearchBar.Hidden, title);
            if (Group == Group.Changelog) return new(false, SearchBar.Log, title);
            return Category == Category.IconTester ? new(false, SearchBar.Hidden, title) : new(true, SearchBar.Plugins, title);
        }
    }

    public IEnumerable<PageEntry> Shelf()
    {
        yield return Entry(Group.Available, Category.All, window.pluginListAvailable.Count);
        if (Group != Group.Available) yield break;
        foreach (var category in Usable(Group.Available).Where(x => x != Category.All)) yield return Entry(Group.Available, category, null);
    }

    public IEnumerable<PageEntry> Mine()
    {
        foreach (var category in Usable(Group.Installed).Where(x => x != Category.PluginProfiles))
        {
            int? count = category switch
            {
                Category.All => window.pluginListInstalled.Count,
                Category.UpdateablePlugins => window.pluginListUpdatable.Count,
                _ => null,
            };
            yield return Entry(Group.Installed, category, count);
        }
    }

    public IEnumerable<PageEntry> Manage()
    {
        yield return Entry(Group.Installed, Category.PluginProfiles, null);
        yield return Entry(Group.Changelog, Category.All, null);
        // 正在看更新日志时，再分成卫月的和插件的
        if (Group == Group.Changelog) foreach (var category in Usable(Group.Changelog).Where(x => x != Category.All)) yield return Entry(Group.Changelog, category, null);
        if (!window.hasDevPlugins) yield break;
        foreach (var category in Usable(Group.DevTools)) yield return Entry(Group.DevTools, category, null);
    }

    private PageEntry Entry(Group group, Category category, int? count)
        => new(group, category, Name(group, category), count, Group == group && Category == category, Core.IsCategoryHighlighted(category));

    // 更新插件时，后台线程会直接重排“所有插件”的分类，不管这边是不是正在画，所以先复制一份
    private IEnumerable<Category> Usable(Group group)
    {
        foreach (var category in Find(group).Categories.ToArray())
        {
            var condition = Info(category).Condition;
            if (condition == Condition.DoPluginTest && !Service<DalamudConfiguration>.Get().DoPluginTest) continue;
            if (condition == Condition.AnyHiddenPlugins && !window.hasHiddenPlugins) continue;
            yield return category;
        }
    }

    // 每组的第一类在卫月里都叫“全部”，单独列出来看不出是什么的全部，改用那一组的名字
    private string Name(Group group, Category category)
    {
        if (category == Category.All) return Find(group).Name;
        // 国际服只有少数几种语言翻译了“收藏”这一项
        return category == Category.FavoritePlugins ? T("收藏") : Info(category).Name;
    }

    private PluginCategoryManager.CategoryInfo Info(Category category) => Core.CategoryList.First(x => x.CategoryKind == category);

    private PluginCategoryManager.GroupInfo Find(Group kind) => Core.GroupList.First(x => x.GroupKind == kind);

    public void Go(Group group, Category category)
    {
        Core.CurrentGroupKind = group;
        Core.CurrentCategoryKind = category;
    }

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

    public IEnumerable<InstallerRow> Rows()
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

internal sealed class GlobalActions(PluginInstallerWindow window) : IPluginActions
{
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();

    public bool Busy => window.AnyOperationInProgress;
    public bool Ready => Manager.ReposReady;
    public bool UsesTesting(RemotePluginManifest manifest) => Manager.UseTesting(manifest);
    public bool Seen(string name) => window.WasPluginSeen(name);
    public void MarkSeen(InstallerRow row) { Config.SeenPluginInternalName.Add(row.Manifest.InternalName); Config.QueueSave(); }

    public void DrawMenu(InstallerRow row, bool open)
    {
        if (row.Local is { } plugin)
        {
            if (open) ImGui.OpenPopup("InstalledItemContextMenu");
            window.DrawInstalledPluginContextMenu(plugin, row.Remote, Config.PluginTestingOptIns?.FirstOrDefault(x => x.InternalName == plugin.InternalName));
            return;
        }
        if (open) ImGui.OpenPopup("ItemContextMenu");
        window.DrawAvailablePluginContextMenu(row.Remote!);
    }

    public bool? Updated(LocalPlugin plugin) => window.updatedPlugins?.FirstOrDefault(x => x.AffectedPlugin.InternalName == plugin.InternalName) is { } result ? result.Status == PluginUpdateStatus.StatusKind.Success : null;
    public bool Outdated(RemotePluginManifest manifest) => window.IsAvailableManifestOutdated(manifest, Manager.UseTesting(manifest));
    public bool Incompatible(RemotePluginManifest manifest) => window.IsAvailableManifestIncompatible(manifest);
    public void Update(AvailablePluginUpdate update) => _ = window.UpdateSinglePlugin(update);

    public Vector2 ToggleSize => new(MathF.Ceiling(ImGui.GetFrameHeight() * 1.55f), ImGui.GetFrameHeight());

    // 卫月把开关、打开、设置和合集画在同一个方法里，开关排第一个。启停牵涉合集、更新和报错，照抄一份容易走样，
    // 所以仍调用它，只露出开关那一块：露不出来的按钮 ImGui 不会登记，既看不见也点不到。
    public void DrawToggle(LocalPlugin plugin, AvailablePluginUpdate? update, Vector2 at)
    {
        ImGui.PushClipRect(at, at + ToggleSize, true);
        ImGui.SetCursorScreenPos(at);
        window.DrawPluginControlButton(plugin, update);
        ImGui.PopClipRect();
    }

    public Vector2 DeleteSize
    {
        get
        {
            using var font = ImRaii.PushFont(UiBuilder.IconFont);
            return ImGui.CalcTextSize(FontAwesomeIcon.TrashAlt.ToIconString()) + ImGui.GetStyle().FramePadding * 2;
        }
    }

    // 卫月的垃圾桶以“接在上一个按钮右边”开头，先放一个没有宽度的占位，才能画在指定的地方
    public void DrawDelete(LocalPlugin plugin, Vector2 at)
    {
        ImGui.SetCursorScreenPos(at - new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
        ImGui.Dummy(new(0, ImGui.GetFrameHeight()));
        // 序号只用来收起原版列表里展开的那一项，新排版没有展开
        window.DrawDeletePluginButton(plugin, -1);
    }

    public bool CanDelete(LocalPlugin plugin) => plugin.State != PluginState.Loaded;

    public Action? Main(LocalPlugin plugin) => plugin is { IsLoaded: true, DalamudInterface.LocalUiBuilder: { HasMainUi: true } ui } ? () => Try(plugin, ui.OpenMain) : null;

    public Action? Settings(LocalPlugin plugin) => plugin is { IsLoaded: true, DalamudInterface.LocalUiBuilder: { HasConfigUi: true } ui } ? () => Try(plugin, ui.OpenConfig) : null;

    // 选合集的弹出框由 DrawToggle 里的卫月代码画，这里只管打开
    public Action? Collections(LocalPlugin plugin) => Config.ProfilesEnabled && plugin.Manifest.SupportsProfiles ? () => ImGui.OpenPopup("###pluginProfileChooser" + plugin.Manifest.InternalName) : null;

    // 插件自己的窗口打不开是它的问题，记下来就好，不能连累安装器
    private static void Try(LocalPlugin plugin, Action open)
    {
        try { open(); }
        catch (Exception exception) { Log.Error(exception, "{Plugin} could not open its window", plugin.Name); }
    }

    public bool OwnStartup(LocalDevPlugin plugin) => Service<ProfileManager>.Get().IsInDefaultProfile(plugin.EffectiveWorkingPluginId);
    public void DrawIssues(LocalDevPlugin plugin) => window.DrawDevPluginValidationIssues(plugin);
    public bool CanInstall => window.updateStatus != Status.InProgress && window.installStatus != Status.InProgress;
    public void Install(RemotePluginManifest manifest) => window.StartInstall(manifest, Manager.UseTesting(manifest));
    public void DrawFeedback(RemotePluginManifest manifest) { if (manifest.AcceptsFeedback) window.DrawSendFeedbackButton(manifest, false, true); }
}

internal sealed class GlobalTools(PluginInstallerWindow window) : IInstallerTools
{
    private static PluginManager Manager => Service<PluginManager>.Get();

    // 安全模式下不能更新，列表上方已经写明，不用再摆一个点不动的按钮
    public bool OffersUpdateAll => !Manager.SafeMode && (window.pluginListUpdatable.Count > 0 || window.updateStatus != Status.Idle);
    public void DrawUpdateAll() => window.DrawUpdatePluginsButton();
    public bool Refreshing => !Manager.ReposReady;
    public void Refresh() => Manager.ReloadAllReposAsync();
    public void ScanDevPlugins() => Manager.ScanDevPluginsAsync();
    public IReadOnlyList<string> FailedRepos => [.. Manager.Repos.Where(x => x.State == PluginRepositoryState.Fail).Select(x => x.PluginMasterUrl)];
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
