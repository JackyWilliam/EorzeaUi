#if GLOBAL
using System.Collections.Concurrent;
using System.Reflection;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;
using Kind = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.LoadingIndicatorKind;
using Status = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.OperationStatus;

internal sealed class Probe(PluginInstallerWindow window) : IProbe
{
    private PluginCategoryManager Categories => window.categoryManager;
    private List<AvailablePluginUpdate>? kept;

    public static List<ProfileModelV1.ProfileModelV1Plugin> Wanted(ProfileManager profiles) => profiles.DefaultProfile.modelV1.Plugins;

    public static void Want(ProfileManager profiles, string name, Guid id, bool on) => Wanted(profiles).Add(new() { InternalName = name, WorkingPluginId = id, IsEnabled = on });
    public static void See(Dalamud.Configuration.Internal.DalamudConfiguration config, string name) => config.SeenPluginInternalName.Add(name);

    public void Show(Page page)
    {
        var (group, category) = page switch
        {
            Page.Updatable => (Group.Installed, Category.UpdateablePlugins), Page.Favorites => (Group.Installed, Category.FavoritePlugins), Page.Collections => (Group.Installed, Category.PluginProfiles),
            Page.Available => (Group.Available, Category.All), Page.Dev => (Group.DevTools, Category.DevInstalled), Page.News => (Group.Changelog, Category.All), Page.Changelog => (Group.Changelog, Category.PluginChangelogs), _ => (Group.Installed, Category.All),
        };
        Categories.CurrentGroupKind = group; Categories.CurrentCategoryKind = category;
    }

    public string Opened => Categories.CurrentGroupKind.ToString();

    public Action Remember()
    {
        var (group, category, sort, kind) = (Categories.CurrentGroupKind, Categories.CurrentCategoryKind, window.sortKind, window.loadingIndicatorKind);
        var lists = (window.pluginListInstalled, window.pluginListUpdatable, window.pluginListAvailable);
        return () =>
        {
            Categories.CurrentGroupKind = group; Categories.CurrentCategoryKind = category; window.sortKind = sort; window.loadingIndicatorKind = kind;
            (window.pluginListInstalled, window.pluginListUpdatable, window.pluginListAvailable) = lists;
        };
    }

    public void Start(Job job)
    {
        window.loadingIndicatorKind = job switch { Job.Disable => Kind.DisablingSingle, Job.Update => Kind.UpdatingSingle, Job.UpdateAll => Kind.UpdatingAll, _ => Kind.Installing };
        window.enableDisableStatus = Status.InProgress;
    }

    public void Finish() => window.enableDisableStatus = Status.Complete;
    public void Rest() => window.enableDisableStatus = Status.Idle;

    // 走新排版自己的那条路，搜索后的排序和分类高亮才一起更新
    public string Search { get => window.searchText; set => new EorzeaUi.Windows.GlobalList(window).Search = value; }
    public bool Unsupported { get => window.showUnsupportedPlugins; set => window.showUnsupportedPlugins = value; }
    public void SortByState() => window.sortKind = PluginInstallerWindow.PluginSortKind.EnabledDisabled;
    public void Resort() => window.ResortPlugins();

    public IReadOnlyList<LocalPlugin> Installed => window.pluginListInstalled;
    public LocalPlugin Updatable => window.pluginListUpdatable[0].InstalledPlugin;
    public bool Attached => window.dalamudChangelogManager is not null;
    public bool ChangelogsLoaded => window.dalamudChangelogManager?.Changelogs is not null;

    public void Break(bool broken)
    {
        kept ??= window.pluginListUpdatable;
        typeof(PluginInstallerWindow).GetField("pluginListUpdatable", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(window, broken ? null : kept);
        if (!broken) kept = null;
    }

    // 国际服占着列表的锁就去通知
    public void Change(PluginManager manager) { using (manager.GetSyncScope()) { Thread.Sleep(2); window.OnInstalledPluginsChanged(); } }
    public void Tell() { }
    public IEnumerable<(string Name, Action Open, string? Leave)> Extra => [];

    public void Edit(Guid? collection)
    {
        var widget = window.profileManagerWidget; var type = typeof(ProfileManagerWidget);
        type.GetField("mode", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(widget, Enum.ToObject(type.GetNestedType("Mode", BindingFlags.NonPublic)!, collection is null ? 0 : 1));
        type.GetField("editingProfileGuid", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(widget, collection);
    }
}

// 预先放好的插件图标和截图，不去网上下载
internal sealed class Pictures
{
    private readonly ConcurrentDictionary<string, PluginImageCache.LoadedIcon?> icons = new();
    private readonly ConcurrentDictionary<string, IDalamudTextureWrap?[]?> images = new();

    public IEnumerable<(string Name, object Value)> Fields => [("pluginIconMap", icons), ("pluginImagesMap", images)];
    public void Icon(string key, IDalamudTextureWrap icon) => icons[key] = new(icon, DateTime.Now);
    public void Images(string key, IDalamudTextureWrap?[] shots) => images[key] = shots;
}
#endif
