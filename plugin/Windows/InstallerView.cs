using System.Text.RegularExpressions;
using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.ImGuiNotification.Internal;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Condition = Dalamud.Interface.Internal.PluginCategoryManager.CategoryInfo.AppearCondition;
using Filter = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.InstalledPluginListFilter;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;
using Sort = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.PluginSortKind;
using Status = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.OperationStatus;

namespace EorzeaUi.Windows;

// 插件安装器：左边分类，中间紧凑列表，右边是选中插件的详情。原版点开一个插件就把整个列表往下推，
// 按钮藏在展开的内容里；这里列表不动，操作固定在右上方。
// 数据收集、安装、更新、启用、删除、右键菜单和弹窗全部调用原窗口的方法，不另写一套。
internal sealed class InstallerView(PluginInstallerWindow window, GameArt art, QuickSearch quick, Options options, Action save)
{
    private readonly record struct Row(LocalPlugin? Local, RemotePluginManifest? Remote, AvailablePluginUpdate? Update, string Repo)
    {
        public IPluginManifest Manifest => Local is not null ? Local.Manifest : Remote!;
        public string Key => Local is not null ? "installed:" + Local.EffectiveWorkingPluginId : Repo + ":" + Remote!.InternalName;
    }

    internal const string DevRepo = "dev"; // 本机的开发版没有来源仓库，用它占位，不显示
    private static string Updatable => T("可更新");
    private readonly Nav side = new(art);
    private readonly WaitDialog wait = new(window, art);
    private string? selected, target;
    private int picture;
    private bool scrollToTop, typeAgain, grouped;
    private HashSet<(string, bool)>? running;

    private static float Scale => ImGuiHelpers.GlobalScale;
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();
    private PluginCategoryManager Categories => window.categoryManager;
    private bool CatalogReady => Compat.CatalogReady(window);

    public void Draw()
    {
        using var gate = window.listLock.EnterScope();
        if (!Compat.Refresh(window)) return;

        var footer = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y * 3;
        using (ImRaii.Group())
        {
            quick.Button();
            using var nav = ImRaii.Child("##nav", new Vector2(QuickSearch.Width, -footer), true, ImGuiWindowFlags.AlwaysUseWindowPadding); if (nav) Navigation();
        }
        ImGui.SameLine();
        using (var body = ImRaii.Child("##body", new Vector2(0, -footer), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)) if (body) Body();
        Footer();

        window.DrawErrorModal(); window.DrawUpdateModal(); window.DrawTestingWarningModal(); window.DrawDeletePluginConfigWarningModal(); window.DrawFeedbackModal();
        wait.Draw(target);
    }

    private void Navigation()
    {
        foreach (var group in Categories.GroupList)
        {
            if (group.GroupKind == Group.DevTools && !window.hasDevPlugins) continue;
            var open = group.GroupKind == Categories.CurrentGroupKind;
            var count = group.GroupKind switch { Group.Installed => window.pluginListInstalled.Count, Group.Available => window.pluginListAvailable.Count, _ => 0 };
            // 点已经展开的分组就回到它的第一个分类，这样指着时亮起来的每一行点了都有反应
            // 分组收起时看不到里面的“可更新”，把有几个写在分组上
            var waiting = group.GroupKind == Group.Installed && !open && window.pluginListUpdatable.Count > 0;
            if (side.Item(group.Name + "##group", false, open, tail: waiting ? F($"{window.pluginListUpdatable.Count} 个可更新") : count == 0 ? null : count.ToString(), ink: open ? ImGuiColors.DalamudOrange : null, badge: waiting, brief: window.pluginListUpdatable.Count.ToString()))
            {
                if (open) Categories.CurrentCategoryKind = group.Categories[0]; else Categories.CurrentGroupKind = group.GroupKind;
            }
            // 国际服更新插件时，后台线程会直接重排“所有插件”的分类，不管这边是不是正在画，所以先复制一份
            if (open) foreach (var kind in group.Categories.ToArray())
            {
                var info = Categories.CategoryList.First(x => x.CategoryKind == kind);
                if (info.Condition == Condition.DoPluginTest && !Config.DoPluginTest || info.Condition == Condition.AnyHiddenPlugins && !window.hasHiddenPlugins) continue;
                var updates = kind == Category.UpdateablePlugins ? window.pluginListUpdatable.Count : 0;
                // 搜索时标出含有匹配结果的分类
                if (side.Item(Compat.CategoryName(kind, info.Name), Categories.CurrentCategoryKind == kind, null, 14, updates == 0 ? null : updates.ToString(), Categories.IsCategoryHighlighted(kind) ? ImGuiColors.DalamudOrange : null, updates > 0)) Categories.CurrentCategoryKind = kind;
            }
            ImGui.Separator();
        }
    }

    // 合集页是卫月原来的代码，编辑合集时每画一个插件都要等一次插件列表的锁。更新插件时后台占着它、又在等安装器的锁，
    // 而安装器的锁正在我们手上，一等就卡死（卫月国际服原版也会）。所以只试着拿，拿不到这一帧就不画，下一帧再来。
    private void Collections()
    {
        if (!Manager.pluginListLock.TryEnter()) { ImGui.TextDisabled(T("正在刷新……")); return; }
        try { window.profileManagerWidget.Draw(); }
        finally { Manager.pluginListLock.Exit(); }
    }

    private void Body()
    {
        FollowGrouping();
        var group = Categories.CurrentGroupKind; var category = Categories.CurrentCategoryKind;
        var profiles = group == Group.Installed && category == Category.PluginProfiles;
        Toolbar(group, profiles);
        if (!window.DrawPluginListLoading() || !Categories.IsSelectionValid) return;
        if (Manager.SafeMode) ImGui.TextColored(ImGuiColors.WarningForeground, T("安全模式：没有加载任何插件，可以在这里删除出问题的插件，然后重启游戏。"));
        if (window.staleDalamudNewVersion is { } version) ImGui.TextColored(ImGuiColors.WarningForeground, F($"卫月有新版本 {version}，重启游戏后生效。"));
        if (Categories.IsContentDirty) { Categories.ResetContentDirty(); scrollToTop = true; }

        // 这几页本来就不是插件列表，沿用原来的内容，占满右侧。
        if (group == Group.Changelog || profiles || category == Category.IconTester)
        {
            using var page = ImRaii.Child("##page", Vector2.Zero, true, ImGuiWindowFlags.AlwaysUseWindowPadding);
            if (!page) return;
            if (profiles) Collections();
            else if (category == Category.IconTester) window.DrawImageTester();
            else window.DrawChangelogList(category != Category.PluginChangelogs, category != Category.DalamudChangelogs);
            return;
        }

        var rows = Rows(group, category);
        if (rows.Count == 0) { Empty(group, category); return; }
        var index = Math.Max(0, rows.FindIndex(row => row.Key == selected));
        selected = rows[index].Key;
        // 窗口缩到最小时先保住右边详情的宽度，西文的一排按钮才放得下
        var width = MathF.Floor(Math.Min(ImGui.GetContentRegionAvail().X * .44f, ImGui.GetContentRegionAvail().X - 330 * Scale));
        using (var list = ImRaii.Child("##list", new Vector2(width, 0), true, ImGuiWindowFlags.AlwaysUseWindowPadding)) if (list) List(rows);
        ImGui.SameLine();
        using (var detail = ImRaii.Child("##detail" + selected, Vector2.Zero, true, ImGuiWindowFlags.AlwaysUseWindowPadding)) if (detail) Detail(rows[Math.Max(0, rows.FindIndex(row => row.Key == selected))]);
    }

    private void Toolbar(Group group, bool profiles)
    {
        var plain = profiles || group == Group.Changelog;
        var style = ImGui.GetStyle(); var sort = Room(130) * Scale; var caption = window.HasActivePluginFilters() ? T("筛选中") : T("筛选"); var filter = ImGuiHelpers.GetButtonSize(caption).X;
        var room = ImGui.GetContentRegionAvail().X;
        using (ImRaii.Disabled(profiles))
        {
            var width = plain ? room : room - sort - filter - style.ItemSpacing.X * 2;
            var clear = !profiles && window.searchText.Length > 0 ? ClearButton(width) : null;
            // 清空之后接着能打字，不用再点一次输入框
            if (typeAgain) { ImGui.SetKeyboardFocusHere(); typeAgain = false; }
            ImGui.SetNextItemWidth(width);
            var changed = ImGui.InputTextWithHint("##search", group == Group.Changelog ? T("搜索日志") : T("搜索插件名称、作者或简介"), ref window.searchText, 256, ImGuiInputTextFlags.AutoSelectAll);
            if (ImGui.IsItemActive() && ImGui.IsKeyPressed(ImGuiKey.Escape)) window.ClearSearch(); else if (changed) Compat.SearchChanged(window);
            clear?.Invoke();
        }
        if (plain) return;
        ImGui.SameLine(); Compat.SortSelector(window, sort);
        ImGui.SameLine();
        if (ImGui.Button(caption + "###filterButton")) ImGui.OpenPopup("##filter");
        using var popup = ImRaii.Popup("##filter", ImGuiWindowFlags.AlwaysAutoResize);
        if (!popup) return;
        window.DrawPluginFilterPopup();
        ImGui.Separator();
        // 国服原版要到“卫月设置 → 插件”里才能改，那里叫“使用库分类”；国际服没有这一项
        if (ImGui.Checkbox(T("按来源仓库分组"), ref grouped))
        {
            options.Grouped = grouped;
            if (Compat.DalamudGrouping is not null) { options.DalamudGrouped = Compat.DalamudGrouping = grouped; Config.QueueSave(); }
            save();
        }
    }

    private void FollowGrouping()
    {
        if (Compat.DalamudGrouping is { } theirs && options.DalamudGrouped != theirs)
        {
            if (options.DalamudGrouped is not null) options.Grouped = theirs;
            options.DalamudGrouped = theirs; save();
        }
        grouped = options.Grouped;
    }

    // 搜索框右端的小叉。点击区要赶在输入框之前放：ImGui 里先放的先收到点击，反过来点叉就成了点进输入框。
    // 图案要等输入框画完才能画上去，所以交给调用方在后面执行。
    private Action ClearButton(float width)
    {
        var from = ImGui.GetCursorScreenPos(); var side = ImGui.GetFrameHeight(); var corner = from + new Vector2(width - side, 0);
        ImGui.SetCursorScreenPos(corner);
        var pressed = ImGui.InvisibleButton("##clear", new Vector2(side)); bool hovered = ImGui.IsItemHovered(), held = ImGui.IsItemActive();
        if (hovered) ImGui.SetTooltip(T("清空"));
        ImGui.SetCursorScreenPos(from);
        return () =>
        {
            var draw = ImGui.GetWindowDrawList(); var max = ImGui.GetItemRectMax();
            // 字太长会伸到叉的下面，把那一截底子重画一遍盖住
            if (ImGui.CalcTextSize(window.searchText).X > width - side - ImGui.GetStyle().FramePadding.X)
            {
                var typing = ImGui.IsItemActive();
                draw.PushClipRect(corner, max, true); art.Field(draw, from, max, false, typing, false); draw.PopClipRect();
            }
            art.Close(draw, corner + new Vector2(side * .5f), 18 * Scale, held, hovered);
            if (pressed) { window.ClearSearch(); typeAgain = true; }
        };
    }

    private List<Row> Rows(Group group, Category category)
    {
        IEnumerable<Row> rows;
        if (group == Group.Available)
            rows = window.GatherProxies().Select(x => new Row(x.LocalPlugin, x.RemoteManifest, x.LocalPlugin is null ? null : Compat.Update(window, x.LocalPlugin),
                x.LocalPlugin is { IsDev: true } ? DevRepo : Compat.Repo(x.LocalPlugin?.Manifest.InstalledFromUrl ?? x.RemoteManifest!.SourceRepo.PluginMasterUrl)));
        else
        {
            var filter = group == Group.DevTools ? Filter.Dev : category switch
            {
                Category.IsTesting => Filter.Testing, Category.UpdateablePlugins => Filter.Updateable, Category.EnabledPlugins => Filter.Enabled,
                Category.DisabledPlugins => Filter.Disabled, Category.IncompatiblePlugins => Filter.Incompatible, Category.FavoritePlugins => Filter.Favorite, _ => Filter.None,
            };
            rows = Compat.Installed(window, filter).Select(x => new Row(x.Plugin, x.Remote, x.Update, Compat.Repo(x.RepoUrl)));
            if (window.sortKind == Sort.EnabledDisabled) rows = ByRunning(rows);
        }
        // 没有版本号的清单无法安装，原版也不显示。
        rows = rows.Where(row => row.Local is not null || (Manager.UseTesting(row.Remote!) ? row.Remote!.TestingAssemblyVersion : row.Remote!.AssemblyVersion) is not null);
        // 用户勾选了按仓库分组才分组
        return grouped ? [.. Compat.SortRepos(rows.GroupBy(row => row.Repo)).SelectMany(x => x)] : [.. rows];
    }

    // 卫月在插件还没启动完时就按“启用状态”排好了序，启动完也不重排，刚装好或刚启用的插件会一直留在最底下。
    // 所以每次按当前状态排，同样状态的按名称排。正在安装、更新或启停时先不动，免得列表在手底下跳来跳去；
    // 第一次显示除外，本插件自己刚装好时，安装那一步还没结束。
    private IEnumerable<Row> ByRunning(IEnumerable<Row> rows)
    {
        static (string, bool) Id(LocalPlugin plugin) => (plugin.InternalName, plugin.IsDev);
        if (running is null || !window.AnyOperationInProgress) running = [.. window.pluginListInstalled.Where(plugin => plugin.IsLoaded).Select(Id)];
        return rows.OrderByDescending(row => Config.PinnedPluginInternalName.Contains(row.Manifest.InternalName)).ThenByDescending(row => running.Contains(Id(row.Local!))).ThenBy(row => row.Manifest.Name, StringComparer.CurrentCulture);
    }

    private static void Empty(Group group, Category category)
    {
        ImGuiHelpers.ScaledDummy(60);
        using var color = ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey);
        ImGuiHelpers.CenteredText(category switch
        {
            Category.UpdateablePlugins => T("所有插件都是最新版"),
            Category.FavoritePlugins => T("还没有收藏，右键列表里的插件可以收藏"),
            Category.IsTesting => T("没有接收测试版的插件，可以在插件右键菜单里开启"),
            Category.DevInstalled => T("没有开发版插件，可以在设置里添加"),
            _ => group == Group.Installed ? T("没有符合条件的已安装插件") : T("没有找到符合条件的插件"),
        });
    }

    private void List(List<Row> rows)
    {
        if (scrollToTop) { ImGui.SetScrollY(0); scrollToTop = false; }
        string? repo = null;
        foreach (var row in rows)
        {
            if (grouped && row.Repo != repo)
            {
                repo = row.Repo;
                RepoHeader(repo, Compat.Collapsed(window).Contains(repo), rows.Count(x => x.Repo == repo));
            }
            if (grouped && Compat.Collapsed(window).Contains(row.Repo)) continue;
            Item(row);
        }
    }

    // 分组标题是插件的来源仓库。只写网址的一小段看不出是什么，所以写成“来自谁”，右边写有几个插件。
    private void RepoHeader(string repo, bool collapsed, int count)
    {
        var line = ImGui.GetTextLineHeight();
        if (ImGui.Selectable("##repo" + repo, false, ImGuiSelectableFlags.None, new Vector2(0, line * 1.4f))) { if (collapsed) Compat.Collapsed(window).Remove(repo); else Compat.Collapsed(window).Add(repo); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip((repo == DevRepo ? T("从本机文件夹加载，不是从仓库安装的") : F($"这些插件是从这个仓库安装或下载的：\n{repo}") + "\n\n" + (collapsed ? T("点一下展开") : T("点一下收起")) + (Compat.HasRepoMenu ? "\n" + T("右键有更多操作") : "")) + "\n\n" + T("不想分组可以在右上角“筛选”里关掉"));
        if (Compat.HasRepoMenu && ImGui.IsItemClicked(ImGuiMouseButton.Right)) ImGui.OpenPopup("##RepoSideBarCtx_" + repo);
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax(); var draw = ImGui.GetWindowDrawList();
        var ink = ImGui.GetColorU32(ImGuiColors.DalamudOrange); Vector2 at = new(min.X + line * .6f, (min.Y + max.Y) * .5f);
        ImGuiP.RenderArrow(draw, at - new Vector2(line * .5f), ink, collapsed ? ImGuiDir.Right : ImGuiDir.Down, 1);
        var tail = count.ToString(); var width = ImGui.CalcTextSize(tail).X + 5 * Scale;
        draw.AddText(new(max.X - width, at.Y - line * .5f), ImGui.GetColorU32(ImGuiColors.DalamudGrey), tail);
        Clipped(draw, new(min.X + line * 1.3f, at.Y - line * .5f), max.X - width - 6 * Scale, repo == DevRepo ? T("本机的开发版") : F($"来自 {RepoName(repo)}"), ink);
        ImGui.Separator();
        var idle = !window.AnyOperationInProgress;
        Compat.RepoMenu(window, repo);
        if (idle && window.AnyOperationInProgress) wait.Several();
    }

    // GitHub 和 Gitee 的地址里写着“作者/仓库名”，走镜像时夹在后半段。同一个仓库的原址和镜像会各成一组，要能分得清。
    internal static string RepoName(string repo)
    {
        if (!Uri.TryCreate(repo, UriKind.Absolute, out var uri)) return repo;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool Host(string text, string name) => text.Equals(name, StringComparison.OrdinalIgnoreCase);
        var hub = Array.FindIndex(parts, part => Host(part, "raw.githubusercontent.com") || Host(part, "github.com"));
        var direct = Host(uri.Host, "raw.githubusercontent.com") || Host(uri.Host, "github.com") || Host(uri.Host, "gitee.com");
        var at = direct ? 0 : hub + 1;
        if ((!direct && hub < 0) || parts.Length < at + 2) return repo == Compat.DefaultRepo ? T("卫月默认仓库") : uri.Host;
        var name = $"{parts[at]}/{parts[at + 1]}";
        // 卫月自带的默认仓库，大多数插件都从这里来，单独写明
        if (Compat.DefaultRepo.Contains($"/{name}/", StringComparison.OrdinalIgnoreCase)) name = T("卫月默认仓库");
        return direct ? name : F($"{name}（镜像）");
    }

    private void Item(Row row)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight() * 2 + 18 * Scale);
        // 只画看得见的行：图标是在绘制时才下载的，全画会一次请求几百张。
        if (!ImGui.IsRectVisible(size)) { ImGui.Dummy(size); return; }
        using var id = ImRaii.PushId(row.Key);
        if (ImGui.Selectable("##row", selected == row.Key, ImGuiSelectableFlags.None, size)) 
        {
            selected = row.Key; picture = 0;
            // 只有点过的才算看过；自动选中的第一项仍保留“新”标记。
            if (!Compat.Seen(window, row.Manifest.InternalName)) { Config.SeenPluginInternalName.Add(row.Manifest.InternalName); Config.QueueSave(); }
        }
        // 右键也选中这一行，右侧详情和菜单说的才是同一个插件
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) { selected = row.Key; picture = 0; }
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        if (row.Local is { } plugin) window.DrawInstalledPluginContextMenu(plugin, row.Remote, Config.PluginTestingOptIns?.FirstOrDefault(x => x.InternalName == plugin.InternalName));
        else window.DrawAvailablePluginContextMenu(row.Remote!);

        var draw = ImGui.GetWindowDrawList(); var pad = 5 * Scale; var side = max.Y - min.Y - pad * 2;
        var (state, color) = State(row);
        var dim = row.Local is { State: not PluginState.Loaded } ? .5f : 1;
        draw.AddImage(Icon(row), min + new Vector2(pad), min + new Vector2(pad + side), Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, dim)));
        // 名称和简介靠拢、行与行拉开，才看得出两行字属于同一个插件。
        var line = ImGui.GetTextLineHeight(); var top = (min.Y + max.Y) * .5f - line - Scale;
        var left = min.X + side + pad * 3; var fresh = state == Updatable;
        var right = max.X - pad - (fresh ? Nav.BadgeWidth(state) : ImGui.CalcTextSize(state).X);
        if (fresh) Nav.Badge(draw, new(max.X - pad, top + line * .5f), state); else draw.AddText(new(right, top), ImGui.GetColorU32(color), state);
        Clipped(draw, new(left, top), right - pad, row.Manifest.Name, ImGui.GetColorU32(ImGuiCol.Text));
        var marks = (row.Local is not null && Config.PinnedPluginInternalName.Contains(row.Manifest.InternalName) ? T("置顶 · ") : "") + (row.Local is not null && Config.FavoritePluginInternalName.Contains(row.Manifest.InternalName) ? T("收藏 · ") : "");
        Clipped(draw, new(left, top + line + 2 * Scale), max.X - pad, marks + Summary(row.Manifest), ImGui.GetColorU32(ImGuiColors.DalamudGrey3));
    }

    internal static void Clipped(ImDrawListPtr draw, Vector2 at, float right, string text, uint color) => draw.AddText(at, color, Short.Fit(text, right - at.X));

    private static string Summary(IPluginManifest manifest)
        => !string.IsNullOrWhiteSpace(manifest.Punchline) ? manifest.Punchline.ReplaceLineEndings(" ") : manifest.Description?.Split('\r', '\n')[0] ?? "";

    private ImTextureID Icon(Row row)
        => (Compat.Icon(window.imageCache, row.Local, row.Manifest) ?? window.imageCache.DefaultIcon).Handle;

    private static bool LoadFailed(LocalPlugin plugin) => plugin.State is PluginState.LoadError or PluginState.DependencyResolutionFailed;

    private (string Text, Vector4 Color) State(Row row)
    {
        if (row.Local is { } plugin)
        {
            // 更新时旧的那份先被释放，新的还没装好，这时再问它的状态会报错
            if (plugin.disposed) return (T("处理中"), ImGuiColors.DalamudGrey);
            if (plugin.Manifest.ScheduledForDeletion) return (T("待删除"), ImGuiColors.DalamudRed);
            if (plugin.IsBanned) return (T("已被禁用"), ImGuiColors.DalamudRed);
            if (plugin.IsOutdated) return (T("版本不符"), ImGuiColors.DalamudRed);
            if (LoadFailed(plugin) && plugin.CheckPolicy()) return (T("加载失败"), ImGuiColors.DalamudRed);
            if (plugin.State == PluginState.UnloadError) return (T("卸载错误"), ImGuiColors.DalamudRed);
            if (!plugin.IsDev && window.updatedPlugins?.FirstOrDefault(x => x.AffectedPlugin.InternalName == plugin.InternalName) is { } result)
                return result.Status == PluginUpdateStatus.StatusKind.Success ? (T("已更新"), ImGuiColors.HealerGreen) : (T("更新失败"), ImGuiColors.DalamudRed);
            if (row.Update is not null && !plugin.IsDev) return (Updatable, ImGuiColors.DalamudOrange);
            if (!plugin.IsWantedByAnyProfile || !plugin.CheckPolicy()) return (T("已停用"), ImGuiColors.DalamudGrey);
            return plugin.IsLoaded ? (T("已启用"), ImGuiColors.HealerGreen) : (T("未加载"), ImGuiColors.DalamudGrey);
        }
        if (Unusable(row.Remote!)) return (T("不可用"), ImGuiColors.DalamudGrey);
        return Compat.Seen(window, row.Remote!.InternalName) ? ("", default) : (T("新"), ImGuiColors.TankBlue);
    }

    private bool Unusable(RemotePluginManifest manifest)
        => Compat.Outdated(window, manifest) || Compat.Incompatible(window, manifest);

    private void Detail(Row row)
    {
        var manifest = row.Manifest; target = manifest.Name;
        using var id = ImRaii.PushId(row.Key);
        var icon = 64 * Scale;
        ImGui.Image(Icon(row), new Vector2(icon)); ImGui.SameLine();
        using (ImRaii.Group())
        {
            // 字号只在标题这一行放大，画完立即还原。
            ImGui.SetWindowFontScale(1.25f); ImGui.TextWrapped(manifest.Name); ImGui.SetWindowFontScale(1);
            var testing = row.Local?.IsTesting ?? Manager.UseTesting(row.Remote!);
            var version = row.Local is not null ? row.Local.EffectiveVersion : testing ? row.Remote!.TestingAssemblyVersion : row.Remote!.AssemblyVersion;
            Grey($"{manifest.Author}  ·  v{version}" + (row.Local is null && row.Remote!.IsTestingExclusive ? T("（仅限测试版）") : testing ? T("（测试版）") : ""));
            if (manifest.DownloadCount > 0 && row.Local is not { IsDev: true }) Grey(F($"{manifest.DownloadCount:N0} 次下载"));
        }
        if (Config.DoPluginTest && !(row.Local?.IsTesting ?? false) && row.Remote is { IsAvailableForTesting: true, IsTestingExclusive: false }) Grey(T("有测试版，右键列表里的这一项可以选择"));
        if (row.Local is { disposed: true }) { ImGuiHelpers.ScaledDummy(4); Grey(T("正在处理这个插件，稍等一下……")); return; }
        if (Problem(row) is { } problem)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.ErrorForeground)) ImGui.TextWrapped(problem);
            if (row.Local is { } broken && (LoadFailed(broken) || broken.State == PluginState.UnloadError) && ImGui.SmallButton(T("查看日志"))) Service<DalamudInterface>.Get().OpenLogWindow();
        }
        ImGuiHelpers.ScaledDummy(4);
        if (row.Local is { } local) InstalledActions(local, row.Update); else AvailableActions(row.Remote!);
        ImGuiHelpers.ScaledDummy(2); ImGui.Separator(); ImGuiHelpers.ScaledDummy(2);

        var text = string.IsNullOrWhiteSpace(manifest.Description) ? manifest.Punchline : manifest.Description;
        if (!string.IsNullOrWhiteSpace(text)) ImGui.TextWrapped(text);
        Pictures(row);
        if (row.Local is { IsLoaded: true } running) Commands(running);
        if (row.Update is { } update && row.Local is { IsDev: false }) Changelog(F($"新版 v{update.EffectiveVersion} 的更新内容"), update.UseTesting ? update.UpdateManifest.TestingChangelog : update.UpdateManifest.Changelog);
        // 仓库清单里只有最新版的日志；有更新可装时它不属于当前版本，这里就不显示。
        else if (row.Local is not null) Changelog(T("当前版本的更新内容"), row.Local.IsTesting ? row.Remote?.TestingChangelog : row.Remote?.Changelog);
        else Changelog(T("最新版本的更新内容"), Manager.UseTesting(row.Remote!) ? row.Remote!.TestingChangelog : row.Remote!.Changelog);
        Source(row);
    }

    private static void Grey(string text) { using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey3)) ImGui.TextWrapped(text); }

    private string? Problem(Row row)
    {
        if (row.Local is not { } plugin)
        {
            if (Compat.Incompatible(window, row.Remote!)) return T("需要更新的卫月版本，请重启游戏后再试。");
            return Unusable(row.Remote!) ? T("插件还没有适配当前的卫月版本，请等作者更新。") : null;
        }
        if (plugin.IsBanned) return (string.IsNullOrEmpty(plugin.BanReason) ? T("此插件因不兼容被自动禁用。") : F($"此插件被自动禁用：{plugin.BanReason}")) + (row.Update is null ? T("请等作者更新。") : T("可以更新到新版。"));
        if (plugin.IsOutdated) return F($"插件的 API 版本是 {plugin.Manifest.DalamudApiLevel}，卫月是 {PluginManager.DalamudApiLevel}，无法加载。") + (row.Update is null ? T("请等作者更新。") : T("请更新插件。"));
        // 安全模式下所有插件都不允许加载，顶部已经说明，不逐个报成被禁止。
        if (Manager.SafeMode) return null;
        if (!plugin.CheckPolicy()) return T("这类插件已被手动禁止加载。");
        if (LoadFailed(plugin)) return T("插件加载失败，原因见日志。");
        return plugin.State == PluginState.UnloadError ? T("插件卸载失败，请重启游戏。") : null;
    }

    private void InstalledActions(LocalPlugin plugin, AvailablePluginUpdate? update)
    {
        if (update is not null && !plugin.IsDev)
        {
            using (ImRaii.Disabled(!CatalogReady || window.AnyOperationInProgress))
            {
                var caption = CatalogReady ? F($"更新到 v{update.EffectiveVersion}") : T("等待插件列表刷新");
                if (ImGui.Button(caption, new Vector2(Math.Max(160 * ImGuiHelpers.GlobalScale, ImGuiHelpers.GetButtonSize(caption).X), 0))) _ = window.UpdateSinglePlugin(update);
            }
        }
        window.DrawPluginControlButton(plugin, update);
        // 删除按钮以 SameLine 开头，所以由主页按钮起头另占一行。
        Homepage(plugin.Manifest.RepoUrl);
        Compat.DeleteButton(window, plugin);
        if (plugin is not LocalDevPlugin dev) return;
        DevSwitches(dev);
        Compat.Issues(window, dev);
    }

    // 开发版插件的三个开关。原版是只有图标的红绿按钮，要逐个悬停才知道是什么，也看不出红色是“关”还是“出错”；
    // 这里写上名字，开着时用游戏的金环样式。
    private static void DevSwitches(LocalDevPlugin plugin)
    {
        var manual = Service<ProfileManager>.Get().IsInDefaultProfile(plugin.EffectiveWorkingPluginId);
        using (ImRaii.Disabled(!manual))
            if (Switch(FontAwesomeIcon.PowerOff, T("启动时加载"), plugin.StartOnBoot, manual ? T("启动游戏时自动加载这个插件") : T("这个插件在合集里，由合集决定是否加载"))) { plugin.StartOnBoot = !plugin.StartOnBoot; Config.QueueSave(); }
        Short.Flow(SwitchWidth(T("自动重载")), 14 * ImGuiHelpers.GlobalScale);
        if (Switch(FontAwesomeIcon.SyncAlt, T("自动重载"), plugin.AutomaticReload, T("插件文件更新后自动重新加载"))) { plugin.AutomaticReload = !plugin.AutomaticReload; Config.QueueSave(); }
        Short.Flow(SwitchWidth(T("报错提醒")), 14 * ImGuiHelpers.GlobalScale);
        if (Switch(FontAwesomeIcon.Bolt, T("报错提醒"), plugin.NotifyForErrors, T("插件出错时弹出卫月通知"))) { plugin.NotifyForErrors = !plugin.NotifyForErrors; Config.QueueSave(); }
    }

    private static float SwitchWidth(string name) => ImGui.GetFrameHeight() + 8 * ImGuiHelpers.GlobalScale + ImGui.CalcTextSize(name).X;

    private static bool Switch(FontAwesomeIcon icon, string name, bool on, string about)
    {
        // 皮肤把绿色底的图标按钮画成“已开启”；没开皮肤时它就是普通的绿色按钮。
        Vector4? color = on ? new(.36f, .72f, .36f, 1) : null;
        var pressed = ImGuiComponents.IconButton("dev" + name, icon, color, color, color);
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.SameLine(0, 2 * ImGuiHelpers.GlobalScale); ImGui.AlignTextToFramePadding(); ImGui.Text(name);
        // 点名字也算，和复选框一样。
        pressed |= ImGui.IsItemClicked(); hovered |= ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        if (hovered) ImGui.SetTooltip(about + (on ? T("（已开启）") : T("（已关闭）")));
        return pressed;
    }

    private void AvailableActions(RemotePluginManifest manifest)
    {
        var testing = Manager.UseTesting(manifest);
        var idle = window.updateStatus != Status.InProgress && window.installStatus != Status.InProgress;
        using (ImRaii.Disabled(Manager.SafeMode || !idle || !CatalogReady || Unusable(manifest)))
        {
            var caption = Manager.SafeMode ? T("安全模式下无法安装") : CatalogReady ? T("安装") : T("等待插件列表刷新");
            if (ImGui.Button(caption, new Vector2(Math.Max(160 * ImGuiHelpers.GlobalScale, ImGuiHelpers.GetButtonSize(caption).X), 0))) window.StartInstall(manifest, testing);
        }
        Homepage(manifest.RepoUrl);
        if (manifest.AcceptsFeedback && !Unusable(manifest)) { ImGui.SameLine(); window.DrawSendFeedbackButton(manifest, false, true); }
    }

    private static void Homepage(string? url)
    {
        // 与原版相同，只放行 https 链接。
        using (ImRaii.Disabled(url?.StartsWith("https://", StringComparison.Ordinal) != true)) if (ImGui.Button(T("插件主页"))) Dalamud.Utility.Util.OpenLink(url!);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(url!);
    }

    private void Pictures(Row row)
    {
        var images = Compat.Images(window.imageCache, row.Local, row.Manifest).Where(x => x is not null).ToArray();
        if (images.Length == 0) return;
        ImGuiHelpers.ScaledDummy(4);
        picture = Math.Clamp(picture, 0, images.Length - 1);
        var image = images[picture]!; var width = Math.Min(ImGui.GetContentRegionAvail().X, image.Width * Scale);
        ImGui.Image(image.Handle, new Vector2(width, width * image.Height / image.Width));
        if (ImGui.IsItemHovered()) { ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); ImGui.SetTooltip(T("点击查看原图")); }
        if (ImGui.IsItemClicked()) ImGui.OpenPopup("##picture");
        using (var popup = ImRaii.Popup("##picture")) if (popup)
        {
            var fit = Math.Min(1, Math.Min(ImGuiHelpers.MainViewport.Size.X * .9f / image.Width, ImGuiHelpers.MainViewport.Size.Y * .85f / image.Height));
            ImGui.Image(image.Handle, new Vector2(image.Width, image.Height) * fit);
            if (ImGui.IsItemClicked()) ImGui.CloseCurrentPopup();
        }
        if (images.Length == 1) return;
        if (ImGui.SmallButton(T("上一张"))) picture = (picture + images.Length - 1) % images.Length;
        ImGui.SameLine(); if (ImGui.SmallButton(T("下一张"))) picture = (picture + 1) % images.Length;
        ImGui.SameLine(); ImGui.TextColored(ImGuiColors.DalamudGrey, $"{picture + 1} / {images.Length}");
    }

    // 刚复制过的内容，按钮上短暂显示“已复制”
    private string? copied;
    private long copiedAt;

    private void Copy(string label, string text)
    {
        using var id = ImRaii.PushId(text);
        var done = copied == text && Environment.TickCount64 - copiedAt < 1500;
        // 宽度按原来的字算，变成“已复制”时按钮不会缩一下
        var width = ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Copy, label); var room = ImGui.GetContentRegionAvail().X;
        // 参数多的命令会比这一栏还宽。按钮上截短，悬停能看到完整的，复制的也是完整的。
        if (width > room) { while (label.Length > 1 && ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Copy, label + "…") > room) label = label[..^1]; label += "…"; width = room; }
        if (ImGuiComponents.IconButtonWithText(done ? FontAwesomeIcon.Check : FontAwesomeIcon.Copy, done ? T("已复制") : label, size: new Vector2(width, 0))) { ImGui.SetClipboardText(text); copied = text; copiedAt = Environment.TickCount64; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("点一下复制") + "\n" + text);
    }

    private void Commands(LocalPlugin plugin)
    {
        var commands = Service<CommandManager>.Get();
        var own = commands.Commands.Where(x => x.Value is { ShowInHelp: true } && commands.GetHandlerAssemblyName(x.Key, x.Value) == plugin.InternalName).OrderBy(x => x.Value.DisplayOrder).ThenBy(x => x.Key).ToList();
        if (own.Count == 0) return;
        Heading(T("命令"));
        // 主命令各有自己的按钮，说明里再提到时不重复给
        var seen = own.Select(x => x.Key).ToHashSet();
        foreach (var (name, info) in own)
        {
            Copy(name, name); var first = true;
            foreach (var line in CommandHelp.Read(name, info.HelpMessage, seen))
            {
                if (line.Own && line.Copies.Count > 0) ImGuiHelpers.ScaledDummy(3);
                for (var i = 0; i < line.Copies.Count; i++)
                {
                    // 从一段话里找出来的几条排成一行，第一段的接在主命令后面
                    if (i > 0 || (first && !line.Own)) Short.Flow(ImGuiComponents.GetIconButtonWithTextWidth(FontAwesomeIcon.Copy, line.Copies[i]), ImGui.GetStyle().ItemSpacing.X);
                    Copy(line.Copies[i], line.Copies[i]);
                }
                if (line.Text.Length > 0) ImGui.TextWrapped(line.Text);
                first = false;
            }
            ImGuiHelpers.ScaledDummy(6);
        }
    }

    private static void Heading(string text) { ImGuiHelpers.ScaledDummy(6); ImGui.TextColored(ImGuiColors.DalamudOrange, text); ImGui.Separator(); }

    private static void Changelog(string title, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Heading(title); ImGui.TextWrapped(text);
    }

    private void Source(Row row)
    {
        ImGuiHelpers.ScaledDummy(6);
        var source = row.Local is { IsDev: true } dev ? dev.DllFile.FullName : Compat.Repo(row.Local?.Manifest.InstalledFromUrl ?? row.Remote!.SourceRepo.PluginMasterUrl);
        Grey(F($"来源：{source}"));
        Copy(T("复制来源"), source);
    }

    private void Footer()
    {
        ImGui.Separator();
        window.DrawUpdatePluginsButton(); ImGui.SameLine();
        using (ImRaii.Disabled(!Manager.ReposReady || window.AnyOperationInProgress)) if (ImGui.Button(Manager.ReposReady ? T("刷新列表") : T("正在刷新……"))) Manager.ReloadAllReposAsync();
        if (window.hasDevPlugins || Config.DevPluginLoadLocations.Count > 0) { ImGui.SameLine(); if (ImGui.Button(T("扫描开发版插件"))) Manager.ScanDevPluginsAsync(); }
        var settings = ImGuiHelpers.GetButtonSize(T("卫月设置")).X; var close = ImGuiHelpers.GetButtonSize(T("关闭")).X;
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - settings - close - ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.Button(T("卫月设置"))) Service<DalamudInterface>.Get().OpenSettings();
        ImGui.SameLine();
        if (ImGui.Button(T("关闭"))) window.IsOpen = false;
    }
}
