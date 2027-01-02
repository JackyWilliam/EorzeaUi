using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Utility.Raii;
using Category = Dalamud.Interface.Internal.PluginCategoryManager.CategoryKind;
using Group = Dalamud.Interface.Internal.PluginCategoryManager.GroupKind;

namespace EorzeaUi.Windows;

// 安装器左侧的边栏：每一页一行，图标加名字；收起后只剩图标。和国服新版安装器同一种排法。
internal sealed class InstallerSidebar(IInstallerPages pages, GameArt art, QuickSearch quick, Options options, Action save)
{
    private readonly Nav nav = new(art);
    private float open = options.SideOpen ? 1 : 0;

    private static float Folded => 42 * GameArt.Scale;

    private static float Full => Room(196) * GameArt.Scale;

    // 分组之间那条线占的高度
    private static float Gap => 9 * GameArt.Scale;

    // room 是整个窗口能用的宽度。展开后右边放不下时先收着，不改用户的选择
    public float Width(bool tight)
    {
        open = Motion.Step(open, options.SideOpen && !tight, .16f, .16f);
        return MathF.Round(Folded + (Full - Folded) * Motion.Ease(open));
    }

    // picked 在换了页时调用
    public void Draw(Action picked)
    {
        var line = Nav.RowHeight;
        // 行与行紧挨着，中间的间隔由分组标题自己留
        using var tight = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        // 展开到一半时名字还放不下，先只画图标
        var icons = open < .6f;
        if (Row(FontAwesomeIcon.Bars, T("收起侧栏"), false, icons, icons ? T("展开侧栏") : null))
        {
            options.SideOpen = !options.SideOpen;
            save();
        }
        if (Row(FontAwesomeIcon.Search, T("快捷搜索"), false, icons, null, quick.Shortcut)) quick.Open();

        // 底部两行固定，中间的页太多时自己滚动
        using (var middle = ImRaii.Child("##pages", new Vector2(0, -line * 2 - Gap), false, ImGuiWindowFlags.NoScrollbar))
        {
            if (middle)
            {
                Section("", icons);
                Pages(pages.Shelf(), icons, picked);
                Section(T("我的插件"), icons);
                Pages(pages.Mine(), icons, picked);
                Section(T("管理"), icons);
                Pages(pages.Manage(), icons, picked);
            }
        }

        Section("", icons);
        if (Row(options.Compact ? FontAwesomeIcon.ExpandAlt : FontAwesomeIcon.CompressAlt, options.Compact ? T("切换至宽松视图") : T("切换至紧凑视图"), false, icons))
        {
            options.Compact = !options.Compact;
            save();
        }
        if (Row(FontAwesomeIcon.Cog, T("卫月设置"), false, icons)) Service<DalamudInterface>.Get().OpenSettings();
    }

    private void Pages(IEnumerable<PageEntry> entries, bool icons, Action picked)
    {
        foreach (var entry in entries)
        {
            // 所有插件、更新日志下面细分的几类往里缩一点
            var child = entry.Group is Group.Available or Group.Changelog && entry.Category != Category.All;
            if (child && icons) continue;
            var updates = entry.Category == Category.UpdateablePlugins && entry.Count > 0;
            var tail = entry.Count is null or 0 && entry.Category == Category.UpdateablePlugins ? null : entry.Count?.ToString();
            using var id = ImRaii.PushId((int)entry.Group * 1000 + (int)entry.Category);
            if (!Row(Icon(entry), entry.Name, entry.Selected, icons, null, tail, updates, child, entry.Highlighted)) continue;
            pages.Go(entry.Group, entry.Category);
            picked();
        }
    }

    private bool Row(FontAwesomeIcon icon, string name, bool selected, bool icons, string? about = null, string? tail = null, bool badge = false, bool child = false, bool lit = false)
    {
        Vector4? ink = lit ? ImGuiColors.DalamudOrange : null;
        if (!icons) return nav.Item(name, selected, indent: child ? 20 : 0, tail: tail, ink: ink, badge: badge, icon: icon);
        var pressed = nav.Mini(icon, name, selected, ink, badge);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(about ?? (tail is null ? name : $"{name}  {tail}"));
        return pressed;
    }

    // 收起时分组的名字放不下，只留一条线
    private void Section(string title, bool icons)
    {
        var s = GameArt.Scale;
        if (icons || title.Length == 0)
        {
            var at = ImGui.GetCursorScreenPos();
            GameArt.Rule(ImGui.GetWindowDrawList(), at.X + 4 * s, at.X + ImGui.GetContentRegionAvail().X - 4 * s, at.Y + Gap * .5f);
            ImGui.Dummy(new(1, Gap));
            return;
        }
        ImGui.Dummy(new(1, 8 * s));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 8 * s);
        ImGui.TextColored(ImGuiColors.DalamudGrey3, title);
        ImGui.Dummy(new(1, 3 * s));
    }

    private static FontAwesomeIcon Icon(PageEntry entry) => entry switch
    {
        { Group: Group.Available, Category: Category.All } => FontAwesomeIcon.ThLarge,
        { Group: Group.Installed, Category: Category.All } => FontAwesomeIcon.BoxOpen,
        { Group: Group.Changelog } => FontAwesomeIcon.History,
        _ => entry.Category switch
        {
            Category.UpdateablePlugins => FontAwesomeIcon.ArrowCircleUp,
            Category.EnabledPlugins => FontAwesomeIcon.CheckCircle,
            Category.DisabledPlugins => FontAwesomeIcon.Ban,
            Category.IncompatiblePlugins => FontAwesomeIcon.ExclamationTriangle,
            Category.FavoritePlugins => FontAwesomeIcon.Star,
            Category.IsTesting or Category.AvailableForTesting => FontAwesomeIcon.Flask,
            Category.PluginProfiles => FontAwesomeIcon.Suitcase,
            Category.DevInstalled => FontAwesomeIcon.Wrench,
            Category.IconTester => FontAwesomeIcon.Image,
            Category.Hidden => FontAwesomeIcon.EyeSlash,
            _ => FontAwesomeIcon.Shapes,
        },
    };
}
