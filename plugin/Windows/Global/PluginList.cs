using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace EorzeaUi.Windows;

// 安装器中间的列表。每行左边是图标、名字、版本和简介，右边直接放这个插件能做的事，不用先点开。
internal sealed class PluginList(IInstallerList list, IPluginActions actions, PluginImageCache images, GameArt art, Options options)
{
    private readonly HashSet<string> folded = [];
    private string? selected;
    private bool scrollToTop;
    private HashSet<(string, bool)>? running;

    private static float Scale => GameArt.Scale;

    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();

    private float RowHeight => MathF.Round(Math.Max((options.Compact ? 46 : 62) * Scale, ImGui.GetTextLineHeight() * 2 + (options.Compact ? 8 : 18) * Scale));

    public List<InstallerRow> Rows(bool grouped)
    {
        var rows = list.Rows();
        if (list.ByState) rows = ByRunning(rows);
        // 没有版本号的清单无法安装，原版也不显示。
        rows = rows.Where(row => row.Local is not null || Version(row) is not null);
        if (!grouped) return [.. rows];
        // 本机的开发版排最前，然后是卫月自带的仓库
        return [.. rows.GroupBy(row => row.Repo)
            .OrderBy(x => x.Key == RepoNames.Dev ? 0 : x.Key == Compat.DefaultRepo ? 1 : 2)
            .ThenBy(x => RepoNames.Of(x.Key), StringComparer.OrdinalIgnoreCase)
            .SelectMany(x => x)];
    }

    // 点开的那一个。它不在列表里了（换了页、被搜索滤掉、刚删除）就当作没点开
    public InstallerRow? Current(List<InstallerRow> rows)
    {
        var at = rows.FindIndex(row => row.Key == selected);
        return at < 0 ? null : rows[at];
    }

    public void Close() => selected = null;

    // 下一次画的时候回到顶上
    public void Rewind() => scrollToTop = true;

    // 卫月在插件还没启动完时就按“启用状态”排好了序，启动完也不重排，刚装好或刚启用的插件会一直留在最底下。
    // 所以每次按当前状态排，同样状态的按名称排。正在安装、更新或启停时先不动，免得列表在手底下跳来跳去；
    // 第一次显示除外，本插件自己刚装好时，安装那一步还没结束。
    private IEnumerable<InstallerRow> ByRunning(IEnumerable<InstallerRow> rows)
    {
        static (string, bool) Id(LocalPlugin plugin) => (plugin.InternalName, plugin.IsDev);
        if (running is null || !actions.Busy) running = [.. list.Installed.Where(plugin => plugin.IsLoaded).Select(Id)];
        return rows.OrderByDescending(row => Config.PinnedPluginInternalName.Contains(row.Manifest.InternalName))
            .ThenByDescending(row => running.Contains(Id(row.Local!)))
            .ThenBy(row => row.Manifest.Name, StringComparer.CurrentCulture);
    }

    public void Draw(List<InstallerRow> rows, bool grouped)
    {
        if (scrollToTop)
        {
            ImGui.SetScrollY(0);
            scrollToTop = false;
        }
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        string? repo = null;
        foreach (var row in rows)
        {
            if (grouped && row.Repo != repo)
            {
                repo = row.Repo;
                RepoHeader(repo, rows);
            }
            if (!grouped || !folded.Contains(row.Repo)) Item(row);
        }
    }

    // 分组标题是插件的来源仓库。只写网址的一小段看不出是什么，所以写成“来自谁”，后面写有几个插件、几个能更新。
    private void RepoHeader(string repo, List<InstallerRow> rows)
    {
        var s = Scale;
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, MathF.Round(ImGui.GetTextLineHeight() + 20 * s));
        if (ImGui.InvisibleButton("##repo" + repo, size) && !folded.Remove(repo)) folded.Add(repo);
        var hovered = ImGui.IsItemHovered();
        var shut = folded.Contains(repo);
        if (hovered)
        {
            ImGui.SetTooltip((repo == RepoNames.Dev ? T("从本机文件夹加载，不是从仓库安装的") : F($"这些插件是从这个仓库安装或下载的：\n{repo}")) + "\n\n" + (shut ? T("点一下展开") : T("点一下收起")));
        }

        var draw = ImGui.GetWindowDrawList();
        var middle = min.Y + size.Y * .5f;
        var top = MathF.Round(middle - ImGui.GetTextLineHeight() * .5f);
        var ink = ImGui.GetColorU32(hovered ? ImGuiColors.DalamudOrange : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var arrow = (shut ? FontAwesomeIcon.ChevronRight : FontAwesomeIcon.ChevronDown).ToIconString();
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * .7f, new Vector2(min.X + 14 * s, middle) - ImGui.CalcTextSize(arrow) * .35f, ink, arrow);
        }

        var members = rows.Where(x => x.Repo == repo).ToList();
        var updates = members.Count(x => x.Update is not null && x.Local is { IsDev: false });
        var count = members.Count.ToString();
        var fresh = updates > 0 ? F($"{updates} 个可更新") : "";
        var tail = ImGui.CalcTextSize(count).X + (fresh.Length > 0 ? ImGui.CalcTextSize(fresh).X + 10 * s : 0) + 40 * s;
        var x = min.X + 24 * s;
        var name = Short.Fit(repo == RepoNames.Dev ? T("本机的开发版") : F($"来自 {RepoNames.Of(repo)}"), min.X + size.X - tail - x);
        void Write(string text, uint color)
        {
            draw.AddText(new(x, top), color, text);
            x += ImGui.CalcTextSize(text).X + 9 * s;
        }
        Write(name, ink);
        Write(count, ImGui.GetColorU32(ImGuiColors.DalamudGrey));
        if (fresh.Length > 0) Write(fresh, ImGui.GetColorU32(ImGuiColors.DalamudOrange));
        if (min.X + size.X - x > 20 * s) GameArt.Rule(draw, x, min.X + size.X - 6 * s, middle);
    }

    private void Item(InstallerRow row)
    {
        var s = Scale;
        var size = new Vector2(ImGui.GetContentRegionAvail().X, RowHeight);
        // 只画看得见的行：图标是在绘制时才下载的，全画会一次请求几百张。
        if (!ImGui.IsRectVisible(size))
        {
            ImGui.Dummy(size);
            return;
        }

        using var id = ImRaii.PushId(row.Key);
        Vector2 min = ImGui.GetCursorScreenPos(), max = min + size;
        var draw = ImGui.GetWindowDrawList();
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(min, max);
        var chosen = selected == row.Key;
        if (chosen || hovered) Back(draw, min + new Vector2(0, s), max - new Vector2(0, s), chosen);

        // 右边的按钮先登记，才能先收到点击；剩下的整块都是“点开详情”
        var right = Act(row, min, max);
        ImGui.SetCursorScreenPos(min);
        if (ImGui.InvisibleButton("##row", new(Math.Max(1, right - min.X - 4 * s), size.Y))) Pick(row);
        actions.DrawMenu(row, open: false);

        var side = (options.Compact ? 34 : 44) * s;
        var icon = new Vector2(min.X + 8 * s, MathF.Round(min.Y + (size.Y - side) * .5f));
        var faint = row.Local is { State: not PluginState.Loaded } || row.Local is null && actions.Unusable(row.Remote!);
        draw.AddImage(Icon(images, row), icon, icon + new Vector2(side), Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, faint ? .5f : 1)));
        Words(row, draw, icon.X + side + 12 * s, right - 10 * s, (min.Y + max.Y) * .5f);

        ImGui.SetCursorScreenPos(min);
        ImGui.Dummy(size);
    }

    private void Back(ImDrawListPtr draw, Vector2 min, Vector2 max, bool chosen)
    {
        // 悬停的底是给一行字高的边栏配的，铺在两行高的条目上太重，减半
        if (art.Skinned) art.NavRow(draw, min, max, chosen, chosen ? 0 : .5f);
        else Nav.Plain(draw, min, max, chosen, false, chosen ? 0 : 1);
    }

    // 再点一次就收起详情
    private void Pick(InstallerRow row)
    {
        selected = selected == row.Key ? null : row.Key;
        if (!actions.Seen(row.Manifest.InternalName)) actions.MarkSeen(row);
    }

    // 从右往左排，返回最左边那个按钮的左边界
    private float Act(InstallerRow row, Vector2 min, Vector2 max)
    {
        var s = Scale;
        var gap = 6 * s;
        var high = ImGui.GetFrameHeight();
        var top = MathF.Round((min.Y + max.Y - high) * .5f);
        var x = max.X - 10 * s;
        Vector2 Place(float width)
        {
            x -= width;
            var at = new Vector2(x, top);
            ImGui.SetCursorScreenPos(at);
            x -= gap;
            return at;
        }

        if (row.Local is not { } plugin)
        {
            var text = T("安装");
            Place(ImGuiHelpers.GetButtonSize(text).X);
            using (ImRaii.Disabled(!actions.CanInstall || !actions.Ready || actions.Unusable(row.Remote!)))
            {
                if (ImGui.Button(text)) actions.Install(row.Remote!);
            }
            return x + gap;
        }

        // 更新时旧的那份先被释放，新的还没装好，这时再问它的状态会报错
        if (plugin.disposed) return x + gap;
        actions.DrawToggle(plugin, row.Update, Place(actions.ToggleSize.X));
        // 列表窄的时候先保住名字，打开和设置可以在详情里点
        if (max.X - min.X >= 380 * s)
        {
            if (actions.Settings(plugin) is { } settings)
            {
                Place(high);
                if (Buttons.Flat("settings", FontAwesomeIcon.Cog, T("打开设置"))) settings();
            }
            if (actions.Main(plugin) is { } open)
            {
                Place(high);
                if (Buttons.Flat("open", FontAwesomeIcon.ArrowUpRightFromSquare, T("打开主界面"))) open();
            }
        }
        if (actions.CanDelete(plugin))
        {
            using var bare = Buttons.Bare();
            actions.DrawDelete(plugin, Place(actions.DeleteSize.X));
        }
        if (row.Update is { } update && !plugin.IsDev)
        {
            var text = T("更新");
            Place(ImGuiHelpers.GetButtonSize(text).X);
            using (ImRaii.Disabled(!actions.Ready || actions.Busy))
            using (Buttons.Main(art))
            {
                if (ImGui.Button(text)) actions.Update(update);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(F($"更新到 v{update.EffectiveVersion}"));
        }
        return x + gap;
    }

    // 第一行是名字、标记和版本，第二行是作者和简介；有问题时第二行写问题
    private void Words(InstallerRow row, ImDrawListPtr draw, float left, float right, float middle)
    {
        var s = Scale;
        if (right - left < 20 * s) return;
        var line = ImGui.GetTextLineHeight();
        var top = MathF.Round(middle - line - 1.5f * s);
        var bottom = MathF.Round(middle + 2.5f * s);
        var soft = ImGui.GetColorU32(ImGuiColors.DalamudGrey3);

        var (mark, color) = Mark(row);
        var marked = mark.Length == 0 ? 0 : ImGui.CalcTextSize(mark).X + 20 * s;
        if (marked > (right - left) * .5f) marked = 0;
        var name = Short.Fit(row.Manifest.Name, right - left - marked);
        draw.AddText(new(left, top), ImGui.GetColorU32(ImGuiCol.Text), name);
        var x = left + ImGui.CalcTextSize(name).X + 8 * s;
        if (marked > 0)
        {
            draw.AddRectFilled(new(x, top - s), new(x + marked - 8 * s, top + line + s), ImGui.GetColorU32(color with { W = .15f }), 4 * s);
            draw.AddText(new(x + 6 * s, top), ImGui.GetColorU32(color), mark);
            x += marked;
        }
        var version = Version(row)?.ToString() ?? "";
        if (x + ImGui.CalcTextSize(version).X <= right)
        {
            draw.AddText(new(x, top), soft, version);
            x += ImGui.CalcTextSize(version).X + 6 * s;
        }
        if (row.Update is { } update && row.Local is { IsDev: false })
        {
            var next = "→ " + update.EffectiveVersion;
            if (x + ImGui.CalcTextSize(next).X <= right) draw.AddText(new(x, top), ImGui.GetColorU32(ImGuiColors.DalamudOrange), next);
        }

        if (Trouble(row) is { } trouble)
        {
            Short.Draw(draw, new(left, bottom), right, trouble, ImGui.GetColorU32(ImGuiColors.ErrorForeground));
            return;
        }
        var author = Short.Fit(row.Manifest.Author ?? "", (right - left) * .4f);
        draw.AddText(new(left, bottom), ImGui.GetColorU32(ImGuiCol.Text), author);
        Short.Draw(draw, new(left + ImGui.CalcTextSize(author).X + 10 * s, bottom), right, Summary(row.Manifest), soft);
    }

    private static string Summary(IPluginManifest manifest)
        => !string.IsNullOrWhiteSpace(manifest.Punchline) ? manifest.Punchline.ReplaceLineEndings(" ") : manifest.Description?.Split('\r', '\n')[0] ?? "";

    private Version? Version(InstallerRow row)
        => row.Local is { } plugin ? plugin.EffectiveVersion : actions.UsesTesting(row.Remote!) ? row.Remote!.TestingAssemblyVersion : row.Remote!.AssemblyVersion;

    internal static ImTextureID Icon(PluginImageCache images, InstallerRow row)
        => (Compat.Icon(images, row.Local, row.Manifest) ?? images.DefaultIcon).Handle;

    // 第二行写出来的问题，开关点不动时在这里就能看到原因
    private string? Trouble(InstallerRow row)
    {
        if (row.Local is not { } plugin) return actions.Unusable(row.Remote!) ? T("还不支持当前的卫月版本") : null;
        if (plugin.disposed) return null;
        if (plugin.IsBanned) return T("已被禁用");
        if (plugin.IsOutdated) return T("版本不符，请等作者更新");
        if (row.LoadFailed && plugin.CheckPolicy()) return T("插件加载失败");
        return plugin.State == PluginState.UnloadError ? T("插件卸载失败，请重启游戏。") : null;
    }

    private (string Text, Vector4 Color) Mark(InstallerRow row)
    {
        if (row.Local is { } plugin)
        {
            if (plugin.disposed) return (T("处理中"), ImGuiColors.DalamudGrey);
            if (plugin.Manifest.ScheduledForDeletion) return (T("待删除"), ImGuiColors.DalamudRed);
            if (!plugin.IsDev && actions.Updated(plugin) is { } done) return done ? (T("已更新"), ImGuiColors.HealerGreen) : (T("更新失败"), ImGuiColors.DalamudRed);
            if (plugin.IsDev) return (T("开发版"), ImGuiColors.DalamudGrey3);
            if (Config.PinnedPluginInternalName.Contains(plugin.Manifest.InternalName)) return (T("置顶"), ImGuiColors.DalamudGrey3);
            if (Config.FavoritePluginInternalName.Contains(plugin.Manifest.InternalName)) return (T("收藏"), ImGuiColors.DalamudOrange);
            return plugin.IsTesting ? (T("测试版"), ImGuiColors.DalamudOrange) : ("", default);
        }
        if (row.Remote!.IsTestingExclusive) return (T("仅限测试版"), ImGuiColors.DalamudOrange);
        return actions.Seen(row.Remote.InternalName) ? ("", default) : (T("新"), ImGuiColors.TankBlue);
    }
}
