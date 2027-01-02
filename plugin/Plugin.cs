using System.Diagnostics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Hooking;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Style;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using EorzeaUi.Hosted;
using EorzeaUi.Themes;
using EorzeaUi.Windows;

namespace EorzeaUi;

public sealed class Plugin : IDalamudPlugin
{
    // 插件原来叫“艾欧泽亚界面”，旧命令照样能用，只是不再列在命令说明里
    private const string Command = "/ffui", OldCommand = "/eorzeaui";
    // 内部函数的参数只在这个版本上核对过。版本变了还照旧拦截可能让游戏崩溃，宁可不启用。
    private const string TestedImGui = "1.88";

    private readonly IDalamudPluginInterface plugin;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private readonly IChatGui chat;
    private readonly ThemeTextures textures;
    private readonly Wardrobe wardrobe;
    private readonly Hooker hooker;
    private readonly SkinHooks hooks;
    private readonly CoreWindows windows;
    private StyleModel? previous;
    private readonly Options options;
    private readonly SearchHotkey hotkey;
    private readonly SearchBox search;
    private readonly IFontHandle large;
    private readonly OptionsWindow panel;
    private readonly GuideWindow guide;
    private readonly IClientState client;
    private readonly ICondition condition;
    // 这次运行里已经弹过说明
    private bool guided;
    private readonly WindowSystem own = new("EorzeaUi");
    // 出错自动关闭只管这一次运行，不写进设置，修好后重启就恢复。
    private bool halted;
    private volatile Exception? failure;
    // 命令说明登记之后不会自己变，换语言时要改
    private CommandInfo? help;
    private static string Help => T("开关 FF14 界面。/ffui search 打开快捷搜索，/ffui config 打开设置");

    // 在卫月设置里换语言后马上跟着换，不用重启
    private void Speak(string code) { Lang.Use(code); if (help is not null) help.HelpMessage = Help; }

    private sealed class Hooker(IGameInteropProvider interop) : IHooker, IDisposable
    {
        private readonly List<(Action Enable, IDisposable Hook)> hooks = [];
        public T Hook<T>(nint address, T detour) where T : Delegate
        {
            var hook = interop.HookFromAddress(address, detour);
            hooks.Add((hook.Enable, hook));
            return hook.Original;
        }
        public void Enable() { foreach (var hook in hooks) hook.Enable(); }
        public void Dispose() { foreach (var hook in hooks) hook.Hook.Dispose(); }
    }

    public Plugin(IDalamudPluginInterface plugin, IGameInteropProvider interop, ITextureProvider provider, IDataManager data, ICommandManager commands, IPluginLog log, IChatGui chat, IClientState client, ICondition condition)
    {
        this.plugin = plugin; this.commands = commands; this.log = log; this.chat = chat; this.client = client; this.condition = condition;
        // 先定好语言，后面建的窗口和命令说明都要用到
        Speak(plugin.UiLanguage); plugin.LanguageChanged += Speak;
        hooker = new(interop);
        options = Options.Load(plugin.ConfigFile); hotkey = new(options);
        textures = new(provider, data, exception =>
        {
            // 已经穿着一套就接着用，只有一套都读不出来才关掉皮肤
            if (textures!.Worn is null) OnFail(exception);
            else log.Warning(exception, T("界面主题的贴图读不出来，先用原来那套"));
        });
        var art = new GameArt(textures.Find);
        wardrobe = new(art, GameThemes.Light);
        var quick = new QuickSearch(options, hotkey, art, OpenSearch, () => guide!.IsOpen = true, Save);
        // 改键放在卫月设置里；皮肤关着时设置窗口是原版的，没有那一页，就打开插件自己的小窗口
        void ChangeKey() { if (!windows!.ShowSearchPage()) OpenPanel(); }
        // 搜索输入框的大字。把普通字号放大会发虚，所以单独准备一份；没准备好时 Push 会自动用普通字体。
        large = plugin.UiBuilder.FontAtlas.NewDelegateFontHandle(build => build.OnPreBuild(kit => kit.AddDalamudDefaultFont(SearchBox.InputSize)));
        search = new(options, new(plugin), art, OpenPanel, ChangeKey, large.Push, Save); panel = new(options, quick, Save);
        guide = new(options, art, OpenSearch, ChangeKey, Save);
        own.AddWindow(search); own.AddWindow(panel); own.AddWindow(guide);
        var host = new HostSkin(FindCimgui, art, large.Push, exception => log.Warning(exception, T("插件安装器换画法出错，先用卫月原来的样子")));
        windows = new(new(art, quick, options, host, new(large.Push), Save), exception =>
        {
            log.Error(exception, T("新窗口出错，已换回原版"));
            chat.PrintError(CoreWindows.Outdated(exception) ? T("[FFUI] 卫月更新后有窗口对不上，先用卫月原版的样子，其余照常。FFUI 更新后会恢复。")
                : F($"[FFUI] 新窗口出错，已换回卫月原版：{exception.Message}（输入两次 {Command} 可重试）"));
        });
        try
        {
            var version = ImGui.GetVersion();
            if (!version.StartsWith(TestedImGui, StringComparison.Ordinal)) throw new NotSupportedException(F($"ImGui {version} 尚未核对，只支持 {TestedImGui}。"));
            hooks = new(FindCimgui(), hooker, art, OnFail)
            {
                Base = wardrobe.Base,
                Host = host.Painter,
            };
            hooks.Warn = exception => log.Warning(exception, T("文字按底色换深浅出错，已停用这一项"));
            if (hooks.Missing.Count > 0) log.Warning(T("这些控件没有找到入口，保持原样：{Missing}"), string.Join(", ", hooks.Missing));
            // 全部入口都记下原函数之后再一起启用，否则绘制线程可能先进到还没准备好的拦截里。
            hooker.Enable();
        }
        catch { plugin.LanguageChanged -= Speak; hooker.Dispose(); large.Dispose(); textures.Dispose(); throw; }
        commands.AddHandler(Command, help = new CommandInfo(OnCommand) { HelpMessage = Help });
        commands.AddHandler(OldCommand, new CommandInfo(OnCommand) { ShowInHelp = false });
        plugin.UiBuilder.Draw += Tick;
        plugin.UiBuilder.OpenMainUi += OpenSearch;
        plugin.UiBuilder.OpenConfigUi += OpenPanel;
    }

    // 进程里可能不止一份 cimgui.dll，用当前上下文认出 Dalamud 正在用的那一份。
    private static unsafe nint FindCimgui()
    {
        var context = (nint)ImGui.GetCurrentContext().Handle;
        foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
        {
            if (!module.ModuleName.Equals("cimgui.dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (NativeLibrary.TryGetExport(module.BaseAddress, "igGetCurrentContext", out var address) && ((delegate* unmanaged[Cdecl]<nint>)address)() == context) return module.BaseAddress;
        }
        throw new DllNotFoundException(T("没有找到 Dalamud 正在使用的 cimgui.dll。"));
    }

    // 出错时整套退回普通界面，不留下换了一半的样子。真正的还原在下一次 Tick 里做，不在控件绘制途中改样式。
    private void OnFail(Exception exception) => failure = exception;

    private void Tick()
    {
        if (failure is { } exception)
        {
            failure = null; halted = true;
            log.Error(exception, T("FFUI 绘制失败，已自动关闭"));
            chat.PrintError(F($"[FFUI] 出错，已自动关闭：{exception.Message}（输入 {Command} 可重试）"));
        }
        // 手动关掉过一次就算处理过那次错误，再打开时重新尝试
        if (!options.Skin) halted = false;
        // 样式编辑器按当前 ImGui 样式保存。皮肤开着时点保存会把皮肤颜色写进用户自己的预设，所以编辑期间先让开。
        var on = options.Skin && !halted;
        Follow();
        var show = on && textures.Worn is not null && !IsOpen("Dalamud 样式编辑器") && !IsOpen("Dalamud Style Editor");
        windows.Update(on);
        if (show) Dress(); else Restore();
        if (!options.GuideSeen && !guided && show == on && Free()) { guided = true; guide.IsOpen = true; }
        // 样式确定之后再画自己的窗口，否则换肤的那一帧会闪一下。
        var recording = hotkey.Recording;
        if (hotkey.Poll()) OpenSearch();
        if (recording && !hotkey.Recording) Save();
        own.Draw();
    }

    // 说明只在登录后、手头没事的时候弹：战斗、副本、过场和切换地图时弹窗会挡住画面
    private bool Free() => client.IsLoggedIn && !condition.Any(ConditionFlag.InCombat, ConditionFlag.BoundByDuty, ConditionFlag.BoundByDuty56, ConditionFlag.BoundByDuty95,
        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78, ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51);

    // 跟着游戏当前的界面主题换。新的一套贴图读好之前继续用旧的，读好后贴图和样式在同一帧一起换
    private void Follow()
    {
        var theme = ActiveTheme.Read() is { } id ? GameThemes.For(id) : textures.Worn ?? GameThemes.Light;
        if (!textures.Update(theme)) return;

        wardrobe.Wear(theme);
        hooks.Base = wardrobe.Base;

        // 皮肤正穿着，直接换上新样式。不能走 Dress：它会把旧皮肤当成用户自己的样式记下来
        if (previous is not null) wardrobe.Apply();
        log.Information("UI theme: {Theme}", theme.Name);
    }

    private void Dress()
    {
        // 登录时的角色样式、关闭样式编辑器都会让 Dalamud 重新套用用户的样式。发现被换掉就记住它，再套回皮肤。
        if (previous is null || !wardrobe.IsOn)
        {
            previous = StyleModelV1.Get(); hooks.Plain = EorzeaStyle.Plain(previous as StyleModelV1);
            wardrobe.Apply();
        }
        hooks.Enabled = true;
    }

    private static bool IsOpen(string title)
    {
        var window = ImGuiP.FindWindowByName(title);
        return !window.IsNull && window.WasActive;
    }

    private void Restore()
    {
        hooks.Enabled = false;
        // 优先用设置里选中的样式：编辑器打开前后用户可能换过预设，记住的那份会过时。
        if (previous is not null) (StyleModel.GetConfiguredStyle() ?? previous).Apply();
        previous = null;
    }

    private void Save() => plugin.SavePluginConfig(options);

    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "search": OpenSearch(); break;
            case "config": OpenPanel(); break;
            // 出错关闭后再输一次命令应当是重试，而不是把它记成关闭
            default: if (halted) halted = false; else { options.Skin = !options.Skin; Save(); } break;
        }
    }

    // 搜索用到卫月的内部代码，卫月更新后可能对不上；出错时说明原因，不影响其他功能。
    private void OpenSearch()
    {
        try { search.ToggleSearch(); }
        catch (Exception exception) { log.Error(exception, T("快捷搜索打不开")); chat.PrintError(F($"[FFUI] 快捷搜索打不开：{exception.Message}")); }
    }

    private void OpenPanel() => panel.IsOpen = true;

    public void Dispose()
    {
        plugin.LanguageChanged -= Speak;
        plugin.UiBuilder.Draw -= Tick;
        plugin.UiBuilder.OpenMainUi -= OpenSearch;
        plugin.UiBuilder.OpenConfigUi -= OpenPanel;
        commands.RemoveHandler(Command); commands.RemoveHandler(OldCommand);
        windows.Detach();
        Restore();
        hooker.Dispose();
        large.Dispose();
        textures.Dispose();
    }
}
