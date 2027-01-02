using System.Numerics;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;

namespace EorzeaUi.Windows;

// 新排版要向卫月的安装器要什么、能让它做什么，都写在这里。排版只认这几个接口，
// 卫月改了内部结构时只用改对接的那个文件（InstallerGlobal.cs）。国服直接用卫月自己的窗口，不走这里。

// 列表里的一项。已安装的可能同时在仓库里找得到，没安装的只有仓库里那一份。
internal readonly record struct InstallerRow(LocalPlugin? Local, RemotePluginManifest? Remote, AvailablePluginUpdate? Update, string Repo)
{
    public IPluginManifest Manifest => Local is not null ? Local.Manifest : Remote!;
    public string Key => Local is not null ? "installed:" + Local.EffectiveWorkingPluginId : Repo + ":" + Remote!.InternalName;
    public bool LoadFailed => Local is { State: PluginState.LoadError or PluginState.DependencyResolutionFailed };
}

// 侧栏的一项。Count 空着就不写数量
internal readonly record struct PageEntry(Group Group, Category Category, string Name, int? Count, bool Selected, bool Highlighted);

// 右侧上方的搜索框怎么放
internal enum SearchBar { Plugins, Log, Hidden }

// IsList 为假时，右侧是卫月自己画的一页，不是插件列表
internal readonly record struct PageLook(bool IsList, SearchBar Search, string Title);

// 侧栏里有哪些页，以及现在是哪一页
internal interface IInstallerPages
{
    // “所有插件”和它下面按用途分的几类。没打开时只有第一项
    IEnumerable<PageEntry> Shelf();
    // 已经装上的，按状态分
    IEnumerable<PageEntry> Mine();
    // 合集、更新日志、开发工具
    IEnumerable<PageEntry> Manage();
    void Go(Group group, Category category);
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
    IEnumerable<InstallerRow> Rows();
}

// 对一个插件能做的事
internal interface IPluginActions
{
    // 正在安装、更新或启停
    bool Busy { get; }
    // 仓库清单是最新的，可以据此安装和更新
    bool Ready { get; }
    bool Seen(string name);
    void MarkSeen(InstallerRow row);
    // 右键菜单，紧跟在这一行后面调用。open 为真时直接打开，给“…”按钮用
    void DrawMenu(InstallerRow row, bool open);
    // 刚才更新的结果：成功、失败，或者没更新过
    bool? Updated(LocalPlugin plugin);
    bool Outdated(RemotePluginManifest manifest);
    bool Incompatible(RemotePluginManifest manifest);
    bool Unusable(RemotePluginManifest manifest) => Outdated(manifest) || Incompatible(manifest);
    bool UsesTesting(RemotePluginManifest manifest);
    void Update(AvailablePluginUpdate update);
    // 启用停用的开关，画在 at，宽高见 ToggleSize。能不能点、为什么不能点都由卫月决定
    Vector2 ToggleSize { get; }
    void DrawToggle(LocalPlugin plugin, AvailablePluginUpdate? update, Vector2 at);
    // 垃圾桶，画在 at，大小由卫月定
    Vector2 DeleteSize { get; }
    void DrawDelete(LocalPlugin plugin, Vector2 at);
    bool CanDelete(LocalPlugin plugin);
    // 打开插件自己的窗口；没有那种窗口时为空
    Action? Main(LocalPlugin plugin);
    Action? Settings(LocalPlugin plugin);
    // 选择放进哪些合集；合集功能没开时为空
    Action? Collections(LocalPlugin plugin);
    // 启动时加载由用户自己决定，还是由合集决定
    bool OwnStartup(LocalDevPlugin plugin);
    void DrawIssues(LocalDevPlugin plugin);
    bool CanInstall { get; }
    void Install(RemotePluginManifest manifest);
    void DrawFeedback(RemotePluginManifest manifest);
}

// 整个安装器的操作
internal interface IInstallerTools
{
    // 有可更新的，或者刚更新完要报告结果
    bool OffersUpdateAll { get; }
    void DrawUpdateAll();
    bool Refreshing { get; }
    void Refresh();
    void ScanDevPlugins();
    IReadOnlyList<string> FailedRepos { get; }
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
    IPluginActions Actions { get; }
    IInstallerTools Tools { get; }
    IInstallerProgress Progress { get; }
    PluginImageCache Images { get; }
    // 插件和仓库都加载好了，列表能用
    bool Ready { get; }
    // 已经下载好、重启后生效的卫月版本
    string? NewDalamud { get; }
    // 画一帧。卫月在画之前和画的时候各有要做的准备，内容由 content 画。
    void Frame(Action content);
    void DrawPopups();
}
