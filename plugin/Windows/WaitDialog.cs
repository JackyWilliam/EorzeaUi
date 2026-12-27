using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Kind = Dalamud.Interface.Internal.Windows.PluginInstaller.PluginInstallerWindow.LoadingIndicatorKind;

namespace EorzeaUi.Windows;

// 停用、启用、安装、更新插件时的等待对话框。原版会把整个安装器盖成黑色，哪怕只有零点几秒；
// 这里只在中间弹一个游戏样式的小窗口，写明正在处理哪个插件。期间安装器和原版一样不能点。
internal sealed class WaitDialog(PluginInstallerWindow window, GameArt art)
{
    // 停用一个插件往往一眨眼就完成。等一小会儿再弹，弹出来就至少停留一会儿，免得只闪一下。
    private const double Delay = .2, Least = .5;
    private const float Width = 340;

    private bool working, visible, several;
    private double since, shown;
    private float fade;
    private string about = "", title = "", detail = "", latest = "";
    // 数得出进度时是“完成数、总数”，数不出时为空，进度条来回移动
    private (int Done, int Total)? count;
    private List<AvailablePluginUpdate> batch = [];

    // 刚从仓库的右键菜单开始了一次批量操作：不是右侧正在看的那个插件，也不是全部更新
    public void Several() => several = true;

    private static PluginManager Manager => Service<PluginManager>.Get();
    // 看安装器自己的那份列表，不能用 Manager.InstalledPlugins：那要等插件列表的锁。更新插件时后台线程正占着它，又在等安装器的锁，
    // 而画到这里时安装器的锁在我们手上，两边互相等，国际服会直接卡死。
    private List<LocalPlugin> Installed => window.pluginListInstalled;

    // target 是右侧正在看的插件。安装器里的操作都是对它做的，卫月自己不记录正在处理哪一个。
    public void Draw(string? target)
    {
        var loading = !Manager.PluginsReady || !Compat.ReposLoaded; var profiles = Service<ProfileManager>.Get().IsBusy;
        var busy = loading || profiles || window.AnyOperationInProgress; var now = ImGui.GetTime();
        if (busy)
        {
            // 原版在画遮罩时顺便改这个值，别处还会读它，所以照旧更新
            if (loading) window.loadingIndicatorKind = Kind.Manager; else if (profiles) window.loadingIndicatorKind = Kind.ProfilesLoading;
            if (!working) { since = now; about = several ? "" : target ?? ""; latest = T("请稍候……"); batch = window.loadingIndicatorKind == Kind.UpdatingAll && !several ? Batch() : []; }
            Describe(window.loadingIndicatorKind);
        }
        else several = false;
        working = busy;
        if (busy && !visible && now - since >= Delay) { visible = true; shown = now; }
        if (!busy && visible && now - shown >= Least) visible = false;
        fade = Motion.Step(fade, visible, .12f, .1f);
        if (!busy && fade <= 0) return;

        // 盖住整个窗口的透明一层，只用来挡住点击；标题栏留着，窗口还能拖动
        ImGui.SetCursorPos(new(0, ImGui.GetFrameHeight()));
        Vector2 center = ImGui.GetWindowPos() + ImGui.GetWindowSize() * .5f; ImGuiWindowPtr layer = default;
        using (var cover = ImRaii.Child("##wait", ImGui.GetContentRegionAvail(), false, ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            if ((bool)cover && fade > 0)
            {
                layer = ImGuiP.GetCurrentWindow();
                using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * Motion.Ease(fade))) Box(center);
            }
        Motion.Zoom(layer, center, .94f + .06f * Motion.Ease(fade));
    }

    // “更新插件”按钮会更新的那些，条件与原版相同
    private List<AvailablePluginUpdate> Batch()
    {
        var all = Service<DalamudConfiguration>.Get().UpdateDisabledPluginsOnManualUpdate;
        return [.. window.pluginListUpdatable.Where(x => (all || x.InstalledPlugin.IsWantedByAnyProfile) && !x.InstalledPlugin.IsDev && !x.InstalledPlugin.Manifest.ScheduledForDeletion)];
    }

    private void Describe(Kind kind)
    {
        // 两个插件交接的空档里留着上一个名字，文字和窗口高度才不会来回跳
        var moving = latest = Installed.FirstOrDefault(x => x.State is PluginState.Loading or PluginState.Unloading)?.Name ?? latest;
        count = null; detail = about.Length > 0 ? about : moving;
        switch (kind)
        {
            case Kind.EnablingSingle: title = T("正在启用插件"); break;
            case Kind.DisablingSingle: title = T("正在停用插件"); break;
            case Kind.UpdatingSingle: title = T("正在更新插件"); break;
            case Kind.Installing: title = T("正在安装插件"); break;
            case Kind.UpdatingAll:
                title = T("正在更新插件"); detail = moving;
                // 卫月没有把进度传出来，按已经换成新版本的插件来数
                var done = batch.Count(update => Installed.Any(x => x.EffectiveWorkingPluginId == update.InstalledPlugin.EffectiveWorkingPluginId && x.EffectiveVersion == update.EffectiveVersion));
                if (batch.Count > 1) count = (done, batch.Count); else if (batch.Count == 1) detail = batch[0].InstalledPlugin.Name;
                break;
            case Kind.ProfilesLoading: title = T("正在应用插件合集"); detail = moving; break;
            case Kind.Manager when !Manager.PluginsReady && Manager.ReposReady:
                title = T("正在加载已安装的插件"); detail = moving;
                count = Count(Installed, x => x.State is PluginState.Loaded or PluginState.LoadError or PluginState.Loading, x => x.State == PluginState.Loading);
                break;
            case Kind.Manager when Manager.PluginsReady && !Manager.ReposReady:
                title = T("正在加载插件仓库"); detail = "";
                count = Count(Manager.Repos, x => x.IsEnabled, x => x.IsEnabled && x.State is not (PluginRepositoryState.Success or PluginRepositoryState.Fail));
                break;
            case Kind.Manager: title = T("正在加载插件和仓库"); detail = ""; break;
            default: title = T("请稍候"); break;
        }

        static (int, int)? Count<T>(IEnumerable<T> items, Func<T, bool> counted, Func<T, bool> pending)
        {
            var all = items.ToList(); var total = all.Count(counted);
            return total == 0 ? null : (total - all.Count(pending), total);
        }
    }

    private void Box(Vector2 center)
    {
        var s = GameArt.Scale; var line = ImGui.GetTextLineHeight(); var gap = 9 * s; var pad = 22 * s; var bar = 14 * s;
        // 原版在加载超过 30 秒时给出安全模式的出路，要保留
        var stuck = !Manager.PluginsReady && DateTime.Now - window.timeLoaded > TimeSpan.FromSeconds(30);
        string warning = T("有插件一直没有加载完，安装器打不开。\n可以用安全模式重启游戏，再删除那个插件。");
        var note = stuck ? ImGui.CalcTextSize(warning) : default;
        var size = new Vector2(Math.Max(Math.Max(Width * s, ImGui.CalcTextSize(title).X + pad * 2), note.X + pad * 2), pad * 2 + line + gap * 1.5f + bar + (detail.Length > 0 ? line + gap : 0) + (count is null ? 0 : line + gap) + (stuck ? note.Y + ImGui.GetFrameHeight() + gap * 3 : 0));
        Vector2 min = center - size * .5f, max = min + size; min = new(MathF.Round(min.X), MathF.Round(min.Y));
        var draw = ImGui.GetWindowDrawList(); var ink = ImGui.GetColorU32(ImGuiCol.Text); var soft = ImGui.GetColorU32(ImGuiColors.DalamudGrey3);
        if (art.Skinned) art.Sheet(draw, GameArt.Paper.Window, min, max, 1);
        else { draw.AddRectFilled(min, max, ImGui.GetColorU32(ImGuiCol.PopupBg), 6 * s); draw.AddRect(min, max, ImGui.GetColorU32(ImGuiCol.Border), 6 * s); }

        var y = min.Y + pad;
        void Centered(string text, uint color)
        {
            var room = size.X - pad * 2; var width = ImGui.CalcTextSize(text).X;
            draw.PushClipRect(new(min.X + pad, y), new(max.X - pad, y + line + 2 * s), true);
            draw.AddText(new(MathF.Round(min.X + pad + Math.Max(0, (room - width) * .5f)), y), color, text);
            draw.PopClipRect(); y += line;
        }
        Centered(title, ink); y += gap;
        if (detail.Length > 0) { Centered(detail, soft); y += gap; }
        y += gap * .5f;
        // 数不出进度时，一截亮条从左到右反复经过，说明还在进行，不假装知道还剩多少
        var sweep = (float)(ImGui.GetTime() * .75 % 1) * 1.4f;
        var (from, to) = count is { } n ? (0, n.Total == 0 ? 0 : (float)n.Done / n.Total) : Motion.Calm ? (0, 1) : (sweep - .4f, sweep);
        Vector2 left = new(min.X + pad, y), right = new(max.X - pad, y + bar);
        if (art.Skinned) art.Gauge(draw, left, right, to, from);
        else
        {
            draw.AddRectFilled(left, right, ImGui.GetColorU32(ImGuiCol.FrameBg), 3 * s); var width = right.X - left.X;
            draw.AddRectFilled(new(left.X + width * Math.Clamp(from, 0, 1), left.Y), new(left.X + width * Math.Clamp(to, 0, 1), right.Y), ImGui.GetColorU32(ImGuiCol.PlotHistogram), 3 * s);
        }
        y += bar;
        if (count is { } c) { y += gap; Centered($"{c.Done} / {c.Total}", soft); }
        if (!stuck) return;
        y += gap * 1.5f;
        foreach (var text in warning.Split('\n')) { Centered(text, ImGui.GetColorU32(ImGuiColors.ErrorForeground)); y += ImGui.GetStyle().ItemSpacing.Y * .5f; }
        string restart = T("以安全模式重启"); var button = ImGuiHelpers.GetButtonSize(restart);
        ImGui.SetCursorScreenPos(new(center.X - button.X * .5f, y + gap));
        if (!ImGui.Button(restart)) return;
        var config = Service<DalamudConfiguration>.Get(); config.PluginSafeMode = true; config.ForceSave();
        global::Dalamud.Dalamud.RestartGame();
    }
}
