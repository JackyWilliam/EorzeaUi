using System.Numerics;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;

namespace EorzeaUi.Windows;

// 新排版要向卫月的安装器要什么、能让它做什么，都写在这里。国服和国际服的安装器内部已经完全不同，
// 所以各写一份对接（InstallerGlobal.cs、InstallerCn.cs），排版只认这几个接口，不知道背后是哪一边。

// 列表里的一项。已安装的可能同时在仓库里找得到，没安装的只有仓库里那一份。
internal readonly record struct InstallerRow(LocalPlugin? Local, RemotePluginManifest? Remote, AvailablePluginUpdate? Update, string Repo)
{
    public IPluginManifest Manifest => Local is not null ? Local.Manifest : Remote!;
    public string Key => Local is not null ? "installed:" + Local.EffectiveWorkingPluginId : Repo + ":" + Remote!.InternalName;
    public bool LoadFailed => Local is { State: PluginState.LoadError or PluginState.DependencyResolutionFailed };
}

internal readonly record struct PageGroup(Group Kind, string Name, bool Open, int Count, int Updates);
internal readonly record struct PageCategory(Category Kind, string Name, bool Selected, int Updates, bool Highlighted);

// 右侧上方的搜索框怎么放。Disabled 是留着但不能用；Hidden 是那一页自己带了搜索框。
internal enum SearchBar { Plugins, Log, Disabled, Hidden }
// IsList 为假时，右侧是卫月自己画的一页，不是插件列表
internal readonly record struct PageLook(bool IsList, SearchBar Search);

// 左侧的分组和分类
internal interface IInstallerPages
{
    // 逐项给出：点了其中一项以后，后面几项的“是否选中”要按点过之后的算
    IEnumerable<PageGroup> Groups();
    IEnumerable<PageCategory> Categories(Group group);
    // 打开一个分组；它已经打开时回到第一个分类
    void Go(Group group);
    void Go(Category category);
    Group Group { get; }
    Category Category { get; }
    PageLook Look { get; }
    bool Valid { get; }
    // 换过页或换过内容以后，列表要回到顶上。问过一次就算处理了。
    bool TakeChange();
    void DrawPage();
}

// 列表里有什么：搜索、筛选、排序
internal interface IInstallerList
{
    string Search { get; set; }
    void ClearSearch();
    bool Filtered { get; }
    void DrawFilter();
    void DrawSort(float width);
    // 正在按“启用状态”排已安装的插件
    bool ByState { get; }
    IEnumerable<LocalPlugin> Installed { get; }
    IEnumerable<InstallerRow> Rows(bool grouped);
}

// 按来源仓库分组
internal interface IInstallerRepos
{
    bool Folded(string repo);
    void Fold(string repo, bool folded);
    bool HasMenu { get; }
    void OpenMenu(string repo);
    // 每帧在列表里画一次；没有打开时什么都不画
    void DrawMenu();
    IEnumerable<IGrouping<string, InstallerRow>> Order(IEnumerable<IGrouping<string, InstallerRow>> groups);
}

// 对一个插件能做的事
internal interface IPluginActions
{
    // 正在安装、更新或启停
    bool Busy { get; }
    // 这个插件所在的仓库清单是最新的，可以据此安装和更新
    bool Ready(RemotePluginManifest manifest);
    bool Seen(string name);
    void MarkSeen(InstallerRow row);
    // 右键菜单，紧跟在这一行后面调用
    void DrawMenu(InstallerRow row);
    // 刚才更新的结果：成功、失败，或者没更新过
    bool? Updated(LocalPlugin plugin);
    bool Outdated(RemotePluginManifest manifest);
    bool Incompatible(RemotePluginManifest manifest);
    bool Unusable(RemotePluginManifest manifest) => Outdated(manifest) || Incompatible(manifest);
    // 已经从别的仓库装了同名插件时，说明是哪个仓库
    string? InstalledElsewhere(RemotePluginManifest manifest);
    void Update(AvailablePluginUpdate update);
    // 开关、打开、设置、合集
    void DrawControls(LocalPlugin plugin, AvailablePluginUpdate? update);
    // 接在上一个按钮的右边
    void DrawDelete(LocalPlugin plugin);
    // 启动时加载由用户自己决定，还是由合集决定
    bool OwnStartup(LocalDevPlugin plugin);
    void DrawIssues(LocalDevPlugin plugin);
    bool CanInstall(RemotePluginManifest manifest);
    void Install(RemotePluginManifest manifest);
    // 能不能给作者发反馈
    bool AcceptsFeedback(RemotePluginManifest manifest);
    void DrawFeedback(RemotePluginManifest manifest);
}

// 底部一排按钮
internal interface IInstallerTools
{
    void DrawUpdateAll();
    void Refresh();
    bool HasDevPlugins { get; }
    void ScanDevPlugins();
    void Close();
}

// 等待对话框要写的内容。Count 数不出进度时为空。
internal readonly record struct InstallerWork(string Title, string Detail, (int Done, int Total)? Count);

internal interface IInstallerProgress
{
    // 正在做什么，空闲时为空。每帧问一次；target 是右侧正在看的插件。
    InstallerWork? Current(string? target);
    // 插件一直没有加载完，要给出安全模式的出路
    bool Stuck { get; }
}

internal interface IInstaller
{
    IInstallerPages Pages { get; }
    IInstallerList List { get; }
    IInstallerRepos Repos { get; }
    IPluginActions Actions { get; }
    IInstallerTools Tools { get; }
    IInstallerProgress Progress { get; }
    PluginImageCache Images { get; }
    // 窗口第一次打开时的大小，也是能缩到的最小；空着就照卫月自己的
    Vector2? Least { get; }
    // 已经下载好、重启后生效的卫月版本
    string? NewDalamud { get; }
    // 画一帧。卫月在画之前和画的时候各有要做的准备，内容由 content 画。
    void Frame(Action content);
    // 还在加载时写明进度，返回列表能不能用
    bool DrawLoading();
    void DrawPopups();
}
