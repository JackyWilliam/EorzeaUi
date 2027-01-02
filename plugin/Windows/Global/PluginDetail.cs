using System.Numerics;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace EorzeaUi.Windows;

// 安装器右侧：点开的插件。名字和操作固定在上方，介绍、命令、信息分几页。
internal sealed class PluginDetail(IPluginActions actions, PluginImageCache images, Heading heading)
{
    private int picture;

    // 正在看的插件叫什么。换到别的页面时留着，等待对话框要写。
    public string? Shown { get; private set; }

    private static float Scale => ImGuiHelpers.GlobalScale;
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();

    // 返回 true 表示点了关闭
    public bool Draw(InstallerRow row, bool closable)
    {
        var manifest = row.Manifest;
        if (Shown != manifest.Name) picture = 0;
        Shown = manifest.Name;
        using var id = ImRaii.PushId(row.Key);
        var closed = Head(row, closable);
        if (row.Local is { disposed: true })
        {
            ImGuiHelpers.ScaledDummy(4);
            Grey(T("正在处理这个插件，稍等一下……"));
            return closed;
        }

        ImGuiHelpers.ScaledDummy(4);
        if (row.Local is { } local) InstalledActions(local, row.Update);
        else AvailableActions(row.Remote!);
        ImGuiHelpers.ScaledDummy(4);
        Tabs(row);
        return closed;
    }

    // 图标、名字、作者；右上角是更多操作和关闭
    private bool Head(InstallerRow row, bool closable)
    {
        var s = Scale;
        var manifest = row.Manifest;
        var icon = 52 * s;
        var side = ImGui.GetFrameHeight();
        var start = ImGui.GetCursorPos();
        var end = ImGui.GetWindowContentRegionMax().X;
        var closed = false;
        if (closable)
        {
            end -= side;
            ImGui.SetCursorPos(new(end, start.Y));
            closed = Buttons.Flat("close", FontAwesomeIcon.Times, T("关闭详情"));
            end -= 4 * s;
        }
        end -= side;
        ImGui.SetCursorPos(new(end, start.Y));
        var more = Buttons.Flat("more", FontAwesomeIcon.EllipsisH, T("更多操作"));
        if (row.Local is not { disposed: true }) actions.DrawMenu(row, more);

        ImGui.SetCursorPos(start);
        ImGui.Image(PluginList.Icon(images, row), new Vector2(icon));
        var left = start.X + icon + 10 * s;
        ImGui.SetCursorPos(new(left, start.Y + 4 * s));
        heading.Line(manifest.Name, end - left - 6 * s);
        var about = manifest.Author + (manifest.DownloadCount > 0 && row.Local is not { IsDev: true } ? "  ·  " + F($"{manifest.DownloadCount:N0} 次下载") : "");
        ImGui.SetCursorPos(new(left, start.Y + Heading.Size + 10 * s));
        Short.Note(about, ImGuiColors.DalamudGrey3, ImGui.GetWindowContentRegionMax().X - left);
        ImGui.SetCursorPos(start + new Vector2(0, icon + ImGui.GetStyle().ItemSpacing.Y));
        return closed;
    }

    private void Tabs(InstallerRow row)
    {
        using var bar = ImRaii.TabBar("##tabs");
        if (!bar) return;
        Tab(T("概览"), () => Overview(row));
        if (row.Local is { IsLoaded: true } running && Own(running) is { Count: > 0 } own) Tab(T("命令"), () => Commands(own));
        if (row.Local is LocalDevPlugin dev) Tab(T("设置"), () => DevSwitches(dev));
        Tab(T("信息"), () => Facts(row));
    }

    // 每一页各自滚动，上面的按钮不跟着走
    private static void Tab(string name, Action content)
    {
        using var tab = ImRaii.TabItem(name);
        if (!tab) return;
        ImGuiHelpers.ScaledDummy(2);
        using var page = ImRaii.Child("##" + name, Vector2.Zero, false);
        if (page) content();
    }

    private void Overview(InstallerRow row)
    {
        var manifest = row.Manifest;
        if (Problem(row) is { } problem)
        {
            var log = row.LoadFailed || row.Local is { State: PluginState.UnloadError };
            if (Notice.Draw(Notice.Tone.Error, problem, log ? T("查看日志") : null)) Service<DalamudInterface>.Get().OpenLogWindow();
            ImGuiHelpers.ScaledDummy(4);
        }
        if (Config.DoPluginTest && !(row.Local?.IsTesting ?? false) && row.Remote is { IsAvailableForTesting: true, IsTestingExclusive: false }) Grey(T("有测试版，右键列表里的这一项可以选择"));
        // 能更新时，先说新版改了什么
        if (row.Update is { } update && row.Local is { IsDev: false })
        {
            Changelog(F($"新版 v{update.EffectiveVersion} 的更新内容"), update.UseTesting ? update.UpdateManifest.TestingChangelog : update.UpdateManifest.Changelog);
            ImGuiHelpers.ScaledDummy(8);
        }

        var text = string.IsNullOrWhiteSpace(manifest.Description) ? manifest.Punchline : manifest.Description;
        if (!string.IsNullOrWhiteSpace(text)) ImGui.TextWrapped(text);
        Pictures(row);
        // 仓库清单里只有最新版的日志；有更新可装时它不属于当前版本，这里就不显示。
        if (row.Local is null) Changelog(T("最新版本的更新内容"), actions.UsesTesting(row.Remote!) ? row.Remote!.TestingChangelog : row.Remote!.Changelog);
        else if (row.Update is null) Changelog(T("当前版本的更新内容"), row.Local.IsTesting ? row.Remote?.TestingChangelog : row.Remote?.Changelog);
    }

    private void Facts(InstallerRow row)
    {
        var manifest = row.Manifest;
        var testing = row.Local?.IsTesting ?? actions.UsesTesting(row.Remote!);
        var version = row.Local is not null ? row.Local.EffectiveVersion : testing ? row.Remote!.TestingAssemblyVersion : row.Remote!.AssemblyVersion;
        Fact(T("版本"), version + (row.Local is null && row.Remote!.IsTestingExclusive ? T("（仅限测试版）") : testing ? T("（测试版）") : ""), false);
        Fact(row.Local is { IsDev: true } ? T("文件位置") : T("来源仓库"), row.Local is { IsDev: true } dev ? dev.DllFile.FullName : row.Repo, true);
        Fact(T("内部名"), manifest.InternalName, true);
        if ((row.Remote ?? row.Local?.Manifest as PluginManifest)?.CategoryTags is { Count: > 0 } tags) Fact(T("分类"), string.Join(" · ", tags), false);
        ImGuiHelpers.ScaledDummy(4);
        Homepage(manifest.RepoUrl);
        if (row.Remote is { } remote && !actions.Unusable(remote))
        {
            ImGui.SameLine();
            actions.DrawFeedback(remote);
        }
    }

    // 名目在上、内容在下，能复制的点一下就复制
    private void Fact(string name, string value, bool copies)
    {
        Grey(name);
        var fresh = copied == value && Environment.TickCount64 - copiedAt < 1500;
        ImGui.TextWrapped(value);
        if (copies)
        {
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(fresh ? T("已复制") : T("点一下复制"));
            }
            if (ImGui.IsItemClicked())
            {
                ImGui.SetClipboardText(value);
                (copied, copiedAt) = (value, Environment.TickCount64);
            }
        }
        ImGuiHelpers.ScaledDummy(4);
    }

    private static void Grey(string text) { using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey3)) ImGui.TextWrapped(text); }

    private string? Problem(InstallerRow row)
    {
        if (row.Local is not { } plugin)
        {
            if (actions.Incompatible(row.Remote!)) return T("需要更新的卫月版本，请重启游戏后再试。");
            return actions.Unusable(row.Remote!) ? T("插件还没有适配当前的卫月版本，请等作者更新。") : null;
        }
        if (plugin.IsBanned) return (string.IsNullOrEmpty(plugin.BanReason) ? T("此插件因不兼容被自动禁用。") : F($"此插件被自动禁用：{plugin.BanReason}")) + (row.Update is null ? T("请等作者更新。") : T("可以更新到新版。"));
        if (plugin.IsOutdated) return F($"插件的 API 版本是 {plugin.Manifest.DalamudApiLevel}，卫月是 {PluginManager.DalamudApiLevel}，无法加载。") + (row.Update is null ? T("请等作者更新。") : T("请更新插件。"));
        // 安全模式下所有插件都不允许加载，顶部已经说明，不逐个报成被禁止。
        if (Manager.SafeMode) return null;
        if (!plugin.CheckPolicy()) return T("这类插件已被手动禁止加载。");
        if (row.LoadFailed) return T("插件加载失败，原因见日志。");
        return plugin.State == PluginState.UnloadError ? T("插件卸载失败，请重启游戏。") : null;
    }

    // 更新、打开、设置、合集、删除从左往右排，开关固定在最右边，和列表里的开关对齐
    private void InstalledActions(LocalPlugin plugin, AvailablePluginUpdate? update)
    {
        var start = ImGui.GetCursorScreenPos();
        var end = start.X + ImGui.GetContentRegionAvail().X - actions.ToggleSize.X;
        actions.DrawToggle(plugin, update, new(end, start.Y));
        ImGui.SetCursorScreenPos(start);

        var x = start.X;
        var y = start.Y;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        // 第一行让开右边的开关，放不下的换到下一行
        Vector2 Place(float width)
        {
            var edge = y > start.Y ? end + actions.ToggleSize.X : end - gap;
            if (x > start.X && x + width > edge)
            {
                x = start.X;
                y += ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y;
            }
            var at = new Vector2(x, y);
            ImGui.SetCursorScreenPos(at);
            x += width + gap;
            return at;
        }

        if (update is not null && !plugin.IsDev)
        {
            var caption = actions.Ready ? F($"更新到 v{update.EffectiveVersion}") : T("等待插件列表刷新");
            Place(ImGuiHelpers.GetButtonSize(caption).X);
            using (ImRaii.Disabled(!actions.Ready || actions.Busy))
            using (Buttons.Main())
            {
                if (ImGui.Button(caption)) actions.Update(update);
            }
        }
        if (actions.Main(plugin) is { } open) Labelled(FontAwesomeIcon.ArrowUpRightFromSquare, T("打开"), open);
        if (actions.Settings(plugin) is { } settings) Labelled(FontAwesomeIcon.Cog, T("设置"), settings);
        if (actions.Collections(plugin) is { } collections) Labelled(FontAwesomeIcon.Suitcase, T("合集"), collections);
        if (actions.CanDelete(plugin)) actions.DrawDelete(plugin, Place(actions.DeleteSize.X));

        void Labelled(FontAwesomeIcon icon, string text, Action act)
        {
            Place(ImGuiComponents.GetIconButtonWithTextWidth(icon, text));
            if (ImGuiComponents.IconButtonWithText(icon, text)) act();
        }
        ImGui.SetCursorScreenPos(new(start.X, y));
        ImGui.Dummy(new(1, ImGui.GetFrameHeight()));
    }

    // 开发版插件的三个开关。原版是只有图标的红绿按钮，要逐个悬停才知道是什么，也看不出红色是“关”还是“出错”；
    // 这里写上名字，开着时用游戏的金环样式。
    private void DevSwitches(LocalDevPlugin plugin)
    {
        var manual = actions.OwnStartup(plugin);
        using (ImRaii.Disabled(!manual))
            if (Switch(FontAwesomeIcon.PowerOff, T("启动时加载"), plugin.StartOnBoot, manual ? T("启动游戏时自动加载这个插件") : T("这个插件在合集里，由合集决定是否加载"))) { plugin.StartOnBoot = !plugin.StartOnBoot; Config.QueueSave(); }
        Short.Flow(SwitchWidth(T("自动重载")), 14 * ImGuiHelpers.GlobalScale);
        if (Switch(FontAwesomeIcon.SyncAlt, T("自动重载"), plugin.AutomaticReload, T("插件文件更新后自动重新加载"))) { plugin.AutomaticReload = !plugin.AutomaticReload; Config.QueueSave(); }
        Short.Flow(SwitchWidth(T("报错提醒")), 14 * ImGuiHelpers.GlobalScale);
        if (Switch(FontAwesomeIcon.Bolt, T("报错提醒"), plugin.NotifyForErrors, T("插件出错时弹出卫月通知"))) { plugin.NotifyForErrors = !plugin.NotifyForErrors; Config.QueueSave(); }
        actions.DrawIssues(plugin);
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
        var caption = Manager.SafeMode ? T("安全模式下无法安装") : actions.Ready ? T("安装") : T("等待插件列表刷新");
        using (ImRaii.Disabled(Manager.SafeMode || !actions.CanInstall || !actions.Ready || actions.Unusable(manifest)))
        using (Buttons.Main())
        {
            if (ImGui.Button(caption, new Vector2(Math.Max(140 * Scale, ImGuiHelpers.GetButtonSize(caption).X), 0))) actions.Install(manifest);
        }
    }

    private static void Homepage(string? url)
    {
        // 与原版相同，只放行 https 链接。
        using (ImRaii.Disabled(url?.StartsWith("https://", StringComparison.Ordinal) != true)) if (ImGui.Button(T("插件主页"))) Dalamud.Utility.Util.OpenLink(url!);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(url!);
    }

    private void Pictures(InstallerRow row)
    {
        var pictures = Compat.Images(images, row.Local, row.Manifest).Where(x => x is not null).ToArray();
        if (pictures.Length == 0) return;
        ImGuiHelpers.ScaledDummy(4);
        picture = Math.Clamp(picture, 0, pictures.Length - 1);
        var image = pictures[picture]!; var width = Math.Min(ImGui.GetContentRegionAvail().X, image.Width * Scale);
        ImGui.Image(image.Handle, new Vector2(width, width * image.Height / image.Width));
        if (ImGui.IsItemHovered()) { ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); ImGui.SetTooltip(T("点击查看原图")); }
        if (ImGui.IsItemClicked()) ImGui.OpenPopup("##picture");
        using (var popup = ImRaii.Popup("##picture")) if (popup)
        {
            var fit = Math.Min(1, Math.Min(ImGuiHelpers.MainViewport.Size.X * .9f / image.Width, ImGuiHelpers.MainViewport.Size.Y * .85f / image.Height));
            ImGui.Image(image.Handle, new Vector2(image.Width, image.Height) * fit);
            if (ImGui.IsItemClicked()) ImGui.CloseCurrentPopup();
        }
        if (pictures.Length == 1) return;
        if (ImGui.SmallButton(T("上一张"))) picture = (picture + pictures.Length - 1) % pictures.Length;
        ImGui.SameLine(); if (ImGui.SmallButton(T("下一张"))) picture = (picture + 1) % pictures.Length;
        ImGui.SameLine(); ImGui.TextColored(ImGuiColors.DalamudGrey, $"{picture + 1} / {pictures.Length}");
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

    private static List<KeyValuePair<string, IReadOnlyCommandInfo>> Own(LocalPlugin plugin)
    {
        var commands = Service<CommandManager>.Get();
        return [.. commands.Commands.Where(x => x.Value is { ShowInHelp: true } && commands.GetHandlerAssemblyName(x.Key, x.Value) == plugin.InternalName).OrderBy(x => x.Value.DisplayOrder).ThenBy(x => x.Key)];
    }

    private void Commands(List<KeyValuePair<string, IReadOnlyCommandInfo>> own)
    {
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

    private static void Section(string text) { ImGuiHelpers.ScaledDummy(6); ImGui.TextColored(ImGuiColors.DalamudOrange, text); ImGui.Separator(); }

    private static void Changelog(string title, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Section(title); ImGui.TextWrapped(text);
    }
}
