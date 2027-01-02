using System.Globalization;
using System.Runtime.CompilerServices;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Interface;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Style;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace EorzeaUi.Windows;

// 国服卫月和国际服卫月内部不一样的地方收在这里；插件安装器、设置和样式编辑器差得太多，国服托管卫月自己的窗口（Hosted），国际服由我们重排（Windows/Global）。
// 只有一边用的放在 Windows/Chinese 和 Windows/Global，其他文件不分版本。
// 同一份源码按两边各编译一次（GLOBAL 是国际服），由编译器逐个核对用到的内部成员；运行时由 loader 选对应的那份。
internal static class Compat
{
#if GLOBAL
    // 国际服的安装器还是老排版，由我们重新排
    public static Replacement Installer(DalamudInterface ui, InstallerKit kit) => new(ui.pluginWindow, new InstallerView(new GlobalInstaller(ui.pluginWindow), kit).Draw);

    public static Replacement Settings(DalamudInterface ui, InstallerKit kit)
    {
        var view = new SettingsView(ui.settingsWindow, new(kit.Art), kit.Quick);
        return new(ui.settingsWindow, view.Draw) { Closing = kit.Quick.StopRecording, Busy = () => kit.Quick.KeepOpen, ShowSearchPage = view.ShowSearchPage };
    }

    public static Replacement? StyleEditor(DalamudInterface ui, InstallerKit kit)
    {
        var editor = new StyleEditorView(ui.styleEditorWindow, new(kit.Art));
        return new(ui.styleEditorWindow, editor.Draw) { Closing = editor.Closing };
    }

    // 说明里要写清楚从哪里点开快捷搜索、以后到哪里再看
    public static string SearchEntrance => T("也可以点插件安装器、卫月设置左上角的“快捷搜索”");
    public static string GuideEntrance => T("以后想再看，在“卫月设置 → 快捷搜索”里");

    // 国际服的仓库和自动更新在设置里管理，下面的 Unlisted 里有
    public static IEnumerable<(string Title, string Keywords, Action Open)> InstallerPages(DalamudInterface ui) => [];

    public static string DefaultRepo => PluginRepository.MainRepoUrl;

    // 官方仓库的图标统一放在卫月的服务器上，第三方插件的才按清单里的网址取
    private static bool ThirdParty(LocalPlugin? plugin, IPluginManifest manifest) => plugin?.IsThirdParty ?? manifest is RemotePluginManifest { SourceRepo.IsThirdParty: true };
    public static IDalamudTextureWrap? Icon(PluginImageCache cache, LocalPlugin? plugin, IPluginManifest manifest) => cache.TryGetIcon(plugin, manifest, ThirdParty(plugin, manifest), out var icon, out _) ? icon : null;
    public static IDalamudTextureWrap?[] Images(PluginImageCache cache, LocalPlugin? plugin, IPluginManifest manifest) => cache.TryGetImages(plugin, manifest, ThirdParty(plugin, manifest), out var images) ? images : [];

    public static WindowHost Host(WindowSystem system, IWindow window) => system.windowHosts.First(x => x.Window == window);

    // 国际服不记语言代号，只留下对应的区域信息。用卫月自己的换算反查，免得区域的缩写和它的代号对不上（繁体叫 tw，挪威语叫 no）
    public static string? Language(Localization own) => own.DalamudLanguageCultureInfo is not { } now ? null
        : Localization.ApplicableLangCodes.FirstOrDefault(code => Localization.GetCultureInfoFromLangCode(code).Equals(now)) ?? "en";

    // 国际服的样式没有复制方法，存成分享码再读回来，就是一份互不影响的副本
    public static StyleModel Copy(StyleModel model) => StyleModel.Deserialize(model.Serialize())!;
    // 国际服每次取标准样式都是新建的，不用再复制
    public static DalamudColors StandardColors() => StyleModelV1.DalamudStandard.BuiltInColors!;

    // 与国际服原版相同：菜单画着的时候一直由它决定鼠标指针用哪一种；字体也由它自己重建
    public static void LeaveTitleMenu(TitleScreenMenuWindow window) { }
    public static void RefreshTitleFont(TitleScreenMenuWindow window) { }
    public static void TitleCursor(TitleScreenMenuWindow window, bool hovered) => Service<InterfaceManager>.Get().OverrideGameCursor = !hovered;

#else
    // 国服的窗口几天就改一次内部结构，所以画面直接用它自己的，只换画法。
    // 窗口按标题里的固定代号去找，用的都是公开接口，它的类怎么改名、怎么拆都接得上
    public static Replacement Installer(DalamudInterface ui, InstallerKit kit) => Hosted(ui, kit, InstallerId);
    public static Replacement Settings(DalamudInterface ui, InstallerKit kit) => Hosted(ui, kit, "###XlSettings2");

    // 编辑样式时皮肤会整个让开，看到的本来就是他自己的画面，没有要换的
    public static Replacement? StyleEditor(DalamudInterface ui, InstallerKit kit) => null;

    private const string InstallerId = "###XlPluginInstaller";

    private static Replacement Hosted(DalamudInterface ui, InstallerKit kit, string id)
    {
        var window = ui.WindowSystem.Windows.First(x => x.WindowName.Contains(id));
        var button = kit.Quick.TitleButton();
        window.TitleBarButtons.Add(button);
        return new(window, kit.Host.Wrap(window)) { Restore = () => window.TitleBarButtons.Remove(button) };
    }

    // 说明里要写清楚从哪里点开快捷搜索、以后到哪里再看
    public static string SearchEntrance => T("也可以点插件安装器、卫月设置标题栏上的放大镜");
    public static string GuideEntrance => T("以后想再看，输入 /ffui config");

    // 国服把仓库、方案、自动更新都搬进了安装器，搜到后直接打开那一页。
    // 这几个方法不是公开接口，按名字去找：他改了名，快捷搜索里少一条，其余照常
    public static IEnumerable<(string Title, string Keywords, Action Open)> InstallerPages(DalamudInterface ui)
    {
        var window = ui.WindowSystem.Windows.Select(Inner).First(x => x.WindowName.Contains(InstallerId));
        (string Title, string Keywords, string Method, string? Tab)[] pages =
        [
            ("插件仓库", "第三方 添加 网址 库 repo", "OpenToRepositories", null),
            ("插件方案", "合集 切换 角色 profile collection", "OpenToProfiles", null),
            ("插件自动更新", "测试版 auto update testing", "OpenToSettings", "General"),
            ("本地插件", "开发版 路径 dev", "OpenToSettings", "LocalPlugins"),
        ];
        foreach (var (title, keywords, name, tab) in pages)
        {
            if (window.GetType().GetMethod(name) is not { } method) continue;
            object[] arguments = [];
            if (tab is not null)
            {
                // 子分页也按名字认，没有这一页就不列
                if (method.GetParameters() is not [{ ParameterType: { IsEnum: true } tabs }] || !Enum.TryParse(tabs, tab, out var page)) continue;
                arguments = [page];
            }
            yield return (title, keywords, () => method.Invoke(window, arguments));
        }
    }

    // 换上新画法以后，窗口列表里的是替身
    private static IWindow Inner(IWindow window) => window is RelayWindow relay ? relay.Inner : window;

    // 取图标的方法也常改。单独编译成一个方法，对不上时只有这里出错，快捷搜索会改用默认图标
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IDalamudTextureWrap? Icon(PluginImageCache cache, LocalPlugin? plugin, IPluginManifest manifest) => cache.TryGetIcon(plugin, manifest, out var icon, out _) ? icon : null;

    public static WindowHost Host(WindowSystem system, IWindow window) => system.GetWindowHost(window)!;
    public static string? Language(Localization own) => own.CurrentLanguageCode;

    public static StyleModel Copy(StyleModel model) => model.Clone();
    public static DalamudColors StandardColors() => StyleModelV1.DalamudStandard.BuiltInColors!.Clone();

    // 指着菜单时用普通鼠标指针，移开再还给游戏，与原版相同
    public static void LeaveTitleMenu(TitleScreenMenuWindow window) => window.RestoreCursorOverride();
    public static void TitleCursor(TitleScreenMenuWindow window, bool hovered)
    {
        if (!hovered) { window.RestoreCursorOverride(); return; }
        if (Service<InterfaceManager>.GetNullable() is not { OverrideGameCursor: true } manager) return;
        manager.OverrideGameCursor = false; window.restoreCursorOverride = true;
    }
    // 字体里只有菜单项用到的字，项目变了要重建
    public static void RefreshTitleFont(TitleScreenMenuWindow window)
    {
        if (!window.fontRebuildPending || window.titleScreenMenu.PluginEntries.Count == 0) return;
        window.fontRebuildPending = false;
        if (window.myFontHandle.IsValueCreated) window.privateAtlas.BuildFontsAsync();
    }
#endif
}
