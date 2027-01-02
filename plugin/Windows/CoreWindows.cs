using System.Numerics;
using Dalamud;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Windowing;

namespace EorzeaUi.Windows;

// 把卫月自带的窗口换成新排版，随时可以换回。
internal sealed class CoreWindows(InstallerKit kit, Action<Exception> report)
{
    private WindowSystem? system;
    private readonly List<Swapped> swapped = [];
    private readonly HashSet<IWindow> failed = [];
    private bool broken;
    private static string? shared;

    private sealed record Swapped(Replacement Source, RelayWindow Relay);

    // 换回原版后不自动重试：连着失败多半是卫月更新后内部结构变了，反复重试只会反复报错。关掉皮肤再打开算重新来过，不用重启游戏。
    public void Update(bool show)
    {
        if (!show) { broken = false; failed.Clear(); }
        if (broken || !show) { Detach(); return; }
        try
        {
            ShareTranslations();
            if (system is null) Attach();
            // 出错是在卫月逐个画窗口的途中发现的，那时不能改窗口列表，留到这里再换回
            if (swapped.Exists(Failed)) Return(Failed);
        }
        catch (Exception exception) { broken = true; report(exception); Detach(); }
    }

    // 卫月更新后往往只有一两个窗口对不上，其余的照常用新排版，所以每个窗口各自对接。
    // 必须各写成一个方法：运行到那个方法时才会去找它用到的内部类型，写在一起的话，缺一处就全都进不去。
    private void Attach()
    {
        if (Service<DalamudInterface>.GetNullable() is not { } ui) return;
        system = ui.WindowSystem;
        var errors = new List<Exception>();
        foreach (var make in (Func<DalamudInterface, Replacement?>[])[Installer, Settings, Console, TitleMenu, Data, Stats, StyleEditor])
        {
            try
            {
                if (make(ui) is { } replacement) Swap(replacement);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        if (errors.Count > 0) report(errors.Count == 1 ? errors[0] : new AggregateException(errors));
    }

    private Replacement Installer(DalamudInterface ui) => Compat.Installer(ui, kit);

    private Replacement Settings(DalamudInterface ui) => Compat.Settings(ui, kit);

    private static Replacement Console(DalamudInterface ui) => new(ui.consoleWindow, new ConsoleView(ui.consoleWindow).Draw);

    private Replacement TitleMenu(DalamudInterface ui) => new(ui.titleScreenMenuWindow, new TitleMenuView(ui.titleScreenMenuWindow, kit.Art).Draw);

    private Replacement Data(DalamudInterface ui) => new(ui.dataWindow, new DataView(ui.dataWindow, new(kit.Art)).Draw) { Restore = Enlarge(ui.dataWindow) };

    private static Replacement Stats(DalamudInterface ui) => new(ui.pluginStatWindow, new StatView(ui.pluginStatWindow).Draw) { Title = () => T("插件性能") };

    private Replacement? StyleEditor(DalamudInterface ui) => Compat.StyleEditor(ui, kit);

    // 是不是卫月更新后内部成员对不上。这种错重试没有用，要等 FFUI 更新
    internal static bool Outdated(Exception exception) => exception is TypeLoadException or MissingMemberException || exception is AggregateException many && many.InnerExceptions.Any(Outdated);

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
    private static Action Enlarge(IWindow window)
    {
        var (size, limits) = (window.Size, window.SizeConstraints);
        window.Size = new(940, 640); window.SizeConstraints = new() { MinimumSize = new(560, 360) };
        return () => { window.Size = size; window.SizeConstraints = limits; };
    }

    private void Swap(Replacement source)
    {
        var window = source.Window;
        var relay = new RelayWindow(window, source.Draw, exception => Fail(window, exception), source.Closing, source.Title, source.Busy);
        Exchange(window, relay);
        swapped.Add(new(source, relay));
    }

    // 窗口外壳靠“上一帧是否打开”判断要不要走打开流程。新外壳要接着旧的记录，否则切换时已打开的设置窗口会重新读配置，丢掉还没保存的修改。
    private void Exchange(IWindow before, IWindow after)
    {
        var open = Compat.Host(system!, before).internalLastIsOpen;
        system!.RemoveWindow(before);
        system.AddWindow(after);
        Compat.Host(system, after).internalLastIsOpen = open;
    }

    private void Fail(IWindow window, Exception exception) { if (failed.Add(window)) report(exception); }
    private bool Failed(Swapped item) => failed.Contains(item.Source.Window);

    private void Return(Predicate<Swapped> which)
    {
        foreach (var item in swapped.FindAll(which))
        {
            if (system!.Windows.Contains(item.Relay)) Exchange(item.Relay, item.Source.Window);
            item.Source.Restore?.Invoke();
        }
        swapped.RemoveAll(which);
    }

    public void Detach() { Return(_ => true); system = null; }

    // 打开卫月设置里的“快捷搜索”页。窗口还是原版，或者用的就是他自己的画面时，没有这一页，返回 false。
    public bool ShowSearchPage()
    {
        if (swapped.Find(x => x.Source.ShowSearchPage is not null) is not { } found || Service<DalamudInterface>.GetNullable() is not { } ui) return false;
        found.Source.ShowSearchPage!();
        ui.OpenSettings();
        return true;
    }
}
