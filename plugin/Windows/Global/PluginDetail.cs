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

// 安装器右侧：选中插件的介绍、截图、命令和更新内容，操作按钮固定在上方。
internal sealed class PluginDetail(IPluginActions actions, PluginImageCache images)
{
    private int picture;

    // 正在看的插件叫什么。换到别的页面时留着，等待对话框要写。
    public string? Shown { get; private set; }

    private static float Scale => ImGuiHelpers.GlobalScale;
    private static DalamudConfiguration Config => Service<DalamudConfiguration>.Get();
    private static PluginManager Manager => Service<PluginManager>.Get();

    // 在列表里点了插件，截图从第一张看起
    public void Restart() => picture = 0;

    public void Draw(InstallerRow row)
    {
        var manifest = row.Manifest; Shown = manifest.Name;
        using var id = ImRaii.PushId(row.Key);
        var icon = 64 * Scale;
        ImGui.Image(PluginList.Icon(images, row), new Vector2(icon)); ImGui.SameLine();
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
            if ((row.LoadFailed || row.Local is { State: PluginState.UnloadError }) && ImGui.SmallButton(T("查看日志"))) Service<DalamudInterface>.Get().OpenLogWindow();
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

    private string? Problem(InstallerRow row)
    {
        if (row.Local is not { } plugin)
        {
            if (actions.Incompatible(row.Remote!)) return T("需要更新的卫月版本，请重启游戏后再试。");
            if (actions.Unusable(row.Remote!)) return T("插件还没有适配当前的卫月版本，请等作者更新。");
            return actions.InstalledElsewhere(row.Remote!) is { } other ? F($"已经从 {other} 装了这个插件，要换成这个来源得先删除它。") : null;
        }
        if (plugin.IsBanned) return (string.IsNullOrEmpty(plugin.BanReason) ? T("此插件因不兼容被自动禁用。") : F($"此插件被自动禁用：{plugin.BanReason}")) + (row.Update is null ? T("请等作者更新。") : T("可以更新到新版。"));
        if (plugin.IsOutdated) return F($"插件的 API 版本是 {plugin.Manifest.DalamudApiLevel}，卫月是 {PluginManager.DalamudApiLevel}，无法加载。") + (row.Update is null ? T("请等作者更新。") : T("请更新插件。"));
        // 安全模式下所有插件都不允许加载，顶部已经说明，不逐个报成被禁止。
        if (Manager.SafeMode) return null;
        if (!plugin.CheckPolicy()) return T("这类插件已被手动禁止加载。");
        if (row.LoadFailed) return T("插件加载失败，原因见日志。");
        return plugin.State == PluginState.UnloadError ? T("插件卸载失败，请重启游戏。") : null;
    }

    private void InstalledActions(LocalPlugin plugin, AvailablePluginUpdate? update)
    {
        if (update is not null && !plugin.IsDev)
        {
            var ready = actions.Ready(update.UpdateManifest);
            using (ImRaii.Disabled(!ready || actions.Busy))
            {
                var caption = ready ? F($"更新到 v{update.EffectiveVersion}") : T("等待插件列表刷新");
                if (ImGui.Button(caption, new Vector2(Math.Max(160 * ImGuiHelpers.GlobalScale, ImGuiHelpers.GetButtonSize(caption).X), 0))) actions.Update(update);
            }
        }
        actions.DrawControls(plugin, update);
        // 删除按钮以 SameLine 开头，所以由主页按钮起头另占一行。
        Homepage(plugin.Manifest.RepoUrl);
        actions.DrawDelete(plugin);
        if (plugin is not LocalDevPlugin dev) return;
        DevSwitches(dev);
        actions.DrawIssues(dev);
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
        var ready = actions.Ready(manifest);
        using (ImRaii.Disabled(Manager.SafeMode || !actions.CanInstall(manifest) || !ready || actions.Unusable(manifest)))
        {
            var caption = Manager.SafeMode ? T("安全模式下无法安装") : ready ? T("安装") : T("等待插件列表刷新");
            if (ImGui.Button(caption, new Vector2(Math.Max(160 * ImGuiHelpers.GlobalScale, ImGuiHelpers.GetButtonSize(caption).X), 0))) actions.Install(manifest);
        }
        Homepage(manifest.RepoUrl);
        if (actions.AcceptsFeedback(manifest) && !actions.Unusable(manifest)) { ImGui.SameLine(); actions.DrawFeedback(manifest); }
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

    private void Source(InstallerRow row)
    {
        ImGuiHelpers.ScaledDummy(6);
        var source = row.Local is { IsDev: true } dev ? dev.DllFile.FullName : row.Repo;
        Grey(F($"来源：{source}"));
        Copy(T("复制来源"), source);
    }
}
