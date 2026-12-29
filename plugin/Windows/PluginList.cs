using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace EorzeaUi.Windows;

// 安装器中间的紧凑列表。picked 在点了某个插件时调用。
internal sealed class PluginList(IInstallerList list, IInstallerRepos repos, IPluginActions actions, PluginImageCache images, Action picked)
{
    private static string Updatable => T("可更新");
    private string? selected;
    private bool scrollToTop;
    private HashSet<(string, bool)>? running;

    private static float Scale => ImGuiHelpers.GlobalScale;
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();

    public List<InstallerRow> Rows(bool grouped)
    {
        var rows = list.Rows(grouped);
        if (list.ByState) rows = ByRunning(rows);
        // 没有版本号的清单无法安装，原版也不显示。
        rows = rows.Where(row => row.Local is not null || (Manager.UseTesting(row.Remote!) ? row.Remote!.TestingAssemblyVersion : row.Remote!.AssemblyVersion) is not null);
        // 用户勾选了按仓库分组才分组
        return grouped ? [.. repos.Order(rows.GroupBy(row => row.Repo)).SelectMany(x => x)] : [.. rows];
    }

    // 选中的那一项；它不在列表里了就选第一项
    public InstallerRow Current(List<InstallerRow> rows)
    {
        var row = rows[Math.Max(0, rows.FindIndex(row => row.Key == selected))];
        selected = row.Key;
        return row;
    }

    // 下一次画的时候回到顶上
    public void Rewind() => scrollToTop = true;

    // 卫月在插件还没启动完时就按“启用状态”排好了序，启动完也不重排，刚装好或刚启用的插件会一直留在最底下。
    // 所以每次按当前状态排，同样状态的按名称排。正在安装、更新或启停时先不动，免得列表在手底下跳来跳去；
    // 第一次显示除外，本插件自己刚装好时，安装那一步还没结束。
    private IEnumerable<InstallerRow> ByRunning(IEnumerable<InstallerRow> rows)
    {
        static (string, bool) Id(LocalPlugin plugin) => (plugin.InternalName, plugin.IsDev);
        if (running is null || !actions.Busy) running = [.. list.Installed.Where(plugin => plugin.IsLoaded).Select(Id)];
        return rows.OrderByDescending(row => Config.PinnedPluginInternalName.Contains(row.Manifest.InternalName)).ThenByDescending(row => running.Contains(Id(row.Local!))).ThenBy(row => row.Manifest.Name, StringComparer.CurrentCulture);
    }

    public void Draw(List<InstallerRow> rows, bool grouped)
    {
        if (scrollToTop) { ImGui.SetScrollY(0); scrollToTop = false; }
        string? repo = null;
        foreach (var row in rows)
        {
            if (grouped && row.Repo != repo)
            {
                repo = row.Repo;
                RepoHeader(repo, repos.Folded(repo), rows.Count(x => x.Repo == repo));
            }
            if (grouped && repos.Folded(row.Repo)) continue;
            Item(row);
        }
        repos.DrawMenu();
    }

    // 分组标题是插件的来源仓库。只写网址的一小段看不出是什么，所以写成“来自谁”，右边写有几个插件。
    private void RepoHeader(string repo, bool collapsed, int count)
    {
        var line = ImGui.GetTextLineHeight();
        if (ImGui.Selectable("##repo" + repo, false, ImGuiSelectableFlags.None, new Vector2(0, line * 1.4f))) repos.Fold(repo, !collapsed);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip((repo == RepoNames.Dev ? T("从本机文件夹加载，不是从仓库安装的") : F($"这些插件是从这个仓库安装或下载的：\n{repo}") + "\n\n" + (collapsed ? T("点一下展开") : T("点一下收起")) + (repos.HasMenu ? "\n" + T("右键有更多操作") : "")) + "\n\n" + T("不想分组可以在右上角“筛选”里关掉"));
        if (repos.HasMenu && ImGui.IsItemClicked(ImGuiMouseButton.Right)) repos.OpenMenu(repo);
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax(); var draw = ImGui.GetWindowDrawList();
        var ink = ImGui.GetColorU32(ImGuiColors.DalamudOrange); Vector2 at = new(min.X + line * .6f, (min.Y + max.Y) * .5f);
        ImGuiP.RenderArrow(draw, at - new Vector2(line * .5f), ink, collapsed ? ImGuiDir.Right : ImGuiDir.Down, 1);
        var tail = count.ToString(); var width = ImGui.CalcTextSize(tail).X + 5 * Scale;
        draw.AddText(new(max.X - width, at.Y - line * .5f), ImGui.GetColorU32(ImGuiColors.DalamudGrey), tail);
        Short.Draw(draw, new(min.X + line * 1.3f, at.Y - line * .5f), max.X - width - 6 * Scale, repo == RepoNames.Dev ? T("本机的开发版") : F($"来自 {RepoNames.Of(repo)}"), ink);
        ImGui.Separator();
    }

    private void Item(InstallerRow row)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight() * 2 + 18 * Scale);
        // 只画看得见的行：图标是在绘制时才下载的，全画会一次请求几百张。
        if (!ImGui.IsRectVisible(size)) { ImGui.Dummy(size); return; }
        using var id = ImRaii.PushId(row.Key);
        if (ImGui.Selectable("##row", selected == row.Key, ImGuiSelectableFlags.None, size)) 
        {
            selected = row.Key; picked();
            // 只有点过的才算看过；自动选中的第一项仍保留“新”标记。
            if (!actions.Seen(row.Manifest.InternalName)) actions.MarkSeen(row);
        }
        // 右键也选中这一行，右侧详情和菜单说的才是同一个插件
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) { selected = row.Key; picked(); }
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        actions.DrawMenu(row);

        var draw = ImGui.GetWindowDrawList(); var pad = 5 * Scale; var side = max.Y - min.Y - pad * 2;
        var (state, color) = State(row);
        var dim = row.Local is { State: not PluginState.Loaded } ? .5f : 1;
        draw.AddImage(Icon(images, row), min + new Vector2(pad), min + new Vector2(pad + side), Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, dim)));
        // 名称和简介靠拢、行与行拉开，才看得出两行字属于同一个插件。
        var line = ImGui.GetTextLineHeight(); var top = (min.Y + max.Y) * .5f - line - Scale;
        var left = min.X + side + pad * 3; var fresh = state == Updatable;
        var right = max.X - pad - (fresh ? Nav.BadgeWidth(state) : ImGui.CalcTextSize(state).X);
        if (fresh) Nav.Badge(draw, new(max.X - pad, top + line * .5f), state); else draw.AddText(new(right, top), ImGui.GetColorU32(color), state);
        Short.Draw(draw, new(left, top), right - pad, row.Manifest.Name, ImGui.GetColorU32(ImGuiCol.Text));
        var marks = (row.Local is not null && Config.PinnedPluginInternalName.Contains(row.Manifest.InternalName) ? T("置顶 · ") : "") + (row.Local is not null && Config.FavoritePluginInternalName.Contains(row.Manifest.InternalName) ? T("收藏 · ") : "");
        Short.Draw(draw, new(left, top + line + 2 * Scale), max.X - pad, marks + Summary(row.Manifest), ImGui.GetColorU32(ImGuiColors.DalamudGrey3));
    }

    private static string Summary(IPluginManifest manifest)
        => !string.IsNullOrWhiteSpace(manifest.Punchline) ? manifest.Punchline.ReplaceLineEndings(" ") : manifest.Description?.Split('\r', '\n')[0] ?? "";

    internal static ImTextureID Icon(PluginImageCache images, InstallerRow row)
        => (Compat.Icon(images, row.Local, row.Manifest) ?? images.DefaultIcon).Handle;

    private (string Text, Vector4 Color) State(InstallerRow row)
    {
        if (row.Local is { } plugin)
        {
            // 更新时旧的那份先被释放，新的还没装好，这时再问它的状态会报错
            if (plugin.disposed) return (T("处理中"), ImGuiColors.DalamudGrey);
            if (plugin.Manifest.ScheduledForDeletion) return (T("待删除"), ImGuiColors.DalamudRed);
            if (plugin.IsBanned) return (T("已被禁用"), ImGuiColors.DalamudRed);
            if (plugin.IsOutdated) return (T("版本不符"), ImGuiColors.DalamudRed);
            if (row.LoadFailed && plugin.CheckPolicy()) return (T("加载失败"), ImGuiColors.DalamudRed);
            if (plugin.State == PluginState.UnloadError) return (T("卸载错误"), ImGuiColors.DalamudRed);
            if (!plugin.IsDev && actions.Updated(plugin) is { } done)
                return done ? (T("已更新"), ImGuiColors.HealerGreen) : (T("更新失败"), ImGuiColors.DalamudRed);
            if (row.Update is not null && !plugin.IsDev) return (Updatable, ImGuiColors.DalamudOrange);
            if (!plugin.IsWantedByAnyProfile || !plugin.CheckPolicy()) return (T("已停用"), ImGuiColors.DalamudGrey);
            return plugin.IsLoaded ? (T("已启用"), ImGuiColors.HealerGreen) : (T("未加载"), ImGuiColors.DalamudGrey);
        }
        if (actions.Unusable(row.Remote!)) return (T("不可用"), ImGuiColors.DalamudGrey);
        return actions.Seen(row.Remote!.InternalName) ? ("", default) : (T("新"), ImGuiColors.TankBlue);
    }
}
