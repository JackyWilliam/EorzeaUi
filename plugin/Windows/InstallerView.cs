using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;

namespace EorzeaUi.Windows;

// 插件安装器：左边分类，中间紧凑列表，右边是选中插件的详情。原版点开一个插件就把整个列表往下推，
// 按钮藏在展开的内容里；这里列表不动，操作固定在右上方。
// 数据收集、安装、更新、启用、删除、右键菜单和弹窗全部交给卫月自己的安装器，不另写一套。
internal sealed class InstallerView
{
    private readonly IInstaller installer;
    private readonly GameArt art;
    private readonly QuickSearch quick;
    private readonly Options options;
    private readonly Action save;
    private readonly Nav side;
    private readonly WaitDialog wait;
    private readonly PluginList plugins;
    private readonly PluginDetail detail;
    private bool typeAgain, grouped;

    public InstallerView(IInstaller installer, GameArt art, QuickSearch quick, Options options, Action save)
    {
        (this.installer, this.art, this.quick, this.options, this.save) = (installer, art, quick, options, save);
        side = new(art); wait = new(installer.Progress, art); detail = new(installer.Actions, installer.Images);
        plugins = new(installer.List, installer.Repos, installer.Actions, installer.Images, detail.Restart);
    }

    private static float Scale => ImGuiHelpers.GlobalScale;
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();
    private IInstallerPages Pages => installer.Pages;
    private IInstallerList Filter => installer.List;

    public void Draw() => installer.Frame(Contents);

    private void Contents()
    {
        var footer = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y * 3;
        using (ImRaii.Group())
        {
            quick.Button();
            using var nav = ImRaii.Child("##nav", new Vector2(QuickSearch.Width, -footer), true, ImGuiWindowFlags.AlwaysUseWindowPadding); if (nav) Navigation();
        }
        ImGui.SameLine();
        using (var body = ImRaii.Child("##body", new Vector2(0, -footer), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)) if (body) Body();
        Footer();

        installer.DrawPopups();
        wait.Draw(detail.Shown);
    }

    private void Navigation()
    {
        foreach (var group in Pages.Groups())
        {
            // 点已经展开的分组就回到它的第一个分类，这样指着时亮起来的每一行点了都有反应
            // 分组收起时看不到里面的“可更新”，把有几个写在分组上
            var waiting = !group.Open && group.Updates > 0;
            if (side.Item(group.Name + "##group", false, group.Open, tail: waiting ? F($"{group.Updates} 个可更新") : group.Count == 0 ? null : group.Count.ToString(), ink: group.Open ? ImGuiColors.DalamudOrange : null, badge: waiting, brief: group.Updates.ToString())) Pages.Go(group.Kind);
            // 搜索时标出含有匹配结果的分类
            if (group.Open) foreach (var category in Pages.Categories(group.Kind))
                if (side.Item(category.Name, category.Selected, null, 14, category.Updates == 0 ? null : category.Updates.ToString(), category.Highlighted ? ImGuiColors.DalamudOrange : null, category.Updates > 0)) Pages.Go(category.Kind);
            ImGui.Separator();
        }
    }

    private void Body()
    {
        FollowGrouping();
        var look = Pages.Look;
        Toolbar(look.Search);
        if (!installer.DrawLoading() || !Pages.Valid) return;
        if (Manager.SafeMode) ImGui.TextColored(ImGuiColors.WarningForeground, T("安全模式：没有加载任何插件，可以在这里删除出问题的插件，然后重启游戏。"));
        if (installer.NewDalamud is { } version) ImGui.TextColored(ImGuiColors.WarningForeground, F($"卫月有新版本 {version}，重启游戏后生效。"));
        if (Pages.TakeChange()) plugins.Rewind();

        // 这几页本来就不是插件列表，沿用原来的内容，占满右侧。
        if (!look.IsList)
        {
            using var page = ImRaii.Child("##page", Vector2.Zero, true, ImGuiWindowFlags.AlwaysUseWindowPadding);
            if (page) Pages.DrawPage();
            return;
        }

        var rows = plugins.Rows(grouped);
        if (rows.Count == 0) { Empty(Pages.Group, Pages.Category); return; }
        plugins.Current(rows);
        // 窗口缩到最小时先保住右边详情的宽度，西文的一排按钮才放得下
        var width = MathF.Floor(Math.Min(ImGui.GetContentRegionAvail().X * .44f, ImGui.GetContentRegionAvail().X - 330 * Scale));
        using (var list = ImRaii.Child("##list", new Vector2(width, 0), true, ImGuiWindowFlags.AlwaysUseWindowPadding)) if (list) plugins.Draw(rows, grouped);
        ImGui.SameLine();
        // 列表里可能刚点了别的插件，要重新问一次。每个插件各用一个子窗口，滚到哪里才会分开记
        var row = plugins.Current(rows);
        using (var page = ImRaii.Child("##detail" + row.Key, Vector2.Zero, true, ImGuiWindowFlags.AlwaysUseWindowPadding)) if (page) detail.Draw(row);
    }

    private void Toolbar(SearchBar bar)
    {
        if (bar == SearchBar.Hidden) return;
        var plain = bar != SearchBar.Plugins; var disabled = bar == SearchBar.Disabled;
        var style = ImGui.GetStyle(); var sort = Room(130) * Scale; var caption = Filter.Filtered ? T("筛选中") : T("筛选"); var filter = ImGuiHelpers.GetButtonSize(caption).X;
        var room = ImGui.GetContentRegionAvail().X;
        using (ImRaii.Disabled(disabled))
        {
            var width = plain ? room : room - sort - filter - style.ItemSpacing.X * 2;
            var text = Filter.Search; var clear = !disabled && text.Length > 0 ? ClearButton(width) : null;
            // 清空之后接着能打字，不用再点一次输入框
            if (typeAgain) { ImGui.SetKeyboardFocusHere(); typeAgain = false; }
            ImGui.SetNextItemWidth(width);
            var changed = ImGui.InputTextWithHint("##search", bar == SearchBar.Log ? T("搜索日志") : T("搜索插件名称、作者或简介"), ref text, 256, ImGuiInputTextFlags.AutoSelectAll);
            if (ImGui.IsItemActive() && ImGui.IsKeyPressed(ImGuiKey.Escape)) Filter.ClearSearch(); else if (changed) Filter.Search = text;
            clear?.Invoke();
        }
        if (plain) return;
        ImGui.SameLine(); Filter.DrawSort(sort);
        ImGui.SameLine();
        if (ImGui.Button(caption + "###filterButton")) ImGui.OpenPopup("##filter");
        using var popup = ImRaii.Popup("##filter", ImGuiWindowFlags.AlwaysAutoResize);
        if (!popup) return;
        Filter.DrawFilter();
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
            if (ImGui.CalcTextSize(Filter.Search).X > width - side - ImGui.GetStyle().FramePadding.X)
            {
                var typing = ImGui.IsItemActive();
                draw.PushClipRect(corner, max, true); art.Field(draw, from, max, false, typing, false); draw.PopClipRect();
            }
            art.Close(draw, corner + new Vector2(side * .5f), 18 * Scale, held, hovered);
            if (pressed) { Filter.ClearSearch(); typeAgain = true; }
        };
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

    private void Footer()
    {
        ImGui.Separator();
        installer.Tools.DrawUpdateAll(); ImGui.SameLine();
        using (ImRaii.Disabled(!Manager.ReposReady || installer.Actions.Busy)) if (ImGui.Button(Manager.ReposReady ? T("刷新列表") : T("正在刷新……"))) installer.Tools.Refresh();
        if (installer.Tools.HasDevPlugins || Config.DevPluginLoadLocations.Count > 0) { ImGui.SameLine(); if (ImGui.Button(T("扫描开发版插件"))) installer.Tools.ScanDevPlugins(); }
        var settings = ImGuiHelpers.GetButtonSize(T("卫月设置")).X; var close = ImGuiHelpers.GetButtonSize(T("关闭")).X;
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - settings - close - ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.Button(T("卫月设置"))) Service<DalamudInterface>.Get().OpenSettings();
        ImGui.SameLine();
        if (ImGui.Button(T("关闭"))) installer.Tools.Close();
    }
}
