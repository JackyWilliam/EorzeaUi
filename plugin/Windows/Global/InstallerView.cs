using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;

namespace EorzeaUi.Windows;

// 国际服的插件安装器，按国服新版安装器的排法重排：左边可以收起的边栏，中间的列表每一行就能开关和更新，
// 点开某个插件时右边才出现详情。数据、安装、更新、启停和弹窗全部交给卫月自己的安装器，不另写一套。
internal sealed class InstallerView
{
    private readonly IInstaller installer;
    private readonly GameArt art;
    private readonly Options options;
    private readonly Heading heading;
    private readonly Action save;
    private readonly InstallerSidebar side;
    private readonly WaitDialog wait;
    private readonly PluginList plugins;
    private readonly PluginDetail detail;
    private bool typeAgain;
    private float updateWidth;
    private float shown;

    public InstallerView(IInstaller installer, InstallerKit kit)
    {
        this.installer = installer;
        (art, options, heading, save) = (kit.Art, kit.Options, kit.Heading, kit.Save);
        side = new(installer.Pages, art, kit.Quick, options, save);
        wait = new(installer.Progress, art);
        plugins = new(installer.List, installer.Actions, installer.Images, art, options);
        detail = new(installer.Actions, installer.Images, art, heading);
    }

    private static float Scale => ImGuiHelpers.GlobalScale;

    private IInstallerPages Pages => installer.Pages;

    private IInstallerList Filter => installer.List;

    public void Draw() => installer.Frame(Contents);

    private void Contents()
    {
        // 列表要先算好：右边有没有详情，决定左边的边栏放不放得下
        if (Pages.TakeChange())
        {
            plugins.Rewind();
            plugins.Close();
        }
        var look = Pages.Look;
        var rows = look.IsList && installer.Ready && Pages.Valid ? plugins.Rows(options.Grouped) : [];
        var picked = plugins.Current(rows);
        shown = Motion.Step(shown, picked is not null, .14f, .1f);

        var room = ImGui.GetContentRegionAvail().X;
        var width = side.Width(tight: picked is not null && room < 900 * GameArt.Scale);
        // 边栏的底一直铺到窗口边上，和正文之间只隔一道刻痕
        var draw = ImGui.GetWindowDrawList();
        Vector2 from = ImGui.GetCursorScreenPos(), to = new(from.X + width, from.Y + ImGui.GetContentRegionAvail().Y);
        var pad = ImGui.GetStyle().WindowPadding;
        draw.PushClipRect(from - pad, to + pad, false);
        draw.AddRectFilled(from - pad with { Y = 2 * Scale }, to + new Vector2(0, pad.Y), ImGui.GetColorU32(new Vector4(0, 0, 0, .05f)));
        if (art.Skinned) art.Groove(draw, to.X, from.Y - 2 * Scale, to.Y + pad.Y);
        draw.PopClipRect();

        using (var bar = ImRaii.Child("##side", new Vector2(width - 6 * Scale, 0), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (bar) side.Draw(plugins.Close);
        }
        ImGui.SameLine(0, 6 * Scale + 10 * Scale);
        using (var body = ImRaii.Child("##body", Vector2.Zero, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (body) Body(look, rows, picked);
        }

        installer.DrawPopups();
        wait.Draw(detail.Shown);
    }

    private void Body(PageLook look, List<InstallerRow> rows, InstallerRow? picked)
    {
        var s = GameArt.Scale;
        var room = ImGui.GetContentRegionAvail().X;
        if (picked is not { } row)
        {
            Page(look, rows);
            return;
        }

        // 两栏放不下时，详情占满右侧，用“返回列表”回去
        if (room < 620 * s)
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ArrowLeft, T("返回列表"))) plugins.Close();
            Detail(row, Vector2.Zero, closable: false);
            return;
        }

        var width = MathF.Floor(Math.Clamp(room * .42f, 310 * s, 480 * s));
        using (var page = ImRaii.Child("##page", new Vector2(room - width - 14 * s, 0), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (page) Page(look, rows);
        }
        ImGui.SameLine(0, 14 * s);
        var at = ImGui.GetCursorScreenPos();
        if (art.Skinned) art.Groove(ImGui.GetWindowDrawList(), at.X - 7 * s, at.Y, at.Y + ImGui.GetContentRegionAvail().Y);
        Detail(row, new(width, 0), closable: true);
    }

    // 每个插件各用一个子窗口，滚到哪里才会分开记
    private void Detail(InstallerRow row, Vector2 size, bool closable)
    {
        using var fade = ImRaii.PushStyle(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * Motion.Ease(shown));
        using var page = ImRaii.Child("##detail" + row.Key, size, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if ((bool)page && detail.Draw(row, closable)) plugins.Close();
    }

    private void Page(PageLook look, List<InstallerRow> rows)
    {
        Title(look, rows.Count);
        Toolbar(look.Search);
        Notices();
        if (!Pages.Valid) return;

        // 这几页本来就不是插件列表，沿用卫月原来的内容
        using var content = ImRaii.Child(look.IsList ? "##list" : "##page", Vector2.Zero, false);
        if (!content) return;
        if (!look.IsList) Pages.DrawPage();
        else if (rows.Count > 0) plugins.Draw(rows, options.Grouped);
        else if (installer.Ready) Empty();
    }

    // 页名和数量在左边，这一页能做的事在右边
    private void Title(PageLook look, int count)
    {
        var start = ImGui.GetCursorPos();
        var end = ImGui.GetWindowContentRegionMax().X;
        var side = ImGui.GetFrameHeight();
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var tools = installer.Tools;

        end -= side;
        ImGui.SetCursorPos(new(end, start.Y));
        using (ImRaii.Disabled(tools.Refreshing || installer.Actions.Busy))
        {
            if (Buttons.Flat("refresh", FontAwesomeIcon.Sync, tools.Refreshing ? T("正在刷新……") : T("刷新仓库并检查更新"))) tools.Refresh();
        }

        if (Pages.Group == Group.DevTools)
        {
            var scan = ImGuiHelpers.GetButtonSize(T("扫描开发版插件")).X;
            end -= scan + gap;
            ImGui.SetCursorPos(new(end, start.Y));
            if (ImGui.Button(T("扫描开发版插件"))) tools.ScanDevPlugins();
        }
        else if (look.IsList && tools.OffersUpdateAll)
        {
            // 按钮上的字由卫月定，随更新的进度变，所以按上一帧的宽度靠右放
            end -= updateWidth + gap;
            ImGui.SetCursorPos(new(end, start.Y));
            using (Buttons.Main(art)) tools.DrawUpdateAll();
            updateWidth = ImGui.GetItemRectSize().X;
        }

        ImGui.SetCursorPos(start + new Vector2(0, MathF.Round((side - Heading.Size) * .5f)));
        var number = look.IsList && installer.Ready ? count.ToString() : "";
        heading.Line(look.Title, end - start.X - gap * 2 - ImGui.CalcTextSize(number).X);
        if (number.Length > 0)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosY(start.Y + (side - ImGui.GetTextLineHeight()) * .5f + Scale);
            ImGui.TextColored(ImGuiColors.DalamudGrey3, number);
        }
        ImGui.SetCursorPos(start + new Vector2(0, side + ImGui.GetStyle().ItemSpacing.Y));
    }

    private void Toolbar(SearchBar bar)
    {
        if (bar == SearchBar.Hidden) return;
        var plain = bar == SearchBar.Log;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var side = ImGui.GetFrameHeight();
        var sort = Room(118) * Scale;
        var width = ImGui.GetContentRegionAvail().X - (plain ? 0 : sort + side * 2 + gap * 3);
        Search(plain ? T("搜索日志") : T("搜索插件名称、作者或简介"), width);
        if (plain) return;

        ImGui.SameLine();
        Filter.DrawSort(sort);

        ImGui.SameLine();
        if (Buttons.Round("filter", FontAwesomeIcon.Filter, Filter.Filtered, Filter.Filtered ? T("筛选中") : T("筛选"))) ImGui.OpenPopup("##filter");
        using (var popup = ImRaii.Popup("##filter", ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (popup) Filter.DrawFilter();
        }

        ImGui.SameLine();
        if (Buttons.Round("group", FontAwesomeIcon.LayerGroup, options.Grouped, T("按来源仓库分组")))
        {
            options.Grouped = !options.Grouped;
            save();
        }
    }

    private void Search(string hint, float width)
    {
        var text = Filter.Search;
        var clear = text.Length > 0 ? ClearButton(width) : null;
        // 清空之后接着能打字，不用再点一次输入框
        if (typeAgain)
        {
            ImGui.SetKeyboardFocusHere();
            typeAgain = false;
        }
        ImGui.SetNextItemWidth(width);
        var changed = ImGui.InputTextWithHint("##search", hint, ref text, 256, ImGuiInputTextFlags.AutoSelectAll);
        if (ImGui.IsItemActive() && ImGui.IsKeyPressed(ImGuiKey.Escape)) Filter.ClearSearch();
        else if (changed) Filter.Search = text;
        clear?.Invoke();
    }

    // 搜索框右端的小叉。点击区要赶在输入框之前放：ImGui 里先放的先收到点击，反过来点叉就成了点进输入框。
    // 图案要等输入框画完才能画上去，所以交给调用方在后面执行。
    private Action ClearButton(float width)
    {
        var from = ImGui.GetCursorScreenPos();
        var side = ImGui.GetFrameHeight();
        var corner = from + new Vector2(width - side, 0);
        ImGui.SetCursorScreenPos(corner);
        var pressed = ImGui.InvisibleButton("##clear", new Vector2(side));
        bool hovered = ImGui.IsItemHovered(), held = ImGui.IsItemActive();
        if (hovered) ImGui.SetTooltip(T("清空"));
        ImGui.SetCursorScreenPos(from);
        return () =>
        {
            var draw = ImGui.GetWindowDrawList();
            var max = ImGui.GetItemRectMax();
            // 字太长会伸到叉的下面，把那一截底子重画一遍盖住
            if (ImGui.CalcTextSize(Filter.Search).X > width - side - ImGui.GetStyle().FramePadding.X)
            {
                var typing = ImGui.IsItemActive();
                draw.PushClipRect(corner, max, true);
                art.Field(draw, from, max, false, typing, false);
                draw.PopClipRect();
            }
            art.Close(draw, corner + new Vector2(side * .5f), 18 * Scale, held, hovered);
            if (!pressed) return;
            Filter.ClearSearch();
            typeAgain = true;
        };
    }

    // 列表上方的提示条，都不挡住下面已经能用的内容
    private void Notices()
    {
        if (!installer.Ready) Notice.Draw(Notice.Tone.Info, T("正在加载插件……"));
        if (Service<PluginManager>.Get().SafeMode) Notice.Draw(Notice.Tone.Warning, T("安全模式：没有加载任何插件，可以在这里删除出问题的插件，然后重启游戏。"));
        if (installer.NewDalamud is { } version) Notice.Draw(Notice.Tone.Warning, F($"卫月有新版本 {version}，重启游戏后生效。"));
        var failed = installer.Tools.FailedRepos;
        if (failed.Count == 0) return;
        if (Notice.Draw(Notice.Tone.Error, F($"{failed.Count} 个仓库刷新失败"), T("重试"), string.Join("\n", failed))) installer.Tools.Refresh();
    }

    private void Empty()
    {
        var text = Filter.Search.Length > 0 ? F($"没有找到和“{Filter.Search}”有关的插件") : Pages.Category switch
        {
            Category.UpdateablePlugins => T("所有插件都是最新版"),
            Category.FavoritePlugins => T("还没有收藏，右键列表里的插件可以收藏"),
            Category.IsTesting => T("没有接收测试版的插件，可以在插件右键菜单里开启"),
            Category.DevInstalled => T("没有开发版插件，可以在设置里添加"),
            _ => Pages.Group == Group.Installed ? T("没有符合条件的已安装插件") : T("没有找到符合条件的插件"),
        };
        var s = GameArt.Scale;
        var middle = ImGui.GetCursorScreenPos() + new Vector2(ImGui.GetContentRegionAvail().X * .5f, Math.Max(50 * s, ImGui.GetContentRegionAvail().Y * .28f));
        art.Symbol(ImGui.GetWindowDrawList(), Filter.Search.Length > 0 ? FontAwesomeIcon.Search : FontAwesomeIcon.BoxOpen, middle, 30 * s);
        ImGui.SetCursorScreenPos(new(ImGui.GetCursorScreenPos().X, middle.Y + 28 * s));
        using var color = ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey);
        ImGuiHelpers.CenteredText(Short.Fit(text, ImGui.GetContentRegionAvail().X));
    }
}
