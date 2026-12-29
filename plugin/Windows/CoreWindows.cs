using System.Numerics;
using Dalamud;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Windowing;

namespace EorzeaUi.Windows;

// 把卫月自带的窗口换成新排版，随时可以换回。
internal sealed class CoreWindows(GameArt art, QuickSearch quick, Options options, Action save, Action<Exception> report)
{
    private WindowSystem? system;
    private SettingsView? settings;
    private readonly List<(IWindow Original, RelayWindow Relay)> swapped = [];
    private volatile bool broken;
    private Action? restore;
    private static string? shared;

    // 换回原版后不自动重试：连着失败多半是卫月更新后内部结构变了，反复重试只会反复报错。关掉皮肤再打开算重新来过，不用重启游戏。
    public void Update(bool show)
    {
        if (!show) broken = false;
        if (broken || !show) { Detach(); return; }
        try { ShareTranslations(); if (system is null) Attach(); }
        catch (Exception exception) { Fail(exception); Detach(); }
    }

    private void Attach()
    {
        if (Service<DalamudInterface>.GetNullable() is not { } ui) return;
        system = ui.WindowSystem;
        var installer = Compat.Installer(ui.pluginWindow);
        Swap(ui.pluginWindow, new InstallerView(installer, art, quick, options, save).Draw, least: installer.Least);
        settings = new(ui.settingsWindow, new(art), quick);
        Swap(ui.settingsWindow, settings.Draw, quick.StopRecording, busy: () => quick.KeepOpen);
        Swap(ui.consoleWindow, new ConsoleView(ui.consoleWindow).Draw);
        Swap(ui.titleScreenMenuWindow, new TitleMenuView(ui.titleScreenMenuWindow, art).Draw);
        Swap(ui.dataWindow, new DataView(ui.dataWindow, new(art)).Draw);
        Swap(ui.pluginStatWindow, new StatView(ui.pluginStatWindow).Draw, title: () => T("插件性能"));
        var editor = new StyleEditorView(ui.styleEditorWindow, new(art));
        Swap(ui.styleEditorWindow, editor.Draw, editor.Closing);
        Enlarge(ui.dataWindow);
    }

    // 卫月查翻译时看的是“哪个程序集在调用”。运行时会把卫月的小函数直接并进我们的代码，调用方就成了这个插件，
    // 查不到语言包，界面上便出现“#DalamudSettingsVisual”这样的代号。给自己也登记一份卫月的语言包就都对了。
    // 快捷搜索在皮肤关着时也要用，所以由用到的地方各自调用；换了语言才重新登记。
    internal static void ShareTranslations()
    {
        if (Service<Localization>.GetNullable() is not { } own || Compat.Language(own) is not { } language || language == shared) return;
        shared = language;
        new Localization(own.locResourceDirectory, own.locResourcePrefix).SetupWithLangCode(language);
    }

    // 开发者工具原本第一次打开只有 400×300，放不下列表和内容。用户自己调过大小的话，仍以调过的为准。
    private void Enlarge(IWindow window)
    {
        var (size, limits) = (window.Size, window.SizeConstraints);
        window.Size = new(940, 640); window.SizeConstraints = new() { MinimumSize = new(560, 360) };
        restore = () => { window.Size = size; window.SizeConstraints = limits; };
    }

    private void Swap(IWindow original, Action draw, Action? closing = null, Func<string>? title = null, Func<bool>? busy = null, Vector2? least = null)
    {
        var relay = new RelayWindow(original, draw, Fail, closing, title, busy, least);
        Exchange(original, relay);
        swapped.Add((original, relay));
    }

    // 窗口外壳靠“上一帧是否打开”判断要不要走打开流程。新外壳要接着旧的记录，否则切换时已打开的设置窗口会重新读配置，丢掉还没保存的修改。
    private void Exchange(IWindow before, IWindow after)
    {
        var open = Compat.Host(system!, before).internalLastIsOpen;
        system!.RemoveWindow(before);
        system.AddWindow(after);
        Compat.Host(system, after).internalLastIsOpen = open;
    }

    private void Fail(Exception exception)
    {
        if (broken) return;
        broken = true; report(exception);
    }

    public void Detach()
    {
        foreach (var (original, relay) in swapped)
        {
            if (system!.Windows.Contains(relay)) Exchange(relay, original);
        }
        restore?.Invoke(); restore = null;
        swapped.Clear(); system = null; settings = null;
    }

    // 打开卫月设置里的“快捷搜索”页。窗口还是原版时没有这一页，返回 false。
    public bool ShowSearchPage()
    {
        if (settings is null || Service<DalamudInterface>.GetNullable() is not { } ui) return false;
        settings.ShowSearchPage(); ui.OpenSettings();
        return true;
    }
}
