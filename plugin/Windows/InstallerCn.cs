#if !GLOBAL
using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Internal.Windows.PluginInstaller.Backend;
using Dalamud.Interface.Internal.Windows.PluginInstaller.Backend.Models;
using Dalamud.Interface.Internal.Windows.PluginInstaller.Backend.Services;
using Dalamud.Interface.Internal.Windows.PluginInstaller.Design;
using Dalamud.Interface.Internal.Windows.PluginInstaller.Views;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;

namespace EorzeaUi.Windows;

// 国服卫月 26-12-29-02 起的安装器（版本号仍写 15.0.5.0）。数据和操作按用途分在 PluginInstallerBackend 的几个服务里，窗口类只管画；这里跳过它的画面，直接用后端。
// 和国际服不同，它不在画面和插件列表之间互相占锁：后端只在每次调用的一瞬间占自己的锁，列表变动的通知也都在放开锁以后才发。
internal sealed class CnInstaller : IInstaller
{
    private readonly PluginInstallerWindow window;
    private readonly CnSnapshot snapshot;

    public CnInstaller(PluginInstallerWindow window)
    {
        this.window = window; snapshot = new(window);
        Pages = new CnPages(window, snapshot); List = new CnList(window, snapshot); Repos = new CnRepos(window, snapshot);
        Actions = new CnActions(window, snapshot); Tools = new CnTools(window, snapshot); Progress = new CnProgress(window);
    }

    public IInstallerPages Pages { get; }
    public IInstallerList List { get; }
    public IInstallerRepos Repos { get; }
    public IPluginActions Actions { get; }
    public IInstallerTools Tools { get; }
    public IInstallerProgress Progress { get; }
    public PluginImageCache Images => window.imageCache;
    // 原版把详情收在侧面，窗口可以很窄；三栏并排放不下，用它改版以前的大小
    public Vector2? Least => new(830, 570);
    public string? NewDalamud => window.backend.Changelogs.StaleDalamudNewVersion;

    // 原版在自己的 Draw 里顺手做的几件记账，跳过它的画面以后要照做
    public void Frame(Action content)
    {
        if (window.disposed) return;
        window.imageCache.ProcessPendingDisposals();
        snapshot.Renew();
        window.UpdateHighlightedCategories(snapshot.Result.HighlightedCategories);
        window.UpdateFailedRepos(snapshot.Result.Repos);
        window.RefreshOperationsIfDirty();
        if (window.backend.Repos.ReposReady) window.retryingRepoURLs.Clear();
        // 合集、仓库和更新日志几页沿用原版的内容，它们的颜色由这里按当前样式算好
        InstallerTheme.Refresh(window.configuration.PluginInstallerCompact);
        // 它的强调色是蓝的。游戏里主按钮和普通按钮同一种样子，强调用橙褐色的字，打开的开关是橙色
        (InstallerTheme.AccentFill, InstallerTheme.OnAccent) = (ImGui.GetStyle().Colors[(int)ImGuiCol.Button], Vector4.One);
        (InstallerTheme.AccentText, InstallerTheme.ToggleOn) = (ImGuiColors.DalamudOrange, GameArt.SwitchOn);
        // 原版打开详情时会把窗口拉宽，关上再收窄，还会记住列表那一栏的宽度。三栏的宽度不变，不需要它动。
        window.hasInitializedWidth = false;
        content();
    }

    public bool DrawLoading()
    {
        var backend = window.backend; var ready = backend.IsReady && backend.Repos.HasLoadedRepos;
        if (!ready) ImGui.TextColored(ImGuiColors.DalamudGrey, T("正在加载插件……"));
        foreach (var repo in window.failedRepos)
        {
            using var id = ImRaii.PushId(repo.RepoURL);
            var again = window.retryingRepoURLs.Contains(repo.RepoURL);
            using (ImRaii.Disabled(!backend.Repos.ReposReady || backend.Operations.HasActiveOperations))
                if (ImGui.SmallButton(again ? T("重试中……") : T("重试"))) { window.retryingRepoURLs.Add(repo.RepoURL); backend.Repos.RefreshSingleRepo(repo.RepoURL); }
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.ErrorForeground, F($"下载失败（{repo.RepoURL}）"));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(repo.LastSuccessUTC is { } last ? F($"正在使用上次的结果，最后一次成功是 {last.ToLocalTime():yyyy-MM-dd HH:mm}") : T("这个仓库还没有成功加载过"));
            ImGui.SameLine();
            if (ImGui.SmallButton(T("查看日志"))) Service<DalamudInterface>.Get().OpenLogWindow();
        }
        return ready;
    }

    public void DrawPopups() => window.modalsView.Draw();
}

// 这一帧的列表。后端每次给出的是一份不会再变的快照，这里负责去取，并能由快照里的一行找回对应的插件。
internal sealed class CnSnapshot(PluginInstallerWindow window)
{
    private PluginListQuery asked;
    private PluginListResult? result;
    private PluginCatalog catalog = PluginCatalog.Empty;
    private Dictionary<string, PluginRow> rows = [];

    // 后端只记得上一次问的结果，换一种问法就要重排整个列表，所以每帧始终用同一种问法
    public bool Grouped { get; set; } = window.configuration.UseSoilPluginManager;

    // 画到一半换了分类或搜索内容时，后面几处要按换过的来
    public PluginListResult Result
    {
        get
        {
            if (result is null || Ask() != asked) Renew();
            return result!;
        }
    }

    public PluginCatalog Catalog => catalog;

    public void Renew()
    {
        asked = Ask();
        var latest = window.backend.Catalog.QueryPlugins(in asked);
        if (ReferenceEquals(latest, result)) return;
        result = latest; catalog = window.backend.runtime.catalog;
        rows = latest.Rows.DistinctBy(row => row.PluginKey).ToDictionary(row => row.PluginKey);
    }

    private PluginListQuery Ask() => new(window.currentGroupKind, window.currentCategoryKind, window.searchText, window.sortKind, window.showInstalledPlugins, window.showUnsupportedPlugins, Grouped);

    public static string Key(LocalPlugin plugin) => PluginOperationKeys.GetInstalledPluginKey(plugin.EffectiveWorkingPluginId);
    public static string Key(RemotePluginManifest manifest) => PluginOperationKeys.GetRemotePluginKey(manifest.SourceRepo.PluginMasterUrl, manifest.InternalName);
    // 插件刚被删掉或换了一份时会找不到，下一帧列表里也就没有它了
    public PluginRow? Row(string key) => rows.GetValueOrDefault(key);
}

internal sealed class CnPages(PluginInstallerWindow window, CnSnapshot snapshot) : IInstallerPages
{
    private PluginListResult Result => snapshot.Result;

    public Group Group => window.currentGroupKind;
    public Category Category => window.currentCategoryKind;
    public bool Valid => window.backend.Catalog.IsSelectionValid(Group, Category);

    // 合集和仓库两页自己带了搜索框
    public PageLook Look => Group == Group.Management ? new(false, Category == Category.PluginChangelogs ? SearchBar.Log : SearchBar.Hidden) : new(Category != Category.IconTester, SearchBar.Plugins);

    public IEnumerable<PageGroup> Groups()
    {
        foreach (var group in window.backend.Catalog.GetGroups())
        {
            // 没开“开发者模式”时，卫月不让进这一组，本机插件改放在“已安装”里
            if (group.GroupKind == Group.DevTools && window.configuration.DevMode != true) continue;
            var count = group.GroupKind is Group.Installed or Group.Available ? Count(group.GroupKind, Category.All) : 0;
            yield return new(group.GroupKind, group.Name, group.GroupKind == Group, count, group.GroupKind == Group.Installed ? Result.UpdatableCount : 0);
        }
    }

    public IEnumerable<PageCategory> Categories(Group kind)
    {
        foreach (var category in window.backend.Catalog.GetGroups().First(x => x.GroupKind == kind).Categories)
        {
            if (!Shown(kind, category)) continue;
            // 更新日志这一页在分类表里只叫“插件”，放在“管理”下面看不出是什么，用原版侧栏里的名字
            var name = category == Category.PluginChangelogs ? window.sidebarView.GetTitle(kind, category)! : window.backend.Catalog.GetCategories().First(x => x.CategoryKind == category).Name;
            yield return new(category, name, Category == category, category == Category.UpdateablePlugins ? Result.UpdatableCount : 0, window.highlightedCategories.Contains(category));
        }
    }

    private int Count(Group group, Category category) => SidebarView.GetCount(Result, group, category) ?? 0;

    private bool Shown(Group group, Category category) => category switch
    {
        Category.IsTesting or Category.AvailableForTesting => window.configuration.DoPluginTest,
        Category.Hidden => Result.HasHiddenPlugins,
        // 正在看的这一类清空以后先留着，等换到别处再收起来
        Category.IncompatiblePlugins => category == Category || Count(group, category) > 0,
        _ => true,
    };

    public void Go(Group group) => window.Navigate(group, window.backend.Catalog.GetDefaultCategory(group));
    public void Go(Category category) => window.Navigate(Group, category);

    // 换页、搜索、换排序和筛选时，原版都用这个标记让列表回到顶上；命令和标题菜单打开某一页时也一样
    public bool TakeChange()
    {
        var changed = window.listView.restoreScrollPending;
        window.listView.restoreScrollPending = false;
        return changed;
    }

    public void DrawPage()
    {
        switch (Category)
        {
            case Category.IconTester: window.DrawImageTester(); break;
            case Category.PluginProfiles: window.profileManagerWidget.Draw(); break;
            case Category.Repositories: window.repoManagerView.Draw(); break;
            default: window.DrawChangelogList(false, true); break;
        }
    }
}

internal sealed class CnList(PluginInstallerWindow window, CnSnapshot snapshot) : IInstallerList
{
    private PluginListResult? mapped;
    private List<InstallerRow> rows = [];

    public string Search { get => window.searchText; set { window.searchText = value; window.listView.ResetScroll(); } }
    public void ClearSearch() => window.ClearSearch();
    public bool Filtered => window.HasActivePluginFilters();

    public void DrawFilter()
    {
        // 已安装的列表里没有“不含已安装”，本机插件一律全列出来，这时勾着但不能改，与原版相同
        var dev = window.IsInstalledDevPluginsCategory(); var fixedInstalled = dev || window.currentGroupKind == Group.Installed;
        bool installed = fixedInstalled || window.showInstalledPlugins, unsupported = dev || window.showUnsupportedPlugins, changed = false;
        using (ImRaii.Disabled(fixedInstalled)) if (ImGui.Checkbox(T("包含已安装插件"), ref installed)) { window.showInstalledPlugins = installed; changed = true; }
        using (ImRaii.Disabled(dev)) if (ImGui.Checkbox(T("包含不兼容插件"), ref unsupported)) { window.showUnsupportedPlugins = unsupported; changed = true; }
        ImGui.Separator();
        using (ImRaii.Disabled(!Filtered)) if (ImGui.Button(T("重置筛选"))) { (window.showInstalledPlugins, window.showUnsupportedPlugins) = (true, false); changed = true; }
        if (changed) window.listView.ResetScroll();
    }

    public void DrawSort(float width)
    {
        ImGui.SetNextItemWidth(width);
        using var combo = ImRaii.Combo("###sort", PluginInstallerWindow.SortOptions.First(x => x.Kind == window.sortKind).Label);
        if (!combo) return;
        foreach (var (name, kind) in PluginInstallerWindow.SortOptions)
            if (ImGui.Selectable(name, window.sortKind == kind) && window.sortKind != kind) { window.sortKind = kind; window.listView.ResetScroll(); }
    }

    public bool ByState => window.sortKind == PluginSortKind.EnabledDisabled && window.currentGroupKind != Group.Available;
    public IEnumerable<LocalPlugin> Installed => snapshot.Catalog.Installed;

    public IEnumerable<InstallerRow> Rows(bool grouped)
    {
        snapshot.Grouped = grouped;
        var result = snapshot.Result;
        if (!ReferenceEquals(result, mapped)) { mapped = result; rows = [.. result.Rows.Select(Row).OfType<InstallerRow>()]; }
        return rows;
    }

    // 后端给的是抄下来的文字和状态，右侧详情还要用插件本身，所以按编号找回来；找不到的说明刚被删掉
    private InstallerRow? Row(PluginRow row)
    {
        var catalog = snapshot.Catalog; var repo = CnRepos.Ours(row.RepoURL);
        if (!row.IsInstalled) return catalog.AvailableByKey.TryGetValue(row.PluginKey, out var remote) ? new(null, remote, null, repo) : null;
        return catalog.InstalledByKey.TryGetValue(row.PluginKey, out var local) ? new(local, catalog.FindAvailableManifest(local), catalog.UpdatesByPlugin.GetValueOrDefault(local), repo) : null;
    }
}

// 分组的展开收起、顺序和右键菜单都是原版列表里的，继续用它记的
internal sealed class CnRepos(PluginInstallerWindow window, CnSnapshot snapshot) : IInstallerRepos
{
    // 本机插件没有来源仓库，原版用一个中文名字占位
    public static string Ours(string repo) => repo == PluginCatalog.DEV_PLUGIN_REPO_KEY ? RepoNames.Dev : repo;
    private static string Theirs(string repo) => repo == RepoNames.Dev ? PluginCatalog.DEV_PLUGIN_REPO_KEY : repo;

    public bool Folded(string repo) => window.listView.collapsedRepoGroups.Contains(Theirs(repo));
    public void Fold(string repo, bool folded) { if (Folded(repo) != folded) window.listView.ToggleGroup(Theirs(repo)); }
    public bool HasMenu => true;
    public void OpenMenu(string repo) => window.listView.RequestRepoMenu(Theirs(repo));
    public void DrawMenu() => window.listView.DrawRepoContextMenuPopup(snapshot.Result.RepoGroups, snapshot.Result.Repos, snapshot.Result.SafeMode, window.openRepositories);

    // 后端已经按置顶、置底排好了
    public IEnumerable<IGrouping<string, InstallerRow>> Order(IEnumerable<IGrouping<string, InstallerRow>> groups)
    {
        var order = (snapshot.Result.RepoGroups ?? []).Select((group, index) => (Ours(group.RepoURL), index)).ToDictionary(x => x.Item1, x => x.index);
        return groups.OrderBy(group => order.GetValueOrDefault(group.Key, int.MaxValue));
    }
}

// 按钮的位置和图标照原版改版以前的样子画，点下去交给后端
internal sealed class CnActions(PluginInstallerWindow window, CnSnapshot snapshot) : IPluginActions
{
    private static float Scale => ImGuiHelpers.GlobalScale;
    private PluginOperationService Operations => window.backend.Operations;
    private PluginHostService Host => window.backend.Host;
    private ProfilePresetService Profiles => window.backend.Profiles;

    private void Do(CommandResult result) => window.pluginActions.Report(result);

    public bool Busy => Operations.HasActiveOperations;
    public bool Ready(RemotePluginManifest manifest) => !snapshot.Catalog.IsRepoRefreshing(manifest.SourceRepo.PluginMasterUrl);
    public bool Seen(string name) => window.configuration.SeenPluginInternalName.Contains(name);
    public void MarkSeen(InstallerRow row) => window.backend.Preferences.SetSeen(row.Local is { } plugin ? CnSnapshot.Key(plugin) : CnSnapshot.Key(row.Remote!));

    public void DrawMenu(InstallerRow row)
    {
        using var menu = ImRaii.ContextPopupItem("##menu");
        if (menu) if (snapshot.Row(row.Local is { } plugin ? CnSnapshot.Key(plugin) : CnSnapshot.Key(row.Remote!)) is { } item) window.pluginActions.DrawMenuItems(item, window.busyLockKeys.Contains(item.LockKey));
    }

    public bool? Updated(LocalPlugin plugin) => snapshot.Row(CnSnapshot.Key(plugin))?.RecentUpdate switch { RecentUpdateOutcome.Succeeded => true, RecentUpdateOutcome.Failed => false, _ => null };
    public bool Outdated(RemotePluginManifest manifest) => PluginCapabilities.IsAvailableManifestOutdated(manifest, Testing(manifest));
    public bool Incompatible(RemotePluginManifest manifest) => PluginCapabilities.IsAvailableManifestIncompatible(manifest);
    public string? InstalledElsewhere(RemotePluginManifest manifest) => snapshot.Row(CnSnapshot.Key(manifest))?.InstalledFromOtherRepoName;
    private static bool Testing(RemotePluginManifest manifest) => PluginCapabilities.GetDefaultUseTesting(manifest, Service<PluginManager>.Get());

    public void Update(AvailablePluginUpdate update) => Do(Operations.SubmitUpdate(CnSnapshot.Key(update.InstalledPlugin)));
    public bool CanInstall(RemotePluginManifest manifest) => !Busy && snapshot.Row(CnSnapshot.Key(manifest)) is { CanInstall: true };
    public void Install(RemotePluginManifest manifest) => Do(Operations.SubmitInstall(manifest.SourceRepo.PluginMasterUrl, manifest.InternalName, Testing(manifest)));

    public void DrawControls(LocalPlugin plugin, AvailablePluginUpdate? update)
    {
        if (snapshot.Row(CnSnapshot.Key(plugin)) is not { } row) return;
        DrawToggle(row);
        ImGui.SameLine(); ImGuiHelpers.ScaledDummy(15, 0);
        if (row.IsLoaded)
        {
            if (row.HasMainUI) { ImGui.SameLine(); if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ArrowUpRightFromSquare, T("打开"))) Host.OpenMainUI(row.PluginKey); ImGui.SameLine(); ImGuiHelpers.ScaledDummy(5, 0); }
            if (row.HasConfigUI) { ImGui.SameLine(); if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Cog, T("设置"))) Host.OpenConfigUI(row.PluginKey); ImGui.SameLine(); ImGuiHelpers.ScaledDummy(5, 0); }
        }
        if (window.configuration.ProfilesEnabled) DrawCollections(row, plugin.Manifest.SupportsProfiles);
    }

    private void DrawToggle(PluginRow row)
    {
        var on = row.IsToggleChecked;
        if (row.CanToggle && !Busy) { if (ImGuiComponents.ToggleButton(row.InternalName, ref on)) Do(Operations.SubmitSetEnabled(row.PluginKey, on)); return; }
        ImGuiComponents.DisabledToggleButton(row.InternalName, on);
        // 为什么不能开关，后端已经写好了原因
        if (ImGui.IsItemHovered() && (row.ToggleDisabledReason ?? row.WarningText) is { } reason) ImGui.SetTooltip(reason);
    }

    private void DrawCollections(PluginRow row, bool supported)
    {
        ImGui.SameLine();
        using (ImRaii.Disabled(!supported)) if (ImGuiComponents.IconButton(FontAwesomeIcon.Toolbox)) ImGui.OpenPopup("##collections");
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(supported ? T("为此插件选择合集") : T("此插件不支持合集"));
        using var popup = ImRaii.Popup("##collections");
        if (!popup || window.backend.Catalog.GetPluginDetail(row.PluginKey) is not { } detail) return;
        foreach (var collection in detail.Profiles)
        {
            using var id = ImRaii.PushId(collection.ProfileGUID.ToString());
            var inside = collection.IsPluginEnabledInProfile;
            if (ImGui.Checkbox(collection.ProfileName, ref inside)) Do(Profiles.TogglePluginMembership(row.PluginKey, collection.ProfileGUID, inside));
        }
        if (detail.Profiles.Count == 0) { ImGui.TextColored(ImGuiColors.DalamudGrey, T("没有合集，请在“插件合集”中添加")); return; }
        ImGui.Separator();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Times, T("从所有合集中移除"))) Do(Profiles.RemovePluginFromAllProfiles(row.PluginKey));
    }

    public void DrawDelete(LocalPlugin plugin)
    {
        ImGui.SameLine();
        if (snapshot.Row(CnSnapshot.Key(plugin)) is not { } row) return;
        if (!row.CanDelete || Busy) ImGuiComponents.DisabledButton(FontAwesomeIcon.TrashAlt); else if (ImGuiComponents.IconButton(FontAwesomeIcon.TrashAlt)) Do(Operations.SubmitUninstall(row.PluginKey));
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        ImGui.SetTooltip(row switch
        {
            { CanDelete: false } => T("请先禁用此插件再删除"),
            { IsDev: true } => T("移除本机的开发版"),
            { ScheduledForDeletion: true } => T("取消计划删除"),
            { RuntimeState: PluginState.Unloaded or PluginState.DependencyResolutionFailed } => T("删除插件"),
            _ => T("下次重启时删除"),
        });
    }

    // 新的国服卫月里，本机插件启动时要不要加载不再受合集影响，开发警告也不在安装器里显示了
    public bool OwnStartup(LocalDevPlugin plugin) => true;
    public void DrawIssues(LocalDevPlugin plugin) { }

    // 国服卫月去掉了发送反馈
    public bool AcceptsFeedback(RemotePluginManifest manifest) => false;
    public void DrawFeedback(RemotePluginManifest manifest) { }
}

internal sealed class CnTools(PluginInstallerWindow window, CnSnapshot snapshot) : IInstallerTools
{
    private PluginInstallerBackend Backend => window.backend;

    public void DrawUpdateAll()
    {
        // 没有可更新的插件时，后端会先去各个仓库查一遍
        var ready = Backend.IsReady && Backend.Repos.ReposReady; var checking = Backend.Operations.IsCheckingUpdatesAll;
        var caption = Backend.SafeMode ? T("安全模式下无法更新") : checking ? T("正在检查更新") : ready ? T("更新插件") : T("等待刷新后更新");
        using (ImRaii.Disabled(Backend.SafeMode || checking || !ready || Backend.Operations.HasActiveOperations))
            if (ImGui.Button(caption)) window.pluginActions.Report(Backend.Operations.SubmitUpdateAll(window.configuration.UpdateDisabledPluginsOnManualUpdate));
    }

    public void Refresh() => Backend.Repos.RefreshAllRepos();
    public bool HasDevPlugins => snapshot.Result.HasDevPlugins;
    public void ScanDevPlugins() => Backend.Host.ScanDevPlugins(true);
    public void Close() => window.IsOpen = false;
}

// 每次安装、更新、启停在后端都有一条记录，写着对哪个插件、做到哪一步
internal sealed class CnProgress(PluginInstallerWindow window) : IInstallerProgress
{
    private string latest = "";
    private (Guid Id, int Total) batch;

    private static PluginManager Manager => Service<PluginManager>.Get();
    private PluginInstallerBackend Backend => window.backend;

    public bool Stuck => !Backend.IsReady && DateTime.Now - window.timeLoaded > TimeSpan.FromSeconds(30);

    public InstallerWork? Current(string? target)
    {
        if (!Backend.IsReady || !Backend.Repos.HasLoadedRepos) return Loading.Describe(Manager, Backend.runtime.catalog.Installed, Moving());
        var all = window.cachedOperations;
        // 排着队的也算进行中，但正在处理的那个才是要写出来的
        if ((all.FirstOrDefault(x => Active(x) && x.Stage != PluginOperationStage.Queued) ?? all.FirstOrDefault(Active)) is { } now) return Describe(now, all);
        return Backend.Profiles.IsBusy ? new(T("正在应用插件合集"), Moving(), null) : null;
    }

    private static bool Active(PluginOperationSnapshot operation) => OperationBarView.IsActiveStage(operation.Stage);

    // 两个插件交接的空档里留着上一个名字，文字和窗口高度才不会来回跳
    private string Moving() => latest = Backend.runtime.catalog.Installed.FirstOrDefault(x => x.State is PluginState.Loading or PluginState.Unloading)?.Name ?? latest;

    private InstallerWork Describe(PluginOperationSnapshot now, IReadOnlyList<PluginOperationSnapshot> all)
    {
        var title = now.Kind switch
        {
            PluginOperationKind.Install => T("正在安装插件"), PluginOperationKind.Update => T("正在更新插件"), PluginOperationKind.Enable => T("正在启用插件"),
            PluginOperationKind.Disable => T("正在停用插件"), PluginOperationKind.Uninstall => T("正在删除插件"), _ => T("请稍候"),
        };
        if (now.BatchId is not { } id) return new(title, now.DisplayName, null);
        // 整批一开始就都登记好了；做完的只保留最近几十条，所以记住最多时有几个，用它减去还没做完的
        var members = all.Where(x => x.BatchId == id).ToList();
        batch = (id, Math.Max(batch.Id == id ? batch.Total : 0, members.Count));
        return new(title, now.DisplayName, batch.Total > 1 ? (batch.Total - members.Count(Active), batch.Total) : null);
    }
}
#endif
