using System.Globalization;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Internal.Windows.Settings;
using Dalamud.Interface.Style;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Filter = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.InstalledPluginListFilter;
using Sort = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.PluginSortKind;

namespace EorzeaUi.Windows;

// 国服卫月和国际服卫月内部不一样的地方全部收在这里，其他文件不分版本。
// 同一份源码按两边各编译一次（GLOBAL 是国际服），由编译器逐个核对用到的内部成员；运行时由 loader 选对应的那份。
internal static class Compat
{
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();

#if GLOBAL
    // 国际服的插件列表在后台变动时就地更新，轮到绘制时已经是新的
    public static bool Refresh(PluginInstallerWindow window) => true;
    public static bool CatalogReady(PluginInstallerWindow window) => Manager.ReposReady;
    public static bool ReposLoaded => Manager.ReposReady;

    public static AvailablePluginUpdate? Update(PluginInstallerWindow window, LocalPlugin plugin) => window.pluginListUpdatable.FirstOrDefault(x => x.InstalledPlugin == plugin);

    // 国际服把筛选和绘制写在同一个方法里，拿不到筛选结果，所以照它的条件重写一遍
    public static IEnumerable<(LocalPlugin Plugin, RemotePluginManifest? Remote, AvailablePluginUpdate? Update, string RepoUrl)> Installed(PluginInstallerWindow window, Filter filter)
    {
        foreach (var plugin in window.pluginListInstalled)
        {
            // 更新时旧的那份先被释放，国际服这时问它能不能用会报错；先当作能用，列表里会写“处理中”
            var gone = plugin.disposed;
            if (window.IsManifestFiltered(plugin.Manifest) || filter != Filter.Dev && !gone && window.IsInstalledPluginFiltered(plugin, false)) continue;
            var update = Update(window, plugin); var unsupported = !gone && window.IsInstalledPluginUnsupported(plugin);
            var wanted = filter switch
            {
                Filter.None => true,
                Filter.Testing => Manager.HasTestingOptIn(plugin.Manifest),
                Filter.Updateable => update is not null,
                Filter.Dev => plugin.IsDev,
                Filter.Enabled => plugin.IsWantedByAnyProfile && !unsupported,
                Filter.Disabled => !plugin.IsWantedByAnyProfile && !unsupported,
                Filter.Incompatible => unsupported,
                Filter.Favorite => Config.FavoritePluginInternalName.Contains(plugin.Manifest.InternalName),
                _ => throw new ArgumentOutOfRangeException(nameof(filter), filter, null),
            };
            if (wanted) yield return (plugin, window.pluginListAvailable.FirstOrDefault(x => x.InternalName == plugin.Manifest.InternalName && x.RepoUrl == plugin.Manifest.RepoUrl), update, plugin.IsDev ? InstallerView.DevRepo : plugin.Manifest.InstalledFromUrl);
        }
    }

    // 国际服默认会跟着搜索切换排序：搜索时按匹配度，清空后按名称；用户自己选过排序就不再跟着变
    public static void SearchChanged(PluginInstallerWindow window)
    {
        if (window.adaptiveSort)
        {
            var searching = !string.IsNullOrWhiteSpace(window.searchText);
            window.sortKind = searching ? Sort.SearchScore : Sort.Alphabetical;
            window.filterText = searching ? PluginInstallerWindow.Locs.SortBy_SearchScore : PluginInstallerWindow.Locs.SortBy_Alphabetical;
        }
        if (window.adaptiveSort || window.sortKind == Sort.SearchScore) window.ResortPlugins();
        window.UpdateCategoriesOnSearchChange(null);
    }

    public static void SortSelector(PluginInstallerWindow window, float width)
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

    // 国际服没有按仓库分组的功能，分组、展开和收起都由我们自己记，也就没有原版的右键菜单可用
    private static readonly HashSet<string> folded = [];
    public static bool? DalamudGrouping { get => null; set { } }
    public static HashSet<string> Collapsed(PluginInstallerWindow window) => folded;
    public static bool HasRepoMenu => false;
    public static void RepoMenu(PluginInstallerWindow window, string repo) { }
    public static string DefaultRepo => PluginRepository.MainRepoUrl;
    // 从官方仓库装的插件，国际服只记“OFFICIAL”，和仓库列表里的网址对不上，会分成两组
    public static string Repo(string repo) => repo == SpecialPluginSource.MainRepo ? DefaultRepo : repo;
    public static IEnumerable<IGrouping<string, T>> SortRepos<T>(IEnumerable<IGrouping<string, T>> groups)
        => groups.OrderBy(x => x.Key == InstallerView.DevRepo ? 0 : x.Key == DefaultRepo ? 1 : 2).ThenBy(x => InstallerView.RepoName(x.Key), StringComparer.OrdinalIgnoreCase);

    // 国际服只有少数几种语言翻译了“收藏”这一项
    public static string CategoryName(PluginCategoryManager.CategoryKind kind, string name) => kind == PluginCategoryManager.CategoryKind.FavoritePlugins ? T("收藏") : name;
    public static bool Seen(PluginInstallerWindow window, string name) => window.WasPluginSeen(name);
    public static bool Incompatible(PluginInstallerWindow window, RemotePluginManifest manifest) => window.IsAvailableManifestIncompatible(manifest);
    public static bool Outdated(PluginInstallerWindow window, RemotePluginManifest manifest) => window.IsAvailableManifestOutdated(manifest, Manager.UseTesting(manifest));
    // 序号只用来收起原版列表里展开的那一项，新排版没有展开
    public static void DeleteButton(PluginInstallerWindow window, LocalPlugin plugin) => window.DrawDeletePluginButton(plugin, -1);
    public static void Issues(PluginInstallerWindow window, LocalDevPlugin plugin) => window.DrawDevPluginValidationIssues(plugin);

    // 官方仓库的图标统一放在卫月的服务器上，第三方插件的才按清单里的网址取
    private static bool ThirdParty(LocalPlugin? plugin, IPluginManifest manifest) => plugin?.IsThirdParty ?? manifest is RemotePluginManifest { SourceRepo.IsThirdParty: true };
    public static IDalamudTextureWrap? Icon(PluginImageCache cache, LocalPlugin? plugin, IPluginManifest manifest) => cache.TryGetIcon(plugin, manifest, ThirdParty(plugin, manifest), out var icon, out _) ? icon : null;
    public static IDalamudTextureWrap?[] Images(PluginImageCache cache, LocalPlugin? plugin, IPluginManifest manifest) => cache.TryGetImages(plugin, manifest, ThirdParty(plugin, manifest), out var images) ? images : [];

    public static WindowHost Host(WindowSystem system, IWindow window) => system.windowHosts.First(x => x.Window == window);

    // 国际服不记语言代号，只留下对应的区域信息。用卫月自己的换算反查，免得区域的缩写和它的代号对不上（繁体叫 tw，挪威语叫 no）
    public static string? Language(Localization own) => own.DalamudLanguageCultureInfo is not { } now ? null
        : Localization.ApplicableLangCodes.FirstOrDefault(code => Localization.GetCultureInfoFromLangCode(code).Equals(now)) ?? "en";

    // 国际服的样式没有复制方法，存成分享码再读回来，就是一份互不影响的副本
    public static StyleModel Copy(StyleModel model) => StyleModel.Deserialize(model.Serialize())!;
    // 国际服每次取标准样式都是新建的，不用再复制
    public static DalamudColors StandardColors() => StyleModelV1.DalamudStandard.BuiltInColors!;

    // 与国际服原版相同：菜单画着的时候一直由它决定鼠标指针用哪一种；字体也由它自己重建
    public static void LeaveTitleMenu(TitleScreenMenuWindow window) { }
    public static void RefreshTitleFont(TitleScreenMenuWindow window) { }
    public static void TitleCursor(TitleScreenMenuWindow window, bool hovered) => Service<InterfaceManager>.Get().OverrideGameCursor = !hovered;

    // 只有中文起了短名称，其他语言用卫月自己的
    public static string ShortName(SettingsTab tab) => Code != "zh" ? tab.Title : tab.Kind switch
    {
        SettingsOpenKind.General => "常规", SettingsOpenKind.LookAndFeel => "外观", SettingsOpenKind.AutoUpdates => "更新", SettingsOpenKind.ServerInfoBar => "信息栏",
        SettingsOpenKind.Badge => "徽章", SettingsOpenKind.Experimental => "实验", SettingsOpenKind.About => "关于", _ => tab.Title,
    };

    // 卫月直接画在设置页上、不在设置清单里的几项
    public static readonly (string Title, SettingsOpenKind Kind, string Part, string Keywords)[] Unlisted =
    [
        ("字体和界面大小", SettingsOpenKind.LookAndFeel, "", "字号 缩放 放大 缩小 font scale"),
        ("插件自动更新", SettingsOpenKind.AutoUpdates, "", "auto update"),
        ("插件仓库", SettingsOpenKind.Experimental, "", "第三方 添加 网址 库 repo"),
        ("本地插件", SettingsOpenKind.Experimental, "", "开发版 路径 dev"),
    ];
#else
    // 国服的插件列表变动后先记一笔，轮到绘制时才换上；窗口已经释放就不能再画，返回 false
    public static bool Refresh(PluginInstallerWindow window)
    {
        if (window.disposed) return false;
        if ((Manager.ReposReady || !window.hasAvailablePluginList && Manager.HasLoadedRepos) && Interlocked.Exchange(ref window.availablePluginsChanged, 0) != 0) window.ApplyAvailablePluginsChanges();
        if (Interlocked.Exchange(ref window.installedPluginsChanged, 0) != 0) window.ApplyInstalledPluginsChanges();
        return true;
    }
    public static bool CatalogReady(PluginInstallerWindow window) => Manager.ReposReady && window.availablePluginsChanged == 0;
    public static bool ReposLoaded => Manager.HasLoadedRepos;

    public static AvailablePluginUpdate? Update(PluginInstallerWindow window, LocalPlugin plugin) => window.updatesByPlugin.GetValueOrDefault(plugin);
    public static IEnumerable<(LocalPlugin Plugin, RemotePluginManifest? Remote, AvailablePluginUpdate? Update, string RepoUrl)> Installed(PluginInstallerWindow window, Filter filter) => window.GatherInstalledPlugins(filter);
    public static void SearchChanged(PluginInstallerWindow window) => window.ApplySearchChange();
    public static void SortSelector(PluginInstallerWindow window, float width) => window.DrawPluginSortSelector(width);

    public static bool? DalamudGrouping { get => Config.UseSoilPluginManager; set => Config.UseSoilPluginManager = value == true; }
    public static HashSet<string> Collapsed(PluginInstallerWindow window) => window.collapsedRepoGroups;
    public static bool HasRepoMenu => true;
    // 置顶、批量启用、批量更新这些操作沿用原版的右键菜单。它和原版画在左侧的竖条写在一起，
    // 把竖条挪到屏幕外就只剩菜单；缩进是为了抵消它结束时的退格。
    public static void RepoMenu(PluginInstallerWindow window, string repo)
    {
        ImGui.Indent(1);
        window.EndRepoSideBar(new() { RepoUrl = repo, GroupStartScreen = new(-9999), ContentStartY = ImGui.GetCursorPosY(), BarWidthNarrow = 1 });
    }
    public static string DefaultRepo => PluginRepository.DEFAULT_SOIL_REPO_URL;
    public static string Repo(string repo) => repo;
    public static IEnumerable<IGrouping<string, T>> SortRepos<T>(IEnumerable<IGrouping<string, T>> groups) => PluginInstallerWindow.SortRepositoryGroups(groups);

    public static string CategoryName(PluginCategoryManager.CategoryKind kind, string name) => name;
    public static bool Seen(PluginInstallerWindow window, string name) => PluginInstallerWindow.WasPluginSeen(name);
    public static bool Incompatible(PluginInstallerWindow window, RemotePluginManifest manifest) => PluginInstallerWindow.IsAvailableManifestIncompatible(manifest);
    public static bool Outdated(PluginInstallerWindow window, RemotePluginManifest manifest) => PluginInstallerWindow.IsAvailableManifestOutdated(manifest, Manager.UseTesting(manifest));
    public static void DeleteButton(PluginInstallerWindow window, LocalPlugin plugin) => window.DrawDeletePluginButton(plugin);
    public static void Issues(PluginInstallerWindow window, LocalDevPlugin plugin) => PluginInstallerWindow.DrawDevPluginValidationIssues(plugin);

    public static IDalamudTextureWrap? Icon(PluginImageCache cache, LocalPlugin? plugin, IPluginManifest manifest) => cache.TryGetIcon(plugin, manifest, out var icon, out _) ? icon : null;
    public static IDalamudTextureWrap?[] Images(PluginImageCache cache, LocalPlugin? plugin, IPluginManifest manifest) => cache.TryGetImages(plugin, manifest, out var images) ? images : [];

    public static WindowHost Host(WindowSystem system, IWindow window) => system.GetWindowHost(window)!;
    public static string? Language(Localization own) => own.CurrentLanguageCode;

    public static StyleModel Copy(StyleModel model) => model.Clone();
    public static DalamudColors StandardColors() => StyleModelV1.DalamudStandard.BuiltInColors!.Clone();

    // 指着菜单时用普通鼠标指针，移开再还给游戏，与原版相同
    public static void LeaveTitleMenu(TitleScreenMenuWindow window) => window.RestoreCursorOverride();
    public static void TitleCursor(TitleScreenMenuWindow window, bool hovered)
    {
        if (!hovered) { window.RestoreCursorOverride(); return; }
        if (Service<InterfaceManager>.GetNullable() is not { OverrideGameCursor: true } manager) return;
        manager.OverrideGameCursor = false; window.restoreCursorOverride = true;
    }
    // 字体里只有菜单项用到的字，项目变了要重建
    public static void RefreshTitleFont(TitleScreenMenuWindow window)
    {
        if (!window.fontRebuildPending || window.titleScreenMenu.PluginEntries.Count == 0) return;
        window.fontRebuildPending = false;
        if (window.myFontHandle.IsValueCreated) window.privateAtlas.BuildFontsAsync();
    }

    // 侧栏里统一用两个字，与“常规”“插件”一样长
    public static string ShortName(SettingsTab tab) => Code != "zh" ? tab.Title : tab.Kind switch { SettingsOpenKind.LookAndFeel => "外观", SettingsOpenKind.Experimental => "实验", _ => tab.Title };

    // 这几项是卫月直接画在页面上的，不在它的设置清单里，光靠清单搜不到，偏偏又最常用
    public static readonly (string Title, SettingsOpenKind Kind, string Part, string Keywords)[] Unlisted =
    [
        ("字体和界面大小", SettingsOpenKind.LookAndFeel, "", "字号 缩放 放大 缩小 font scale"),
        ("插件自动更新", SettingsOpenKind.Plugin, "自动更新", "auto update"),
        ("插件仓库", SettingsOpenKind.Plugin, "插件仓库", "第三方 添加 网址 库 repo"),
        ("本地插件", SettingsOpenKind.Plugin, "本地插件", "开发版 路径 dev"),
    ];
#endif
}
