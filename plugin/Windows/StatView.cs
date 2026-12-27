using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Hooking.Internal;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.ImGuiNotification.Internal;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;

namespace EorzeaUi.Windows;

// 插件性能（/xlstats）：原版全是英文，三个分页各写了一遍同样的表格。统计数据都来自卫月，这里只管显示。
internal sealed class StatView(PluginStatWindow window)
{
    private const ImGuiTableFlags TableFlags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable | ImGuiTableFlags.Reorderable | ImGuiTableFlags.Hideable | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY;

    private readonly record struct Row(string Name, double Last, double Longest, double Average, PluginDrawStatistics? Draw = null);

    public void Draw()
    {
        using var tabs = ImRaii.TabBar("##tabs");
        if (!tabs) return;
        using (var tab = ImRaii.TabItem(T("绘制耗时"))) if (tab) DrawTimes();
        using (var tab = ImRaii.TabItem(T("更新耗时"))) if (tab) UpdateTimes();
        using (var tab = ImRaii.TabItem(T("函数拦截"))) if (tab) Hooks();
    }

    private void DrawTimes()
    {
        var on = UiBuilder.DoStats; var plugins = Service<PluginManager>.Get().InstalledPlugins.Where(plugin => plugin.State == PluginState.Loaded).ToList();
        if (Bar(T("统计每个插件画界面用的时间"), T("搜索插件"), ref on, ref window.drawSearchText)) foreach (var plugin in plugins) plugin.DalamudInterface?.LocalUiBuilder.PluginDrawStatistics.Reset();
        UiBuilder.DoStats = on;
        // 卫月按 100 纳秒计时，除以一万换成毫秒
        if (on) Times(T("插件"), "##draw", [.. plugins.Select(plugin => plugin.DalamudInterface?.LocalUiBuilder.PluginDrawStatistics is { } stats
            ? new Row(plugin.Manifest.Name, stats.LastDrawTime / 1e4, stats.MaxDrawTime / 1e4, stats.AverageDrawTime / 1e4, stats) : new Row(plugin.Manifest.Name, 0, 0, 0))], window.drawSearchText, true);
    }

    private void UpdateTimes()
    {
        var on = Framework.StatsEnabled;
        if (Bar(T("统计每帧更新用的时间"), T("搜索方法"), ref on, ref window.frameworkSearchText)) Framework.StatsHistory.Clear();
        Framework.StatsEnabled = on;
        if (on) Times(T("方法"), "##update", [.. Framework.StatsHistory.ToArray().Where(x => x.Value.Count > 0).Select(x => new Row(x.Key, x.Value[^1], x.Value.Max(), x.Value.Average()))], window.frameworkSearchText, false);
    }

    // 开关、搜索和清零。返回是否点了清零。
    private static bool Bar(string label, string hint, ref bool on, ref string find)
    {
        ImGui.Checkbox(label, ref on);
        if (!on) { Short.Wrapped(T("打开后才开始统计。统计本身也占一点时间，看完记得关掉。"), ImGuiColors.DalamudGrey); return false; }
        string reset = T("清零"); var width = ImGuiHelpers.GetButtonSize(reset).X; var gap = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SameLine(0, gap * 2);
        ImGui.SetNextItemWidth(Math.Max(80 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X - width - gap));
        ImGui.InputTextWithHint("##find", hint, ref find, 500, ImGuiInputTextFlags.AutoSelectAll);
        ImGui.SameLine();
        return ImGui.Button(reset);
    }

    private static void Times(string title, string id, Row[] rows, string find, bool leaks)
    {
        var average = rows.Sum(row => row.Average);
        ImGui.TextColored(ImGuiColors.DalamudGrey, F($"合计：上次 {rows.Sum(row => row.Last):F4} 毫秒，平均 {average:F4} 毫秒    每项平均 {(rows.Length == 0 ? 0 : average / rows.Length):F4} 毫秒"));
        using var table = ImRaii.Table(id, leaks ? 5 : 4, TableFlags | ImGuiTableFlags.Sortable);
        if (!table) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(title, ImGuiTableColumnFlags.None, leaks ? 120 : 250);
        // 每帧都在变，按它排序行会一直跳
        ImGui.TableSetupColumn(T("上次"), ImGuiTableColumnFlags.NoSort, 50);
        ImGui.TableSetupColumn(T("最长"), ImGuiTableColumnFlags.PreferSortDescending, 50); ImGui.TableSetupColumn(T("平均"), ImGuiTableColumnFlags.PreferSortDescending, 50);
        if (leaks) ImGui.TableSetupColumn(T("样式未还原"), ImGuiTableColumnFlags.PreferSortDescending, 50);
        ImGui.TableHeadersRow();
        var sort = ImGui.TableGetSortSpecs();
        if (sort.SpecsCount > 0)
        {
            var spec = sort.Specs;
            IEnumerable<Row> By<T>(Func<Row, T> key) => spec.SortDirection == ImGuiSortDirection.Descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
            rows = [.. spec.ColumnIndex switch { 0 => By(row => row.Name), 2 => By(row => row.Longest), 3 => By(row => row.Average), 4 => By(row => row.Draw?.LeakedStacks ?? 0), _ => rows }];
        }
        foreach (var row in rows)
        {
            if (!row.Name.Contains(find, StringComparison.OrdinalIgnoreCase)) continue;
            ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.Text(row.Name);
            foreach (var time in new[] { row.Last, row.Longest, row.Average }) { ImGui.TableNextColumn(); ImGui.Text(F($"{time:F4} 毫秒")); }
            if (!leaks || row.Draw is not { } stats) continue;
            ImGui.TableNextColumn();
            if (stats.LeakedStacks == 0) { ImGui.TextColored(ImGuiColors.DalamudGrey, "0"); continue; }
            ImGui.TextColored(ImGuiColors.DalamudRed, stats.LeakedStacks.ToString());
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(F($"插件改了样式却没有还原，会影响别的窗口\n样式 {stats.LeakedStyles}，颜色 {stats.LeakedColors}，字体 {stats.LeakedFonts}，禁用状态 {stats.LeakedDisableds}"));
        }
    }

    private void Hooks()
    {
        ImGui.Checkbox(T("也显示卫月自身的"), ref window.showDalamudHooks);
        ImGui.SameLine(0, ImGui.GetStyle().ItemSpacing.X * 2); ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##find", T("搜索插件或方法"), ref window.hookSearchText, 500, ImGuiInputTextFlags.AutoSelectAll);
        var find = window.hookSearchText;
        var hooks = HookManager.TrackedHooks.Values.Where(hook => window.showDalamudHooks || hook.Assembly != typeof(DalamudInterface).Assembly)
            .Select(hook => (Hook: hook, Method: $"{hook.Delegate.Target} :: {hook.Delegate.Method.Name}", Owner: hook.Assembly.GetName()))
            .Where(x => x.Method.Contains(find, StringComparison.OrdinalIgnoreCase) || (x.Owner.Name ?? "").Contains(find, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Owner.Name).ToList();
        if (hooks.Count == 0) { ImGui.TextColored(ImGuiColors.DalamudGrey, find.Length == 0 ? T("没有插件在拦截函数") : T("没有符合条件的拦截")); return; }
        using var table = ImRaii.Table("##hooks", 4, TableFlags);
        if (!table) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(T("方法"), ImGuiTableColumnFlags.None, 250); ImGui.TableSetupColumn(T("地址（点一下复制）"), ImGuiTableColumnFlags.None, 110);
        ImGui.TableSetupColumn(T("状态"), ImGuiTableColumnFlags.None, 40); ImGui.TableSetupColumn(T("方式"), ImGuiTableColumnFlags.None, 50);
        ImGui.TableHeadersRow();
        foreach (var ((info, method, owner), i) in hooks.Select((x, i) => (x, i)))
        {
            using var id = ImRaii.PushId(i);
            ImGui.TableNextRow(); ImGui.TableNextColumn();
            ImGui.Text(method); ImGui.TextColored(ImGuiColors.DalamudGrey, $"{owner.Name} {owner.Version}");
            ImGui.TableNextColumn();
            // 插件卸载后拦截已释放，再读地址会抛异常
            var gone = info.Hook.IsDisposed;
            if (!gone)
            {
                Address($"{(ulong)info.Hook.Address:X}");
                if (info.InProcessMemory is { } offset) Address($"ffxiv_dx11.exe+{offset:X}");
            }
            ImGui.TableNextColumn();
            if (gone) ImGui.TextColored(ImGuiColors.DalamudGrey, T("已释放")); else if (info.Hook.IsEnabled) ImGui.Text(T("启用")); else ImGui.TextColored(ImGuiColors.DalamudGrey, T("停用"));
            ImGui.TableNextColumn(); ImGui.Text(info.Hook.BackendName);
        }
    }

    private static void Address(string text)
    {
        if (!ImGui.Selectable(text)) return;
        ImGui.SetClipboardText(text);
        Service<NotificationManager>.Get().AddNotification(text, T("已复制"), NotificationType.Success);
    }
}
