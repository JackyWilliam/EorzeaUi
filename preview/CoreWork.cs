using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Interface.Internal;
using Dalamud.Interface.Internal.Windows;
using Dalamud.Interface.Internal.Windows.PluginInstaller;
using Dalamud.Interface.Internal.Windows.Settings;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.ManagedFontAtlas.Internals;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.IoC.Internal;
using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Profiles;
using Dalamud.Plugin.Internal.Types;
using Dalamud.Plugin.Internal.Types.Manifest;
using Dalamud.Plugin.Ipc.Internal;
using Dalamud.Storage.Assets;
using Dalamud.Utility;
using EorzeaUi;
using EorzeaUi.Windows;

// 用卫月自己的 PluginInstallerWindow、SettingsWindow 和 WindowSystem 跑重排后的窗口。
// 只有插件清单和依赖游戏的服务是假的；配置是全新的内存对象，不读写用户的 dalamudConfig.json。
internal static unsafe partial class CoreWork
{
    private sealed class Wrap(ulong id, int width, int height) : IDalamudTextureWrap
    {
        public ImTextureID Handle { get; } = new(id);
        public int Width => width;
        public int Height => height;
        public void Dispose() { }
    }

    // 卫月的字体服务要靠游戏渲染设备，这里用代理返回已经建好的字体。
    public class Fake : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Answer = (_, _) => null;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => Answer(method!, args) ?? (method!.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null);
    }

    private static T Make<T>(Func<MethodInfo, object?[]?, object?> answer) where T : class
    {
        var made = DispatchProxy.Create<T, Fake>(); ((Fake)(object)made).Answer = answer; return made;
    }

    private sealed class Handle(IFontHandleManager manager) : FontHandle(manager);

    private static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static void Set(object target, string name, object? value)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
            foreach (var field in new[] { name, $"<{name}>k__BackingField" })
                if (type.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } found) { found.SetValue(target, value); return; }
        throw new MissingFieldException(target.GetType().Name, name);
    }

    // 已加载的插件都有主窗口和设置窗口，这样“打开”“设置”按钮也会出现。
    private static Dalamud.Plugin.DalamudPluginInterface Interface()
    {
        var builder = Blank<Dalamud.Interface.UiBuilder>(); builder.OpenMainUi += () => { }; builder.OpenConfigUi += () => { };
        var made = Blank<Dalamud.Plugin.DalamudPluginInterface>(); Set(made, "uiBuilder", builder); return made;
    }

    private static ImGuiIOPtr io;
    private static NativeUiRasterizer raster = null!;
    private static WindowSystem system = null!;
    private static string output = "";
    private static bool down;
    private static int thrown;

    private static void Frame(Vector2 mouse, bool press = false)
    {
        io.AddMousePosEvent(mouse.X, mouse.Y);
        if (press != down) { io.AddMouseButtonEvent(0, press); down = press; }
        texts.Clear(); places.Clear(); ImGui.NewFrame(); system.Draw(); notices?.Draw(); ImGui.Render(); Joined();
    }

    // 每个窗口的绘制命令必须首尾相接、正好用完全部索引。皮肤会往前面插东西，接不上时表格里的内容会全部画花。
    private static int lists, broken, kept;
    private static void Joined()
    {
        var data = ImGui.GetDrawData();
        for (var n = 0; n < data.CmdListsCount; n++)
        {
            ImDrawListPtr list = data.CmdLists[n]; var next = 0u; var good = true;
            // 弹出对话框时，ImGui 自己会在最后把压暗背景的那块方片（6 个索引）挪到最前，这时内容都画完了，不算错
            var dim = list.CmdBuffer.Size > 0 && list.CmdBuffer[0].ElemCount == 6 && list.CmdBuffer[0].IdxOffset + 6 == list.IdxBuffer.Size && list.IdxBuffer.Size > 6;
            for (var i = dim ? 1 : 0; i < list.CmdBuffer.Size; i++) 
            {
                // 数量是无符号的，算成负数时加起来照样对得上，所以每条都要单独看有没有超出索引总数
                var command = list.CmdBuffer[i]; good &= command.ElemCount == 0 || command.IdxOffset == next && (ulong)command.IdxOffset + command.ElemCount <= (ulong)list.IdxBuffer.Size; next += command.ElemCount;
            }
            lists++; if (good && next == list.IdxBuffer.Size - (dim ? 6 : 0)) continue;
            // 说清是哪个窗口，才好找原因
            if (broken++ < 3) Console.WriteLine($"接不上: {System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)list.Handle->OwnerName)} 索引 {list.IdxBuffer.Size} 命令 {string.Join(" ", Enumerable.Range(0, list.CmdBuffer.Size).Select(i => $"{list.CmdBuffer[i].IdxOffset}+{list.CmdBuffer[i].ElemCount}"))}");
        }
    }

    // 记下这一帧画出来的每段文字和中心位置，检查时按文字找按钮去点，排版改了也不用重新量坐标。
    // 导出的 AddText 只给外部调用；ImGui 自己的控件走另外三个内部函数，所以四处都要接。
    private delegate void AddFn(nint list, nint font, float size, Vector2 at, uint color, byte* begin, byte* end, float wrap, Vector4* clip);
    private delegate void ShortFn(nint list, Vector2 at, uint color, byte* begin, byte* end);
    private delegate void TextFn(Vector2 at, byte* begin, byte* end, byte hide);
    private delegate void WrapFn(Vector2 at, byte* begin, byte* end, float wrap);
    private delegate void ClipFn(nint list, Vector2* min, Vector2* max, byte* begin, byte* end, Vector2* size, Vector2* align, Vector4* clip);
    private static readonly List<(string Text, Vector2 At)> texts = [];
    // 量深浅要的是字本身的位置；上面那份对列表行记的是整行的中心，那是给点击用的
    private static readonly List<(string Text, Vector2 At)> places = [];
    private static void Watch(nint cimgui)
    {
        string Read(byte* begin, byte* end)
        {
            var length = 0; while (end != null ? begin + length < end : begin[length] != 0) length++;
            return System.Text.Encoding.UTF8.GetString(begin, length).Split("##")[0];
        }
        void Note(string text, Vector2 at, float wrap = 0) { if (text.Length == 0) return; if (wrap <= 0) Record(text, at); /* 会换行的不算放不下 */ at += ImGui.CalcTextSize(text) / 2; texts.Add((text, at)); places.Add((text, at)); }
        var hooks = new Work.Direct(); AddFn? add = null; ShortFn? brief = null; TextFn? plain = null; WrapFn? wrapped = null; ClipFn? clipped = null;
        add = hooks.Hook<AddFn>(System.Runtime.InteropServices.NativeLibrary.GetExport(cimgui, "ImDrawList_AddText_FontPtr"), (list, font, size, at, color, begin, end, wrap, clip) => { Note(Read(begin, end), at, wrap); add!(list, font, size, at, color, begin, end, wrap, clip); });
        brief = hooks.Hook<ShortFn>(System.Runtime.InteropServices.NativeLibrary.GetExport(cimgui, "ImDrawList_AddText_Vec2"), (list, at, color, begin, end) => { Note(Read(begin, end), at); brief!(list, at, color, begin, end); });
        plain = hooks.Hook<TextFn>(CimguiTargets.Resolve(cimgui, "igRenderText"), (at, begin, end, hide) => { Note(Read(begin, end), at); plain!(at, begin, end, hide); });
        wrapped = hooks.Hook<WrapFn>(CimguiTargets.Resolve(cimgui, "igRenderTextWrapped"), (at, begin, end, wrap) => { Note(Read(begin, end), at, wrap); wrapped!(at, begin, end, wrap); });
        clipped = hooks.Hook<ClipFn>(CimguiTargets.Resolve(cimgui, "igRenderTextClippedEx"), (list, min, max, begin, end, size, align, clip) => { Record(Read(begin, end), *min + new Vector2(align != null ? Math.Max(0, (max->X - min->X - (size != null ? size->X : ImGui.CalcTextSize(Read(begin, end)).X)) * align->X) : 0, align != null ? Math.Max(0, (max->Y - min->Y - (size != null ? size->Y : 16)) * align->Y) : 0), *max); texts.Add((Read(begin, end), (*min + *max) / 2)); { var text = Read(begin, end); var wide = size != null ? *size : ImGui.CalcTextSize(text); places.Add((text, *min + Vector2.Max(Vector2.Zero, *max - *min - wide) * (align != null ? *align : Vector2.Zero) + wide / 2)); } clipped!(list, min, max, begin, end, size, align, clip); });
    }
    private static nint clip = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8("");
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void SetClip(void* user, byte* text) => clip = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)text) ?? "");
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static byte* GetClip(void* user) => (byte*)clip;
    private static bool Has(string text) => texts.Any(x => x.Text == text);
    // nth 从 0 数起，-1 是最后一个
    private static Vector2 TextAt(string text, int nth = 0)
    {
        var found = texts.Where(x => x.Text == text).ToList();
        if (found.Count == 0) throw new InvalidOperationException($"画面上没有“{text}”：{string.Join("|", texts.Select(x => x.Text).Take(80))}");
        return found[nth < 0 ? ^1 : nth].At;
    }
    private static void Tap(string text, int nth = 0) { var at = TextAt(text, nth); Click(at.X, at.Y); }

    private static readonly Vector2 Away = new(1175, 795);
    private static void Idle(int frames = 4) { for (var i = 0; i < frames; i++) Frame(Away); }
    private static void Click(float x, float y) { Vector2 at = new(x, y); Frame(at); Frame(at); Frame(at, true); Frame(at); Idle(); }
    private static void Right(float x, float y) { Vector2 at = new(x, y); Frame(at); Frame(at); io.AddMouseButtonEvent(1, true); Frame(at); io.AddMouseButtonEvent(1, false); Frame(at); Frame(at); Frame(at); }
    private static void Shot(string name) { raster.Save(ImGui.GetDrawData(), Path.Combine(output, name + ".png")); Placed(name); Console.WriteLine("已渲染 " + name); }

    // 连同每段文字的位置一起存下来，contrast.py 照着图片逐段量文字和底色差多少，不靠肉眼找看不清的字
    private static void Placed(string name)
        => File.WriteAllLines(Path.Combine(output, name + ".txt"), places.Select(x => (x.Text.Split('\n')[0], x.At, Size: ImGui.CalcTextSize(x.Text))).Where(x => x.Item1.Length > 0 && x.Size.Y < 30).Select(x => $"{x.At.X:0} {x.At.Y:0} {x.Size.X:0} {x.Size.Y:0} {x.Item1}"));

    public static int Run(nint cimgui, string sqpack, string folder)
    {
        output = folder;
        // Service<T>.Get() 会一直等没提供的服务。超时后取消它的等待，异常堆栈会直接指出缺哪一个。
        // 卫月的窗口外壳会吞掉绘制异常，所以在抛出时就记下来。
        var seen = new HashSet<string>();
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            var at = string.Join("\n", new System.Diagnostics.StackTrace(1).ToString().Split('\n').Where(x => !x.Contains("System.")).Take(9));
            lock (seen) if (seen.Count < 8 && seen.Add(e.Exception.GetType().Name + at)) { thrown++; Console.WriteLine($"[抛出] {e.Exception.GetType().Name}: {e.Exception.Message}\n{at}"); }
        };
        var watchdog = new Timer(_ => { Console.WriteLine("超时，取消等待中的服务"); ((CancellationTokenSource)typeof(ServiceManager).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.FieldType == typeof(CancellationTokenSource)).GetValue(null)!).Cancel(); }, null, 30000, Timeout.Infinite);
        var assets = Path.Combine(Program.Home, "dalamudAssets", "dev", "UIRes");
        // 绑定层只有 InputTextEx 用 DllImport，离线时会另外载入卫月目录里的那份 cimgui，没有上下文就崩溃；指回正在用的这一份。
        System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(ImGui).Assembly, (name, _, _) => name.StartsWith("cimgui", StringComparison.OrdinalIgnoreCase) ? cimgui : 0);
        ImGui.CreateContext(); Watch(cimgui); Listen(cimgui);
        io = ImGui.GetIO();
        // 测试用自己的剪贴板：几组同时跑会互相覆盖，也不该冲掉用户正在复制的东西
        io.Handle->SetClipboardTextFn = (delegate* unmanaged[Cdecl]<void*, byte*, void>)&SetClip; io.Handle->GetClipboardTextFn = (delegate* unmanaged[Cdecl]<void*, byte*>)&GetClip;
        io.IniFilename = null; io.LogFilename = null; io.DisplaySize = new(1180, 800); io.DeltaTime = 1f / 60;
        ushort* ranges = stackalloc ushort[] { 0x20, 0x024f, 0x2000, 0x30ff, 0x4e00, 0x9fff, 0xff00, 0xffef, 0 };
        ushort* icons = stackalloc ushort[] { 0xe000, 0xf8ff, 0 };
        ushort* more = stackalloc ushort[] { 0x20, 0x052f, 0x1100, 0x11ff, 0x2000, 0x318f, 0x4e00, 0x9fff, 0xac00, 0xd7a3, 0xff00, 0xffef, 0 }; // 其他语言还要西里尔字母和谚文
        Lang.Use(LangCode); if (LangCode != "zh") Noto(assets, 16, more); else
        io.Fonts.AddFontFromFileTTF(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc"), 16, default, ranges);
        var iconFont = io.Fonts.AddFontFromFileTTF(Path.Combine(assets, "FontAwesome710FreeSolid.otf"), 16, default, icons);
        // 标题菜单的字体在卫月里只含菜单项用到的字，这里照做
        var letters = TitleNames.Distinct().Order().SelectMany(c => new[] { (ushort)c, (ushort)c }).Append((ushort)0).ToArray();
        fixed (ushort* some = letters) { titleFont = io.Fonts.AddFontFromFileTTF(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc"), 24, default, some); }
        // 搜索框的大字体在游戏里字是全的，这里只放测试会打的字，省得每次都烘焙两万个字
        var typed = (T("搜索插件、设置或命令") + "搜索插件、设置或命令悬浮窗战斗任务栏翻译口合并外观仓库倒计时声音与播报更新字体示例快捷键" + new string([.. Enumerable.Range(32, 95).Select(c => (char)c)])).Distinct().Order().SelectMany(c => new[] { (ushort)c, (ushort)c }).Append((ushort)0).ToArray();
        fixed (ushort* some = typed) { largeFont = LangCode != "zh" ? Noto(assets, 24, some) : io.Fonts.AddFontFromFileTTF(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc"), 24, default, some); io.Fonts.Build(); }
        var game = new Lumina.GameData(sqpack); if (LangCode != "zh") foreach (var font in new[] { io.Fonts.Fonts[0], largeFont }) Widen(font, game);
        raster = new(io.Fonts); Pages(io.Fonts, raster);
        var ids = new Dictionary<string, ImTextureID>(); var next = 3000ul;
        Wrap Texture(string path)
        {
            var file = game.GetFile<Lumina.Data.Files.TexFile>(path) ?? throw new FileNotFoundException(path);
            var rgba = file.ImageData.ToArray(); for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
            var wrap = new Wrap(next++, file.Header.Width, file.Header.Height); raster.AddTexture(wrap.Handle, rgba, wrap.Width, wrap.Height); return wrap;
        }
        foreach (var name in GameArt.Files) ids.Add(name, Texture(GameArt.PathFor(name, true)).Handle);
        var art = new GameArt(n => ids.TryGetValue(n, out var id) ? id : null);
        gauge = ids["Parameter_Gauge"];
        // 图标和截图用游戏自带图标代替，只为看版面。
        Wrap GameIcon(int id) => Texture($"ui/icon/{id / 1000 * 1000:000000}/{id:000000}_hr1.tex");

        Services(iconFont, assets, GameIcon);
        var style = EorzeaStyle.Build(true); style.Apply();
        Exception? error = null;
        var hooks = new SkinHooks(cimgui, new Work.Direct(), art, e => error = e)
        {
            Base = [.. Enumerable.Range(0, (int)ImGuiCol.Count).Select(i => style.Colors[((ImGuiCol)i).ToString()])],
            Enabled = true, Warn = e => Console.WriteLine("换深浅出错: " + e),
        };

        var ui = Service<DalamudInterface>.Get(); var installer = ui.pluginWindow; var settings = ui.settingsWindow;
        var options = new Options { Grouped = true }; var hotkey = new SearchHotkey(options, keys.Contains); SearchBox box = null!; OptionsWindow panel = null!; GuideWindow guide = null!; CoreWindows core = null!;
        var quick = new QuickSearch(options, hotkey, art, () => box.ToggleSearch(), () => guide.IsOpen = true, () => { }); core = new CoreWindows(art, quick, options, () => { }, e => error ??= e);
        // 皮肤关着时只用搜索，设置名称也不能是代号
        Service<CallGate>.Provide((CallGate)typeof(CallGate).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)[0].Invoke([])); // 接口走卫月真正的通道
        var lone = new SearchBox(new(), new(Gates), art, () => { }, () => { }, Large, () => { });
        box = new(options, new(Gates), art, () => panel.IsOpen = true, () => { if (!core.ShowSearchPage()) panel.IsOpen = true; }, Large, () => kept++); panel = new(options, quick, () => { }); var saved = 0; guide = new(options, art, () => box.ToggleSearch(), () => core.ShowSearchPage(), () => saved++);
        // 卫月的翻译按调用方查找：没登记时从这里查只能得到代号，换上新窗口后应当查得到。
        Console.WriteLine("登记前: " + CheapLoc.Loc.Localize("DalamudSettingsVisual", "Look & Feel"));
        lone.ToggleSearch(); lone.Find("外观"); Console.WriteLine($"没换窗口时搜“外观”: {lone.Results.Count} 条，代号 {lone.Results.Count(x => x.Title.StartsWith('#') || x.Where.Contains('#'))} 条");
        installer.SizeCondition = settings.SizeCondition = ImGuiCond.Always;
        installer.IsOpen = true; settings.IsOpen = false; installer.Position = new(20, 20); installer.Size = new(1140, 760);
        Idle(6); var only = Environment.GetEnvironmentVariable("ONLY"); if (only is null or "rest") Shot("安装器-原版排版"); // 几组同时跑时不能写同一张图

        core.Update(true);
        Console.WriteLine("替换后窗口: " + string.Join(", ", system.Windows.Select(x => x.GetType().Name)));
        Idle(6); if (only is null or "rest") Shot("安装器-新排版");
        Console.WriteLine("登记后: " + CheapLoc.Loc.Localize("DalamudSettingsVisual", "Look & Feel"));
        // 分开跑时每一组各用一个进程，几组可以同时进行
        if (only is null or "nav") { Menus(installer); Others(installer); TitleBar(installer); Notices(installer); WrathSide(installer); NyaSide(installer); Packed(installer); Inks(installer); Updating(installer, core, art, quick); Navigation(ui); }
        if (only is null or "tools") { Tools(ui, core); Styles(ui, hooks, style, core); }
        if (only is null or "freeze") Racing(installer); // 单独一组：真卡死时只结束这一个进程
        if (only is "words") { system.AddWindow(box); system.AddWindow(panel); system.AddWindow(guide); Words(ui, hooks, box, panel, guide, core, game, style); }
        if (only is not null and not "rest") { Console.WriteLine($"绘制命令首尾相接: 查了 {lists} 个绘制列表，接不上 {broken} 个；界面断言 {asserts} 次"); Console.WriteLine(error is null ? "无异常" : error.ToString()); return error is null ? 0 : 1; }
        system.AddWindow(box); system.AddWindow(panel); system.AddWindow(guide);
        guide.IsOpen = true; Idle(6); Shot("说明"); Tap("知道了"); Console.WriteLine($"说明点“知道了”: 打开={guide.IsOpen}，记为看过={options.GuideSeen}，保存 {saved} 次");
        guide.IsOpen = true; Idle(6); Tap("试一试"); Idle(12); Console.WriteLine($"说明点“试一试”: 说明={guide.IsOpen}，搜索框={box.IsOpen}，保存 {saved} 次"); Press(ImGuiKey.Escape); Idle(12);
        guide.IsOpen = true; Idle(6); Tap("改快捷键"); Idle(6); Console.WriteLine($"说明点“改快捷键”: 看到改键页={Has("用快捷键打开快捷搜索")}"); Tap("查看使用说明"); Idle(6); Console.WriteLine("设置里再打开说明=" + guide.IsOpen); Tap("知道了"); settings.IsOpen = false; Idle();
        installer.Size = new(830, 570); Idle(6); Shot("安装器-最小"); installer.Size = new(1140, 760); Idle(6);
        Entrances(ui, box, options, hotkey); Waiting(installer); Extra(ui); Search(ui, box, panel, options, hotkey, core);
        // 编辑样式时皮肤会让开，搜索框和等待对话框要能用普通颜色画
        system.AddWindow(box); hooks.Enabled = false; Idle(); box.ToggleSearch(); Idle(12); Shot("皮肤让开-搜索"); box.ToggleSearch(); Idle(12);
        installer.IsOpen = true; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.InProgress; Idle(40); Shot("皮肤让开-等待"); installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Idle; Idle(60);
        guide.IsOpen = true; Idle(6); Shot("皮肤让开-说明"); guide.IsOpen = false; Idle();
        hooks.Enabled = true; system.RemoveWindow(box); Idle();
        installer.IsOpen = true; Idle(6);
        Scenario(installer, settings, core, options);

        core.Detach();
        Console.WriteLine("还原后窗口: " + string.Join(", ", system.Windows.Select(x => x.GetType().Name)));
        settings.IsOpen = false; installer.IsOpen = true; Idle();
        watchdog.Dispose();
        Console.WriteLine(error is null ? "无异常" : error.ToString());
        return error is null ? 0 : 1;
    }

    // 照着 DACT 悬浮窗写：深色底、浅色字，菜单、提示和下拉都不指定底色
    private sealed class MeterLike() : Window("战斗统计", ImGuiWindowFlags.NoTitleBar)
    {
        public bool Light; public string Seen = ""; private int pick; private bool on = true;
        public override void PreDraw()
        {
            if (Light) return;
            ImGui.PushStyleColor(ImGuiCol.Text, Vector4.One); ImGui.PushStyleColor(ImGuiCol.TextDisabled, new Vector4(.65f, .70f, .76f, 1)); ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.05f, .07f, .12f, 1));
            ImGui.PushStyleColor(ImGuiCol.Separator, new Vector4(.50f, .42f, .24f, .75f)); ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(.15f, .21f, .29f, 1));
        }
        public override void PostDraw() { if (!Light) ImGui.PopStyleColor(5); }
        public override void Draw()
        {
            ImGui.Text("1  埃斯蒂  8,230"); ImGui.SetNextItemWidth(160); ImGui.Combo("##way", ref pick, ["名称", "最近更新"], 2); ImGui.Text("悬停看提示"); if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.Text("提示文字"); ImGui.TextDisabled("次要文字"); ImGui.EndTooltip(); }
            var colors = ImGui.GetStyle().Colors.ToArray();
            if (ImGui.BeginPopupContextWindow("row"))
            {
                foreach (var item in new[] { "查看技能与承伤明细", "查看治疗与过量明细", "查看死亡回放" }) ImGui.MenuItem(item);
                ImGui.Separator(); ImGui.MenuItem("复制全队摘要（单行）", "Ctrl+C"); ImGui.MenuItem("已勾选", "", ref on); ImGui.MenuItem("不能点", "", false, false); ImGui.Checkbox("复选框", ref on); ImGui.Button("按钮");
                if (ImGui.BeginMenu("发送到游戏聊天")) { ImGui.MenuItem("小队"); ImGui.MenuItem("默语"); ImGui.EndMenu(); }
                ImGui.EndPopup();
            }
            if (!colors.AsSpan().SequenceEqual(ImGui.GetStyle().Colors)) Seen = "菜单画完颜色没有还原";
        }
    }

    // 别的插件的窗口。左边照 Wrath Combo 的侧边栏和常见的树形列表，右边照 Nameplate Debuffs：每一项写死 90 宽，窗口写死 500 宽。
    private sealed class PluginLike() : Window("别人的插件")
    {
        public int Page, Count = 10, Zero, Big = 1234, Wide = 100, Leaf = 1; public float Fraction = .125f; public string Name = "abc"; private bool on = true; private Vector2 offset = new(27, 30);
        public override void Draw()
        {
            if (ImGui.BeginChild("左", new Vector2(150, 0), true))
            {
                foreach (var (name, i) in new[] { "PvE 功能", "PvP 功能", "自动循环", "设置", "关于" }.Select((x, i) => (x, i))) { if (ImGui.Selectable(name, Page == i)) Page = i; ImGui.Spacing(); }
                ImGui.Separator();
                if (ImGui.TreeNodeEx("分组", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanFullWidth))
                {
                    foreach (var i in new[] { 0, 1, 2 }) if (ImGui.TreeNodeEx("条目" + i, ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | (Leaf == i ? ImGuiTreeNodeFlags.Selected : 0)) && ImGui.IsItemClicked()) Leaf = i;
                    ImGui.TreePop();
                }
            }
            ImGui.EndChild(); ImGui.SameLine(); ImGui.BeginGroup();
            if (ImGui.BeginTable("表", 3, ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("a", ImGuiTableColumnFlags.WidthFixed); ImGui.TableSetupColumn("b", ImGuiTableColumnFlags.WidthFixed); ImGui.TableSetupColumn("c", ImGuiTableColumnFlags.WidthStretch);
                void Row(string name, ref int value) { ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.Checkbox(name, ref on); ImGui.TableNextColumn(); ImGui.SetNextItemWidth(90); ImGui.InputInt("Max time (min)##" + name, ref value, 5); ImGui.TableNextColumn(); ImGui.Checkbox("Hide Permanent##" + name, ref on); }
                Row("Debuffs", ref Count); Row("Your Buffs", ref Zero); Row("Special", ref Big);
                ImGui.EndTable();
            }
            ImGui.PushItemWidth(200); ImGui.InputInt("Update Interval (ms)", ref Wide, 10); ImGui.DragFloat2("Offset", ref offset); ImGui.InputFloat("小数", ref Fraction); ImGui.InputText("文字", ref Name, 60); ImGui.PopItemWidth();
            ImGui.SetNextItemWidth(44); ImGui.InputText("窄文字框", ref Name, 60); ImGui.SetNextItemWidth(60); ImGui.DragInt("窄拖动条", ref Count);
            ImGui.EndGroup();
        }
    }

    // 标题栏按钮：插件自己加的齿轮和红心、卫月的菜单、收起、关闭
    private sealed class Titled : Window
    {
        public int Gear; public Titled() : base("标题栏按钮很多的插件")
        {
            TitleBarButtons.Add(new() { Icon = Dalamud.Interface.FontAwesomeIcon.Heart, IconColor = new Vector4(.86f, .2f, .2f, 1), IconOffset = new(2, 1), Priority = 2, Click = _ => { }, ShowTooltip = () => ImGui.SetTooltip("支持作者") });
            TitleBarButtons.Add(new() { Icon = Dalamud.Interface.FontAwesomeIcon.Cog, IconOffset = new(2, 1), Priority = 1, Click = _ => Gear++, ShowTooltip = () => ImGui.SetTooltip("插件设置") });
        }
        public override void Draw() { ImGui.Text("正文"); ImGui.Button("普通按钮"); }
    }

    private static void TitleBar(PluginInstallerWindow installer)
    {
        installer.IsOpen = false; var config = Service<DalamudConfiguration>.Get(); var usual = config.EnablePluginUiAdditionalOptions; config.EnablePluginUiAdditionalOptions = true;
        var other = new Titled { IsOpen = true, Position = new(40, 40), Size = new(420, 180), SizeCondition = ImGuiCond.Always }; system.AddWindow(other); Idle(8); Shot("标题栏-平时");
        var right = 460f; float[] at = [right - 12, right - 36, right - 60, right - 86, right - 112]; var style = (ImGui.GetStyle().ItemInnerSpacing, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonHovered], ImGui.GetStyle().FramePadding);
        foreach (var (name, i) in new[] { "关闭", "收起", "菜单", "红心", "齿轮" }.Select((x, i) => (x, i))) { for (var n = 0; n < 6; n++) Frame(new(at[i], 54)); Shot("标题栏-指着" + name); }
        Click(at[4], 54); Console.WriteLine($"标题栏点齿轮: {other.Gear} 次（应为 1）");
        Click(at[2], 54); Idle(4); Shot("标题栏-菜单打开"); Console.WriteLine($"标题栏点菜单: 弹出={ImGui.GetCurrentContext().OpenPopupStack.Size > 0}（应为 True）"); Click(700, 600); Idle(4);
        Click(at[1], 54); Idle(4); Shot("标题栏-收起后"); Console.WriteLine($"标题栏点收起: 收起={ImGuiP.FindWindowByName(other.WindowName).Collapsed}（应为 True）"); Click(at[1], 54); Idle(4); Console.WriteLine($"再点一次: 收起={ImGuiP.FindWindowByName(other.WindowName).Collapsed}（应为 False）");
        // 原来收起按钮的点击范围盖着关闭按钮的左半边，点那里会变成收起
        Click(at[0] - 7, 54); Idle(4); Console.WriteLine($"点关闭按钮的左边缘: 打开={other.IsOpen}（应为 False）");
        Console.WriteLine($"标题栏画完样式还原: {style == (ImGui.GetStyle().ItemInnerSpacing, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonHovered], ImGui.GetStyle().FramePadding)}（应为 True）");
        system.RemoveWindow(other); config.EnablePluginUiAdditionalOptions = usual; installer.IsOpen = true; Idle(6);
    }

    private static void Others(PluginInstallerWindow installer)
    {
        installer.IsOpen = false; var other = new PluginLike { IsOpen = true, Position = new(40, 40), Size = new(760, 420), SizeCondition = ImGuiCond.Always }; system.AddWindow(other); Idle(8); Shot("插件-平时");
        // 悬停要一步步亮起来，移开后一步步暗下去；点击照常有效
        var row = TextAt("自动循环"); for (var i = 0; i < 12; i++) Frame(row); Shot("插件-悬停侧边栏"); for (var i = 0; i < 4; i++) Frame(Away); Shot("插件-刚移开"); Idle(12); Shot("插件-移开后");
        Click(row.X, row.Y); Console.WriteLine("点侧边栏后选中第几项: " + other.Page + "（应为 2）"); var leaf = TextAt("条目2"); for (var i = 0; i < 12; i++) Frame(leaf); Shot("插件-悬停树"); Click(leaf.X, leaf.Y); Console.WriteLine("点树后选中: " + other.Leaf + "（应为 2）");
        // 数字框：点进去改数字，确认居中之后打字、光标和数值都正常
        // 输入框里的字不经过上面记录文字的函数，按右边标签的位置往左找
        var number = TextAt("Update Interval (ms)") - new Vector2(ImGui.CalcTextSize("Update Interval (ms)").X * .5f + 130, 0); Click(number.X, number.Y); io.AddKeyEvent(ImGuiKey.ModCtrl, true); io.AddKeyEvent(ImGuiKey.A, true); Frame(number); io.AddKeyEvent(ImGuiKey.A, false); io.AddKeyEvent(ImGuiKey.ModCtrl, false); Frame(number); foreach (var c in "4567") io.AddInputCharacter(c); Idle(6); Shot("插件-正在输入数字");
        io.AddKeyEvent(ImGuiKey.Enter, true); Idle(2); io.AddKeyEvent(ImGuiKey.Enter, false); Idle(4); Console.WriteLine("数字框输入 4567 后的值: " + other.Wide);
        var plus = TextAt("Update Interval (ms)") - new Vector2(ImGui.CalcTextSize("Update Interval (ms)").X * .5f + 18, 0); for (var i = 0; i < 4; i++) Frame(plus); Shot("插件-指着加号"); Idle(4);
        Shot("插件-输入后"); system.RemoveWindow(other); installer.IsOpen = true; Idle(6);
    }

    // 照 Wrath Combo 的写法搬一份侧边栏：文字居中，放在表格里的子窗口，左下角另叠一个收起按钮
    private sealed class WrathLike() : Window("Wrath 侧边栏")
    {
        public int Page, Folded;
        public override void Draw()
        {
            var high = ImGui.GetContentRegionAvail().Y; ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(4, 0));
            if (ImGui.BeginTable("###MainTable", 2, ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn("##LeftColumn", ImGuiTableColumnFlags.WidthFixed, 135); ImGui.TableNextColumn(); var room = ImGui.GetContentRegionAvail();
                ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(.5f, .5f));
                if (ImGui.BeginChild("###WrathLeftSide", new Vector2(room.X, high), false, (ImGuiWindowFlags)43))
                {
                    ImGui.Dummy(new(125, 60)); ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                    foreach (var (name, i) in new[] { "PvE 功能", "PvP 功能", "自动循环", "自定义操作", "设置", "关于" }.Select((x, i) => (x, i))) { if (ImGui.Selectable(name, Page == i)) Page = i; ImGui.Spacing(); if (i == 3) { ImGui.Spacing(); ImGui.Spacing(); } }
                }
                ImGui.EndChild(); ImGui.PopStyleVar();
                ImGui.TableSetupColumn("##RightColumn", ImGuiTableColumnFlags.WidthStretch); ImGui.TableNextColumn(); ImGui.Text("右边的内容");
                ImGui.EndTable();
            }
            var at = ImGui.GetCursorPos(); at.X = 12; at.Y = ImGui.GetContentRegionMax().Y - 45; ImGui.SetCursorPos(at);
            var pad = ImGui.GetStyle().FramePadding; Vector2 sign; using (Service<InterfaceManager>.Get().IconFontHandle!.Push()) sign = ImGui.CalcTextSize("\uf0d9");
            if (ImGui.BeginChild("ButtonOverlay", new Vector2(sign.X * 2 + pad.X * 2, sign.Y + 10 + pad.Y * 2), false, (ImGuiWindowFlags)136))
            {
                ImGui.SetWindowFontScale(1.5f); using (Service<InterfaceManager>.Get().IconFontHandle!.Push()) if (ImGui.Button("\uf0d9##CollapseButton")) Folded++;
                Fold = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2; ImGui.SetWindowFontScale(1);
            }
            ImGui.EndChild(); ImGui.PopStyleVar();
        }
        public Vector2 Fold;
    }
    // 更新插件时，旧的那份会先被释放。以前这一瞬间报一次错就整套换回原版，要重启才能恢复
    private static void Updating(PluginInstallerWindow installer, CoreWindows core, GameArt art, QuickSearch quick)
    {
        bool Ours() => system.Windows.Any(x => x is RelayWindow);
        var groups = installer.categoryManager; var (group, category) = (groups.CurrentGroupKind, groups.CurrentCategoryKind);
        groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Available; Idle(6); Shot("可更新-分组收起");
        groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Installed; Idle(6); Shot("可更新-列表");
        var plugin = installer.pluginListUpdatable[0].InstalledPlugin; Tap(plugin.Name); Shot("可更新-选中");
        Set(plugin, "disposed", true); Idle(8); Shot("可更新-更新中"); Console.WriteLine($"更新中: 仍是新窗口={Ours()}，写着处理中={Has("处理中")}"); Set(plugin, "disposed", false); Idle(4);
        Console.WriteLine($"更新完: 仍是新窗口={Ours()}，写着处理中={Has("处理中")}");
        // 偶发的错误先重试；一直失败才换回原版，关掉再打开就能恢复
        core.Update(false); var told = 0; var mine = new CoreWindows(art, quick, new Options { Grouped = true }, () => { }, _ => told++); mine.Update(true); Idle(4); var updates = installer.pluginListUpdatable;
        Set(installer, "pluginListUpdatable", null); Idle(4); Console.WriteLine($"偶发错误时重试: 仍是新窗口={Ours()}，写着正在刷新={Has("正在刷新……")}"); Set(installer, "pluginListUpdatable", updates);
        Thread.Sleep(550); Idle(4); mine.Update(true); Console.WriteLine($"重试之后: 仍是新窗口={Ours()}，写着正在刷新={Has("正在刷新……")}，报告 {told} 次");
        Set(installer, "pluginListUpdatable", null); for (var i = 0; i < 5; i++) { Idle(2); Thread.Sleep(510); } Set(installer, "pluginListUpdatable", updates);
        mine.Update(true); Idle(4); Console.WriteLine($"一直失败后换回: 仍是新窗口={Ours()}，报告 {told} 次");
        mine.Update(false); mine.Update(true); Idle(4); Console.WriteLine($"关掉再打开后换回: 仍是新窗口={Ours()}"); mine.Update(false); core.Update(true);
        (groups.CurrentGroupKind, groups.CurrentCategoryKind) = (group, category); Idle(6);
    }

    // 用户的默认字体是游戏字体，汉字分在好几张贴图上，一行字会占好几条绘制命令。测试字体全在一张上，这里把一半的字挪到第二张，才测得出这类问题。
    internal static void Pages(ImFontAtlasPtr atlas, NativeUiRasterizer raster)
    {
        byte* source = null; int width = 0, height = 0; atlas.GetTexDataAsRGBA32(0, ref source, ref width, ref height);
        var second = new ImTextureID(2999); raster.AddTexture(second, new Span<byte>(source, width * height * 4).ToArray(), width, height);
        atlas.Textures.PushBack(new ImFontAtlasTexture(second));
        for (var i = 0; i < atlas.Fonts.Size; i++)
        {
            var glyphs = atlas.Fonts[i].Handle->Glyphs;
            for (var n = 0; n < glyphs.Size; n++) { var glyph = &glyphs.Data[n]; if (glyph->Codepoint is > 0x2000 and < 0xe000 && glyph->Codepoint % 2 == 1) glyph->TextureIndex = 1; }
        }
    }

    // 照 NyaDraw 的写法搬一份侧边栏：每行先放一张图标，再在右边放一个只有一行字高的列表项
    private sealed class NyaLike(ImTextureID icon) : Window("NyaDraw 侧边栏")
    {
        public static readonly string[] Names = ["迷宫挑战", "讨伐歼灭战", "极神", "大型任务", "零式", "绝境战", "幻巧战", "团队任务", "诛灭战", "特殊场景探索", "特殊迷宫探索", "深层迷宫", "寻宝"];
        public int Page = 1;
        public override void Draw()
        {
            var s = ImGuiHelpers.GlobalScale;
            using (var side = ImRaii.Child("##side", new Vector2(200 * s, -1), true)) if (side) for (var i = 0; i < Names.Length; i++)
            {
                using (ImRaii.Group()) ImGui.Image(icon, new Vector2(30 * s));
                ImGui.SameLine();
                using (ImRaii.Group()) { ImGui.SetCursorPosY(ImGui.GetCursorPos().Y + .5f * (30 - ImGui.GetFontSize())); if (ImGui.Selectable(Names[i], Page == i)) Page = i; }
            }
            ImGui.SameLine(); using var main = ImRaii.Child("##main", -Vector2.One); if (!main) return;
            foreach (var (name, note) in new[] { ("美杜莎讨伐战", "副本画图 · 已支持 3 个机制"), ("迦楼罗歼灭战", "Garuda (Extreme) by Someone") }) Card(name, note, s);
        }
    }
    // 紧挨着的几行，前一行的末字和后一行的首字在同一张字体贴图上时，ImGui 会把空命令并回前一条，插高亮条时最容易算错命令
    private sealed class PlainList() : Window("紧挨着的列表")
    {
        public static readonly string[] Names = ["金色选", "中深", "选行", "绘金一", "深图中", "色行", "图选", "金选中"];
        public int Page;
        public override void Draw()
        {
            for (var i = 0; i < Names.Length; i++) if (ImGui.Selectable(Names[i], Page == i)) Page = i;
            using var side = ImRaii.Child("##inner", new Vector2(200, 0), true); if (side) for (var i = 0; i < Names.Length; i++) ImGui.Selectable(Names[i] + "##2", Page == i);
        }
    }
    private static void Packed(PluginInstallerWindow installer)
    {
        installer.IsOpen = false; var other = new PlainList { IsOpen = true, Position = new(40, 40), Size = new(400, 460), SizeCondition = ImGuiCond.Always }; system.AddWindow(other); Idle(8); var before = broken;
        for (var i = 0; i < PlainList.Names.Length; i++) { other.Page = i; var at = TextAt(PlainList.Names[(i + 3) % PlainList.Names.Length]); for (var n = 0; n < 6; n++) Frame(at); }
        Console.WriteLine($"紧挨着的列表逐行指过去，命令算错 {broken - before} 次（应为 0）"); if (broken == before) Shot("紧挨着的列表");
        system.RemoveWindow(other); installer.IsOpen = true; Idle(8);
    }

    private static void Card(string name, string note, float s)
    {
        var size = ImGui.GetFontSize(); var padding = ImGui.GetStyle().FramePadding; var inner = ImGui.GetStyle().ItemInnerSpacing.Y; var width = ImGui.GetContentRegionAvail().X; var high = size * 2 + inner + padding.Y * 2;
        using (ImRaii.PushColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.Header)).Push(ImGuiCol.ButtonHovered, ImGui.GetColorU32(ImGuiCol.HeaderHovered)).Push(ImGuiCol.ButtonActive, ImGui.GetColorU32(ImGuiCol.HeaderActive))) ImGui.Button("##" + name, new Vector2(width, high));
        var min = ImGui.GetItemRectMin(); var draw = ImGui.GetWindowDrawList(); uint ink = ImGui.GetColorU32(ImGuiCol.Text), dim = ImGui.GetColorU32(ImGuiCol.TextDisabled); var at = min + new Vector2(padding.X + size / 2, high / 2); var r = size * .28f;
        draw.AddTriangleFilled(at + new Vector2(-r / 2, -r), at + new Vector2(r, 0), at + new Vector2(-r / 2, r), ink);
        var text = min + new Vector2(padding.X + size + 8 * s, padding.Y); draw.PushClipRect(min, min + new Vector2(width, high), true);
        draw.AddText(ImGui.GetFont(), size, text, ink, name, 400); draw.AddText(ImGui.GetFont(), size, text + new Vector2(0, size + inner), dim, note, 400); draw.PopClipRect();
    }

    // 各种“字和底色凑不到一起”的写法。左边是应当改的，右边是不该动的
    private sealed class InkLike(ImTextureID picture) : Window("文字深浅")
    {
        public static readonly string[] Fix = ["白字写在纸面", "黄字写在纸面", "浅灰写在纸面", "深色子窗口正文", "深色子窗口灰字", "深色块上的正文", "深色表格行", "半透明黑底正文"], Keep = ["纸面正文", "纸面灰字", "纸面红字", "带阴影的黄字", "描边的白字", "图片上的白字", "深色块上的白字", "金色选中行"];
        public override void Draw()
        {
            var draw = ImGui.GetWindowDrawList(); var s = ImGuiHelpers.GlobalScale; float x = ImGui.GetWindowPos().X, line = ImGui.GetTextLineHeightWithSpacing(); var paint = ImGui.GetColorU32(new Vector4(.1f, .12f, .16f, 1)); var ink = ImGui.GetColorU32(ImGuiCol.Text);
            ImGui.TextColored(Vector4.One, Fix[0]); ImGui.TextColored(new Vector4(1, 1, 0, 1), Fix[1]); ImGui.TextColored(new Vector4(.8f, .8f, .8f, 1), Fix[2]);
            using (ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(.08f, .08f, .1f, 1))) using (var child = ImRaii.Child("##dark", new Vector2(260, 56) * s)) if (child) { ImGui.Text(Fix[3]); ImGui.TextDisabled(Fix[4]); }
            var at = ImGui.GetCursorScreenPos(); draw.AddRectFilled(at, at + new Vector2(260, 24) * s, paint, 6 * s); draw.AddText(at + new Vector2(8, 4) * s, ink, Fix[5]); ImGui.Dummy(new Vector2(260, 24) * s);
            if (ImGui.BeginTable("##t", 1, ImGuiTableFlags.None, new Vector2(260, 0) * s)) { ImGui.TableNextRow(); ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, paint); ImGui.TableNextColumn(); ImGui.Text(Fix[6]); ImGui.EndTable(); }
            at = ImGui.GetCursorScreenPos(); draw.AddRectFilled(at, at + new Vector2(260, 24) * s, ImGui.GetColorU32(new Vector4(0, 0, 0, .75f))); draw.AddText(at + new Vector2(8, 4) * s, ink, Fix[7]); ImGui.Dummy(new Vector2(260, 24) * s);
            ImGui.SetCursorPos(new Vector2(300, 40) * s); using var right = ImRaii.Group();
            ImGui.Text(Keep[0]); ImGui.TextDisabled(Keep[1]); ImGui.TextColored(ImGuiColors.DalamudRed, Keep[2]);
            at = ImGui.GetCursorScreenPos(); draw.AddText(at + new Vector2(1, 1), 0xFF000000, Keep[3]); draw.AddText(at, 0xFF00FFFF, Keep[3]); ImGui.Dummy(new Vector2(200, 20) * s);
            at = ImGui.GetCursorScreenPos(); foreach (var o in new Vector2[] { new(-1, 0), new(1, 0), new(0, -1), new(0, 1) }) draw.AddText(at + o, 0xFF000000, Keep[4]); draw.AddText(at, 0xFFFFFFFF, Keep[4]); ImGui.Dummy(new Vector2(200, 20) * s);
            at = ImGui.GetCursorScreenPos(); draw.AddImage(picture, at, at + new Vector2(200, 28) * s); draw.AddText(at + new Vector2(8, 6) * s, 0xFFFFFFFF, Keep[5]); ImGui.Dummy(new Vector2(200, 28) * s);
            at = ImGui.GetCursorScreenPos(); draw.AddRectFilled(at, at + new Vector2(200, 24) * s, paint); draw.AddText(at + new Vector2(8, 4) * s, 0xFFFFFFFF, Keep[6]); ImGui.Dummy(new Vector2(200, 24) * s);
            ImGui.Selectable(Keep[7], true, ImGuiSelectableFlags.None, new Vector2(200, 0) * s);
            // 色块本身就是信息，浅色也不能改
            at = ImGui.GetCursorScreenPos(); draw.AddRectFilled(at, at + new Vector2(14, 14) * s, 0xFF80FFFF); draw.AddCircleFilled(at + new Vector2(30, 7) * s, 6 * s, 0xFFFFFFFF); Swatch = at + new Vector2(3, 3); ImGui.Dummy(new Vector2(40, 16) * s);
        }
        public Vector2 Swatch;
    }
    private static void Inks(PluginInstallerWindow installer)
    {
        installer.IsOpen = false; var other = new InkLike(installer.imageCache.DefaultIcon.Handle) { IsOpen = true, Position = new(40, 40), Size = new(560, 420), SizeCondition = ImGuiCond.Always }; system.AddWindow(other); Idle(8);
        Shot("文字深浅");
        system.RemoveWindow(other); installer.IsOpen = true; Idle(8);
    }

    private static void NyaSide(PluginInstallerWindow installer)
    {
        installer.IsOpen = false; var other = new NyaLike(installer.imageCache.DefaultIcon.Handle) { IsOpen = true, Position = new(40, 40), Size = new(560, 560), SizeCondition = ImGuiCond.Always }; system.AddWindow(other); Idle(8); Shot("Nya-平时");
        foreach (var name in new[] { "零式", "深层迷宫" }) { var at = TextAt(name); for (var i = 0; i < 12; i++) Frame(at); Shot("Nya-" + name); }
        system.RemoveWindow(other); installer.IsOpen = true; Idle(8);
    }
    private static void WrathSide(PluginInstallerWindow installer)
    {
        installer.IsOpen = false; var other = new WrathLike { IsOpen = true, Position = new(40, 40), Size = new(700, 420), SizeCondition = ImGuiCond.Always }; system.AddWindow(other); Idle(8); Shot("Wrath-平时");
        foreach (var name in new[] { "自动循环", "关于" }) { var at = TextAt(name); for (var i = 0; i < 12; i++) Frame(at); Shot("Wrath-" + name); }
        for (var i = 0; i < 12; i++) Frame(other.Fold); Shot("Wrath-收起");
        system.RemoveWindow(other); installer.IsOpen = true; Idle(8); Shot("底部-平时"); foreach (var name in new[] { "所有插件", "更新日志" }) { var at = TextAt(name); for (var i = 0; i < 12; i++) Frame(at); Shot("侧栏-" + name); } foreach (var name in new[] { "更新插件", "刷新列表" }) { var at = TextAt(name); for (var i = 0; i < 12; i++) Frame(at); Shot("底部-" + name); }
    }

    // 右下角的通知用卫月自己的代码画，文字颜色在它里面写死了，只有真的跑一遍才看得出清不清楚
    private static Dalamud.Interface.ImGuiNotification.Internal.NotificationManager? notices;
    private static void Notices(PluginInstallerWindow installer)
    {
        var motion = Service<DalamudConfiguration>.Get(); var still = motion.ReduceMotions; motion.ReduceMotions = null;
        installer.IsOpen = false; var manager = Service<Dalamud.Interface.ImGuiNotification.Internal.NotificationManager>.Get();
        Set(manager, "notifications", new List<Dalamud.Interface.ImGuiNotification.Internal.ActiveNotification>()); Set(manager, "pendingNotifications", new System.Collections.Concurrent.ConcurrentBag<Dalamud.Interface.ImGuiNotification.Internal.ActiveNotification>());
        Set(manager, "gameGui", Service<Dalamud.Game.Gui.GameGui>.Get()); Set(manager, "configuration", Service<DalamudConfiguration>.Get()); Set(manager, "IconFontAwesomeFontHandle", Service<InterfaceManager>.Get().IconFontHandle);
        notices = manager;
        Dalamud.Interface.ImGuiNotification.IActiveNotification Add(string title, string content, Dalamud.Interface.ImGuiNotification.NotificationType type, float progress = 1, bool small = false)
        {
            var one = manager.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification { Title = title, Content = content, Type = type, Progress = progress, Minimized = small, InitialDuration = TimeSpan.FromMinutes(1) }); Frame(Away); return one;
        }
        var first = Add("插件重载", "“开发中的插件”已重新加载。", Dalamud.Interface.ImGuiNotification.NotificationType.Success);
        Shot("通知-淡入"); Thread.Sleep(150); Frame(Away); Shot("通知-淡入一半"); Console.WriteLine("弹出时画了几个读条: " + Gauges() + "（应为 0）");
        Add("更新插件", "正在下载 3 / 8", Dalamud.Interface.ImGuiNotification.NotificationType.Info, .4f);
        Add("加载失败", "有插件没能加载，请查看日志。", Dalamud.Interface.ImGuiNotification.NotificationType.Error);
        var act = Add("有可用更新", "2 个插件可以更新。", Dalamud.Interface.ImGuiNotification.NotificationType.Warning); act.DrawActions += _ => { if (ImGui.Button("打开插件安装器")) pressed++; };
        Add("收起的通知", "收起后只剩一行", Dalamud.Interface.ImGuiNotification.NotificationType.Info, 1, true);
        Thread.Sleep(700); Idle(6); Shot("通知-平时"); var over = TextAt("插件重载"); for (var i = 0; i < 6; i++) Frame(over); Shot("通知-悬停");
        Tap("打开插件安装器"); Console.WriteLine("点通知里的按钮: " + pressed + " 次（应为 1）");
        motion.ReduceMotions = true; Idle(6); Shot("通知-减少动画"); motion.ReduceMotions = null; Idle(2);
        // 换了样子的收起和关闭还要真的能用。按钮在右上角，各占 48 宽
        over = TextAt("插件重载") + new Vector2(0, -32); over.X = io.DisplaySize.X - 20 - 24; for (var i = 0; i < 6; i++) Frame(over); Shot("通知-指着关闭"); Console.WriteLine("指着关闭时画了几个读条: " + Gauges() + "（应为 1，只有更新那条有进度）");
        for (var i = 0; i < 6; i++) Frame(over - new Vector2(48, 0)); Shot("通知-指着收起");
        Click(over.X - 48, over.Y); Thread.Sleep(450); Idle(6); Console.WriteLine("点收起后: " + (first.Minimized ? "收起了" : "没反应，不对")); Shot("通知-点收起");
        over.Y = io.DisplaySize.Y - 20 - 24; Click(over.X, over.Y); Thread.Sleep(450); Idle(6); Console.WriteLine("点关闭后: " + (first.DismissReason is null || Has("插件重载") ? "没关掉，不对" : "关掉了")); motion.ReduceMotions = still;
        notices = null; installer.IsOpen = true; Idle(6);
    }
    private static int pressed;
    // 数一数有几个窗口用到了读条的贴图
    private static ImTextureID gauge;
    private static int Gauges()
    {
        var data = ImGui.GetDrawData(); var count = 0;
        for (var n = 0; n < data.CmdListsCount; n++) { ImDrawListPtr list = data.CmdLists[n]; if (Enumerable.Range(0, list.CmdBuffer.Size).Any(i => list.CmdBuffer[i].TextureId == gauge && list.CmdBuffer[i].ElemCount > 0)) count++; }
        return count;
    }

    private static void Menus(PluginInstallerWindow installer)
    {
        installer.IsOpen = false; var meter = new MeterLike { IsOpen = true, Position = new(40, 40), Size = new(420, 200), SizeCondition = ImGuiCond.Always }; system.AddWindow(meter); Idle(6);
        foreach (var light in new[] { false, true })
        {
            meter.Light = light; Idle(4); var kind = light ? "米色窗口" : "深色窗口";
            Right(300, 180); Idle(3); var sub = TextAt("发送到游戏聊天"); for (var i = 0; i < 20; i++) Frame(sub); Shot("菜单-" + kind + "-子菜单"); var row = TextAt("查看治疗与过量明细"); for (var i = 0; i < 40; i++) Frame(row); Shot("菜单-" + kind + "-悬停"); Click(900, 700);
            var tip = TextAt("悬停看提示"); for (var i = 0; i < 20; i++) Frame(tip); Shot("菜单-" + kind + "-提示"); Tap("名称"); Idle(3); Shot("菜单-" + kind + "-下拉"); Click(900, 700);
        }
        Console.WriteLine("菜单颜色还原: " + (meter.Seen.Length == 0 ? "正常" : meter.Seen)); system.RemoveWindow(meter); installer.IsOpen = true; Idle(6);
        // 前面是各种写法的真实例子，后面几条确认不会把句子当成命令
        foreach (var (name, help, want) in new (string, string?, string)[]
        {
            ("/wrath", Wrath, "/wrath auto|/wrath debug|/scombo"),
            ("/at", "toggles TextAdvance plugin.\\n/at y|yes|e|enable - turns on TextAdvance.\r\n/at mtq - move to the first available quest location, if present (requires navmesh)", "/at y|/at mtq"),
            ("/vnav", "/vnav 或 /vnavmesh：打开或关闭插件窗口。\r\n/vnav moveto <X> <Y> <Z>：寻路移动到指定世界坐标。\r\n坐标按 X、Y、Z 顺序填写。\r\n/vnav stop：停止当前移动。", "/vnav moveto <X> <Y> <Z>|/vnav stop"),
            ("/qst", "/qst do <questId> - highlights the specified quest\n/qst do - clears the highlighted quest", "/qst do <questId>|/qst do"),
            ("/li", "-- Main Travel --\n/li → go to your home world\n/li <world>, tp <location> → go to specified aetheryte destination", "/li <world>, tp <location>"),
            ("/ffui", "开关 FF14 界面。/ffui search 打开快捷搜索，/ffui config 打开设置", "/ffui search|/ffui config"),
            ("/foo", "Opens the window. /foo reset clears everything", ""), ("/foo", "/foo opens the main window and shows everything", ""), ("/pdr", "/pdr", ""), ("/a", null, ""),
        })
        {
            var got = string.Join('|', EorzeaUi.Windows.CommandHelp.Read(name, help, new HashSet<string> { name }).SelectMany(x => x.Copies));
            Console.WriteLine($"命令用法 {name}: {(got == want ? "对" : "不对，应为 [" + want + "]")} [{got}]");
        }
        // 可选：把本机插件里收集到的说明整批拆一遍给人看。那些文字是别人写的，不进库。
        if (Environment.GetEnvironmentVariable("EORZEA_HELP") is { Length: > 0 } file) foreach (var item in File.ReadAllText(file).Split('\0'))
        {
            var part = item.Split('\x01'); var name = System.Text.RegularExpressions.Regex.Match(part[1], "/[a-z][a-z0-9_]+").Value; Console.WriteLine("〔" + part[0] + " " + name + "〕");
            // 详情页每一帧都会用到，太慢会拖累游戏
            for (var i = 0; i < 50; i++) EorzeaUi.Windows.CommandHelp.Read(name, part[1], new HashSet<string> { name });
            var watch = System.Diagnostics.Stopwatch.StartNew(); for (var i = 0; i < 100; i++) EorzeaUi.Windows.CommandHelp.Read(name, part[1], new HashSet<string> { name }); Console.WriteLine($"拆说明耗时 {watch.Elapsed.TotalMilliseconds * 10:0} 微秒/次，{part[1].Length} 字");
            foreach (var line in EorzeaUi.Windows.CommandHelp.Read(name, part[1], new HashSet<string> { name })) Console.WriteLine($"〔〕  {(line.Own ? "行" : "段")} [{string.Join("] [", line.Copies)}] {line.Text.ReplaceLineEndings(" ⏎ ")}");
        }
    }

    // Wrath Combo 的原文：用户就是在它这里发现带后缀的命令没有按钮的
    private const string Wrath = "Open a window to edit custom combo settings.\n/wrath auto → Toggle Auto-rotation on/off.\n/wrath debug → Dumps a debug log onto your desktop for developers.\n/scombo → Old alias from XIVSlothCombo, still works!";

    // 侧栏悬停：指着没选中的、指着已选中的、按住，三种样子都要和平时分得清
    private static void Navigation(DalamudInterface ui)
    {
        void At(string name, float x, float y) { Vector2 at = new(x, y); for (var i = 0; i < 12; i++) Frame(at); Shot("侧栏-" + name); }
        At("安装器-没指着", 1175, 795); foreach (var y in new[] { 72, 110, 135, 160, 185, 230 }) At("安装器-" + y, 90, y);
        ui.pluginWindow.IsOpen = false; ui.settingsWindow.IsOpen = true; ui.settingsWindow.Position = new(20, 20); ui.settingsWindow.Size = new(940, 680); Idle(6);
        foreach (var y in new[] { 72, 100, 125 }) At("设置-" + y, 90, y);
        ui.settingsWindow.IsOpen = false; ui.pluginWindow.IsOpen = true; Idle(6);
    }

    // 开发者工具和插件性能
    private static void Tools(DalamudInterface ui, CoreWindows core)
    {
        ui.pluginWindow.IsOpen = ui.settingsWindow.IsOpen = false; var data = ui.dataWindow; var stats = ui.pluginStatWindow;
        data.SizeCondition = stats.SizeCondition = ImGuiCond.Always; data.Position = new(60, 40);
        void Pick(string type) => data.CurrentWidget = data.modules.First(x => x.GetType().Name == type);
        // 离线没有游戏，只读内存的工具无法加载；这里只让纯界面的几个可用
        foreach (var module in data.modules) if (module.GetType().Name is "ImGuiWidget" or "CommandWidget" or "StartInfoWidget" or "ExceptionWidget" or "ConfigurationWidget") module.Ready = true;
        data.isLoaded = true; Pick("CommandWidget"); data.IsOpen = true; Idle(6); Shot("开发者工具-命令");
        Console.WriteLine($"没归类的工具: {string.Join("、", data.modules.Where(x => DataView.Describe(x).Group == "其他").Select(x => x.GetType().Name))}（共 {data.modules.Length} 个）");
        Tap("游戏界面"); Console.WriteLine("点开第一个分组后的工具: " + data.CurrentWidget.DisplayName); Shot("开发者工具-展开分组");
        Tap("Addon 检查器"); Console.WriteLine("点分组里的第一项: " + data.CurrentWidget.DisplayName); Shot("开发者工具-没准备好");
        var over = TextAt("Addon 信息"); for (var i = 0; i < 12; i++) Frame(over); Shot("开发者工具-悬停");
        Click(140, 85); foreach (var letter in "exception") io.AddInputCharacter(letter); Idle(3); Shot("开发者工具-搜索"); Tap("插件报错"); Console.WriteLine("搜简称 exception 后点第一项: " + data.CurrentWidget.DisplayName); Shot("开发者工具-搜到");
        Pick("CommandWidget"); Idle(3); var clip = ImGui.GetClipboardText(); Tap("复制内容"); Console.WriteLine($"复制内容: 剪贴板 {ImGui.GetClipboardText().Length} 字，含命令={ImGui.GetClipboardText().Contains("/actcompat")}，不含按钮文字={!ImGui.GetClipboardText().Contains("重新读取")}");
        Tap("单独窗口"); Tap("单独窗口"); Console.WriteLine("点两次“单独窗口”后弹出的窗口数: " + data.popOutWindows.Count); foreach (var pop in data.popOutWindows.ToArray()) pop.IsOpen = false; Idle(); Console.WriteLine("关掉后剩: " + data.popOutWindows.Count);
        Tap("收起列表"); Shot("开发者工具-收起列表"); data.selectionCollapsed = false;
        data.Size = new(560, 360); Idle(6); Shot("开发者工具-最小"); data.Size = new(940, 640); data.IsOpen = false; Idle();

        stats.Position = new(60, 40); stats.IsOpen = true; Dalamud.Interface.UiBuilder.DoStats = false; Idle(6); Shot("插件性能-没打开统计");
        Dalamud.Interface.UiBuilder.DoStats = true; Dalamud.Game.Framework.StatsEnabled = true;
        foreach (var (name, n) in new[] { ("示例战斗统计.Update", 1), ("聊天翻译.OnFramework", 3), ("宏编辑器.Tick", 2) }) Dalamud.Game.Framework.StatsHistory[name] = [.. Enumerable.Range(1, 20).Select(i => i * n * .01)];
        Idle(6); Shot("插件性能-绘制"); Tap("更新耗时"); Shot("插件性能-更新"); Tap("函数拦截"); Shot("插件性能-拦截"); ui.pluginStatWindow.showDalamudHooks = true; Idle(3); Shot("插件性能-拦截含卫月");
        ui.pluginStatWindow.showDalamudHooks = false; Dalamud.Interface.UiBuilder.DoStats = Dalamud.Game.Framework.StatsEnabled = false; stats.IsOpen = false; Idle();
    }

    // 样式编辑器。和插件里一样：编辑器打开时皮肤让开，用卫月自己的样式画。
    private static void Styles(DalamudInterface ui, SkinHooks hooks, Dalamud.Interface.Style.StyleModel skin, CoreWindows core)
    {
        var config = Service<DalamudConfiguration>.Get(); var editor = ui.styleEditorWindow; var saved = config.SavedStyles!;
        hooks.Enabled = false; saved.First(x => x.Name == config.ChosenStyle).Apply();
        editor.Position = new(60, 20); editor.Size = new(1040, 740); editor.SizeCondition = ImGuiCond.Always; editor.IsOpen = true; Idle(8); Shot("样式编辑器-自带");
        string Names() => string.Join("、", saved.Select(x => x.Name)); void Say(string what) => Console.WriteLine($"{what}: 选中 {saved[editor.currentSel].Name}，使用中 {config.ChosenStyle}，列表 {Names()}");
        Tap("复制一份"); Say("复制一份"); Shot("样式编辑器-颜色");
        Tap("尺寸"); Shot("样式编辑器-尺寸"); Tap("毛玻璃"); Shot("样式编辑器-毛玻璃"); Tap("角色"); Shot("样式编辑器-角色");
        config.CharacterStyleAssignments.Add(new("示例角色", 1, "海猫茶屋") { StyleName = saved[^1].Name }); config.CharacterStyleAssignments.Add(new("另一个角色", 2, "神意之地")); Idle(3); Shot("样式编辑器-角色已指定");

        // 改尺寸后换样式：先问，选“继续编辑”不动，选“不保存”恢复，选“保存”留下
        Tap("尺寸"); float Line() => ImGui.GetStyle().WindowBorderSize; var before = Line(); var model = saved[editor.currentSel];
        for (var i = 0; i < 60 && !Has("滑块和滚动条"); i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 300)); }
        Idle(3); Shot("样式编辑器-尺寸往下"); Tap("窗口", -1); Console.WriteLine($"点窗口边框: {before} -> {Line()}，提示未保存={Has("有改动还没保存")}");
        Tap(saved[0].Name); Shot("样式编辑器-还没保存"); Tap("继续编辑"); Say("继续编辑后"); Console.WriteLine("修改还在=" + (Line() != before));
        Tap(saved[0].Name); Tap("不保存"); Say("不保存后"); Console.WriteLine($"样式里的边框没变={((Dalamud.Interface.Style.StyleModelV1)saved[3]).WindowBorderSize == before}");
        Tap(saved[3].Name); Tap("重命名"); Shot("样式编辑器-重命名"); foreach (var letter in "我的样式") io.AddInputCharacter(letter); Idle(2); Tap("确定"); Say("重命名后"); Console.WriteLine("角色指定跟着改名=" + config.CharacterStyleAssignments[0].StyleName);
        Tap("颜色"); model = saved[editor.currentSel]; var swatch = TextAt("文字"); Click(swatch.X - 36, swatch.Y); Shot("样式编辑器-取色"); var ink = ImGui.GetStyle().Colors[0]; Click(swatch.X + 80, swatch.Y + 150); Console.WriteLine($"取色后文字颜色变了={ink != ImGui.GetStyle().Colors[0]}"); var back = TextAt("改之前"); Click(back.X, back.Y + 30); Console.WriteLine($"点“改之前”恢复={ink == ImGui.GetStyle().Colors[0]}"); Click(1090, 750);

        // 直接改插件常用颜色再放弃，样式对象里不能留下修改
        Tap("保存"); Say("保存后"); Idle(3);
        var red = saved[3].BuiltInColors!.DalamudRed; for (var i = 0; i < 90 && !Has("防护职业"); i++) { io.AddMouseWheelEvent(0, -1); Frame(new(700, 300)); }
        Idle(3); var spot = TextAt("红"); Click(spot.X - 28, spot.Y); var beside = TextAt("现在"); Click(beside.X - 180, beside.Y + 90); Shot("样式编辑器-改插件颜色"); Console.WriteLine($"改了插件常用的红={red != saved[3].BuiltInColors!.DalamudRed}"); Click(1090, 750);
        editor.IsOpen = false; Idle(3); Console.WriteLine($"没保存就关闭: 样式里的红恢复={red == saved[3].BuiltInColors!.DalamudRed}，正在用的红恢复={red == Dalamud.Interface.Colors.ImGuiColors.DalamudRed}"); editor.IsOpen = true; Idle(6);
        Tap("复制分享码"); var code = ImGui.GetClipboardText(); Console.WriteLine("分享码开头: " + code[..Math.Min(3, code.Length)] + " 已复制提示=" + (code.Length > 100)); Tap("导入"); Say("导入后"); ImGui.SetClipboardText("不是样式"); Tap("导入"); Console.WriteLine("无效内容提示=" + Has("剪贴板里不是有效的样式")); Shot("样式编辑器-导入失败");
        Tap("删除"); Shot("样式编辑器-删除"); Tap("删除", -1); Say("删除后");
        editor.Size = new(890, 560); Idle(6); Shot("样式编辑器-最小"); Tap("不保存，关闭"); Console.WriteLine("关闭后打开=" + editor.IsOpen); config.CharacterStyleAssignments.Clear();
        editor.IsOpen = false; Idle(); skin.Apply(); hooks.Enabled = true; Idle(3);
    }

    private static ImFontPtr titleFont, largeFont;
    private static IDisposable Large() { ImGui.PushFont(largeFont); return new Popper(); }
    private const string TitleNames = "插件中心卫月设置示例战斗统计更新日志 Dalamud0123456789.";

    // 标题菜单的构造函数要游戏服务，这里只造出它用来画面的那些部分。
    private static TitleScreenMenuWindow TitleMenu(DalamudConfiguration config, Func<int, Wrap> gameIcon)
    {
        var made = Blank<TitleScreenMenuWindow>();
        typeof(Window).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.GetParameters() is { Length: 3 } p && p[1].ParameterType == typeof(ImGuiWindowFlags))
            .Invoke(made, ["TitleScreenMenuOverlay", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoDocking, false]);
        made.Position = new(0, 200); made.PositionCondition = ImGuiCond.Always; made.AllowDrawing = true;
        var menu = (Dalamud.Interface.TitleScreenMenu)typeof(Dalamud.Interface.TitleScreenMenu).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)[0].Invoke([]);
        foreach (var (name, icon) in new[] { ("插件中心", 62001), ("卫月设置", 62002), ("示例战斗统计", 62003), ("更新日志", 62004) })
        {
            var wrap = gameIcon(icon); var small = new Wrap((ulong)wrap.Handle.Handle, 64, 64);
            var texture = Make<Dalamud.Interface.Textures.ISharedImmediateTexture>((m, a) => { if (m.Name == "TryGetWrap") { a![0] = small; return true; } return m.Name.StartsWith("GetWrap") ? small : null; });
            menu.AddPluginEntry(name, texture, () => triggered = name);
        }
        Set(made, "configuration", config); Set(made, "titleScreenMenu", menu);
        Set(made, "showTsm", Service<Dalamud.Console.ConsoleManager>.Get().AddVariable("dalamud.show_tsm", "", true));
        Set(made, "myFontHandle", new Lazy<IFontHandle>(() => Make<IFontHandle>((m, _) => { if (m.Name != "Push") return null; ImGui.PushFont(titleFont); return new Popper(); })));
        Set(made, "moveEasings", new Dictionary<Guid, Dalamud.Interface.Animation.EasingFunctions.InOutQuint>());
        return made;
    }

    private sealed class Popper : IDisposable { public void Dispose() => ImGui.PopFont(); }
    private static string triggered = "";

    // 日志窗口和标题菜单
    private static void Extra(DalamudInterface ui)
    {
        ui.pluginWindow.IsOpen = false; ui.settingsWindow.IsOpen = false; var log = ui.consoleWindow;
        void Say(Serilog.Events.LogEventLevel level, string text, string? plugin = null, Exception? exception = null)
            => ConsoleWindow.NewLogEntries.Enqueue((text, new(DateTimeOffset.Now, level, exception, new([]), plugin is null ? [new("Dalamud.ModuleName", new Serilog.Events.ScalarValue("x"))] : [new("Dalamud.PluginName", new Serilog.Events.ScalarValue(plugin))])));
        void Tick() { log.FrameworkOnUpdate(null!); Idle(3); }
        log.IsOpen = true; log.SizeCondition = ImGuiCond.Always; log.Position = new(60, 60); log.Size = new(1000, 620); Idle(); Shot("日志-空");
        for (var i = 0; i < 60; i++)
        {
            Say(Serilog.Events.LogEventLevel.Information, $"[PluginManager] 第 {i} 条：已加载示例插件，耗时 {i * 3} 毫秒");
            if (i % 9 == 4) Say(Serilog.Events.LogEventLevel.Warning, "[示例战斗统计] 配置文件是旧版本，已自动升级", "Sample0");
            if (i % 15 == 7) Say(Serilog.Events.LogEventLevel.Error, "[聊天翻译] 连接服务器失败\n  at Sample.Connect()\n  at Sample.Run()", "Sample4", new InvalidOperationException());
            if (i % 5 == 0) Say(Serilog.Events.LogEventLevel.Debug, "[SERVICE] 调试信息");
        }
        Tick(); Tick(); Shot("日志-新排版");
        ImGuiP.FindWindowByName("Dalamud Console"); var bottom = log.filteredLogEntries.Count;
        log.showFilterToolbar = true; log.pluginFilters.Add(new() { Source = "Sample4", Level = Serilog.Events.LogEventLevel.Debug }); log.QueueRefilter(); Tick(); Shot("日志-筛选");
        Console.WriteLine($"日志筛选: 全部 {bottom} 行，只看 Sample4 后 {log.filteredLogEntries.Count} 行");
        log.pluginFilters.Clear(); log.showFilterToolbar = false; log.TextFilter = "升级"; Tick(); Shot("日志-搜索"); Console.WriteLine("日志搜索“升级”: " + log.filteredLogEntries.Count + " 行"); log.TextFilter = "("; Tick(); Shot("日志-正则错误"); log.TextFilter = ""; Tick();
        log.Size = new(500, 400); Tick(); Shot("日志-最小"); log.showFilterToolbar = true; Tick(); Shot("日志-最小带筛选"); log.showFilterToolbar = false; log.IsOpen = false; Idle();

        var title = ui.titleScreenMenuWindow; title.IsOpen = true; Idle(); Shot("标题菜单-收起");
        Vector2 at = new(30, 225); for (var i = 0; i < 40; i++) Frame(at); Shot("标题菜单-展开");
        at = new(120, 325); for (var i = 0; i < 20; i++) Frame(at); Shot("标题菜单-指着第三项"); Frame(at, true); Frame(at); Console.WriteLine("点第三项触发: " + triggered);
        Idle(60); Console.WriteLine("移开后状态: " + title.state); title.IsOpen = false; Idle();
    }

    private static string ran = "";
    private static void Press(ImGuiKey key) { io.AddKeyEvent(key, true); Frame(Away); io.AddKeyEvent(key, false); for (var i = 0; i < 5; i++) Frame(Away); }

    // 快捷搜索和插件自己的设置窗口
    private static readonly HashSet<int> keys = [];

    // 安装器和设置顶部的入口，以及设置里的改键页
    private static void Entrances(DalamudInterface ui, SearchBox box, Options options, SearchHotkey hotkey)
    {
        var settings = ui.settingsWindow; var installer = ui.pluginWindow;
        var entry = TextAt("快捷搜索"); for (var i = 0; i < 12; i++) Frame(entry); Shot("入口-安装器悬停");
        Tap("快捷搜索"); Idle(12); Shot("入口-安装器打开"); Console.WriteLine("点安装器入口后搜索框打开=" + box.IsOpen); Press(ImGuiKey.Escape); Idle(12); Console.WriteLine($"Esc 后搜索框打开={box.IsOpen}，安装器还开着={installer.IsOpen}");
        installer.IsOpen = false; settings.IsOpen = true; settings.Position = new(20, 20); settings.Size = new(940, 680); Idle(6); Shot("入口-设置");
        Tap("快捷搜索"); Idle(12); Console.WriteLine("点设置入口后搜索框打开=" + box.IsOpen); foreach (var letter in "快捷键") io.AddInputCharacter(letter); Idle(8); Shot("入口-搜快捷键"); Press(ImGuiKey.Enter); Idle(12); Shot("入口-改键页"); Console.WriteLine($"搜快捷键回车后: 搜索框打开={box.IsOpen}，看到改键页={Has("用快捷键打开快捷搜索")}，有链接={Has("作者的 GitHub") && Has("DACT 仓库")}");
        Tap("Ctrl+Shift+T", -1); Shot("入口-录制"); Console.WriteLine("正在录制=" + hotkey.Recording); keys.Add(0x1B); hotkey.Poll(() => true); Console.WriteLine($"按 Esc: 录制={hotkey.Recording}，这一下 Esc 不关窗口={hotkey.Busy}"); keys.Clear(); hotkey.Poll(() => true); Console.Write($"刚松开还算在录制={hotkey.Busy}，"); Thread.Sleep(260); Console.WriteLine("之后恢复正常=" + !hotkey.Busy); Idle(2);
        Tap("Ctrl+Shift+T", -1); keys.UnionWith([18, 'J']); hotkey.Poll(() => true); keys.Clear(); hotkey.Poll(() => true); Idle(3); Shot("入口-改键后"); Console.WriteLine("改成 " + SearchHotkey.Name(options.Key, options.Modifiers) + "，有恢复默认=" + Has("恢复默认")); Tap("恢复默认"); Console.WriteLine("恢复成 " + SearchHotkey.Name(options.Key, options.Modifiers));
        Tap("常规"); Console.WriteLine($"切回常规后改键页还在={Has("用快捷键打开快捷搜索")}");
        foreach (var word in new[] { "快捷键", "DACT", "字体" }) { settings.searchInput = word; Idle(3); Console.WriteLine($"设置里搜“{word}”: 有改键页={Has("用快捷键打开快捷搜索")}"); if (word == "快捷键") Shot("入口-设置里搜快捷键"); }
        settings.searchInput = ""; settings.IsOpen = false; installer.IsOpen = true; Idle(6);
    }

    // 停用、更新时的等待对话框
    private static void Waiting(PluginInstallerWindow installer)
    {
        installer.IsOpen = true; installer.Position = new(20, 20); installer.Size = new(1140, 760); Idle(6); var rest = installer.loadingIndicatorKind; Service<DalamudConfiguration>.Get().ReduceMotions = false;
        void Run(PluginInstallerWindow.LoadingIndicatorKind kind, string name, int frames)
        {
            installer.loadingIndicatorKind = kind; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.InProgress; Idle(frames); Console.WriteLine($"{name}: 对话框={Has("正在停用插件") || Has("正在更新插件")}"); Shot("等待-" + name);
            var before = installer.categoryManager.CurrentGroupKind; if (frames > 12) { Tap("更新日志"); Console.WriteLine("  期间点左侧没有反应=" + (before == installer.categoryManager.CurrentGroupKind)); }
            installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Complete; Idle(3); Console.WriteLine($"  刚结束时对话框={Has("正在停用插件") || Has("正在更新插件")}"); Idle(60); Console.WriteLine($"  之后对话框={Has("正在停用插件") || Has("正在更新插件")}");
        }
        Run(PluginInstallerWindow.LoadingIndicatorKind.DisablingSingle, "很快就完成", 6);
        Run(PluginInstallerWindow.LoadingIndicatorKind.DisablingSingle, "停用", 40);
        Run(PluginInstallerWindow.LoadingIndicatorKind.UpdatingAll, "全部更新", 48);
        installer.loadingIndicatorKind = rest; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Idle; Idle(6); Service<DalamudConfiguration>.Get().ReduceMotions = true;
    }

    // 更新插件时，后台线程先占住插件列表的锁，再通知安装器换列表，那一步要用安装器的锁。画面这边正占着安装器的锁，
    // 所以绘制途中只要等一下插件列表的锁，两边就互相等下去，游戏卡死（国际服 0.8.0.0 及以前会这样）。
    private static void Racing(PluginInstallerWindow installer)
    {
        var manager = Service<PluginManager>.Get(); var groups = installer.categoryManager; var (kind, group, category) = (installer.loadingIndicatorKind, groups.CurrentGroupKind, groups.CurrentCategoryKind);
        var lists = (installer.pluginListInstalled, installer.pluginListUpdatable, installer.pluginListAvailable); long drawn = 0, last = -1; var stuck = 0; var stop = false;
        using var alarm = new Timer(_ =>
        {
            var now = Interlocked.Read(ref drawn); stuck = now == last ? stuck + 1 : 0; last = now;
            // 真的卡死时主线程再也不会回来，只能在这里报告并结束
            if (stuck >= 4 && !Volatile.Read(ref stop)) { Console.WriteLine($"卡死: 更新途中画到第 {now} 帧后画面停住"); Console.Out.Flush(); Environment.Exit(5); }
        }, null, 1000, 1000);
        installer.IsOpen = true; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.InProgress;
        int notified = 0, retried = 0;
        var worker = new Thread(() => { while (!Volatile.Read(ref stop)) { using (manager.GetSyncScope()) { Thread.Sleep(2); installer.OnInstalledPluginsChanged(); } notified++; Thread.Sleep(1); } }) { IsBackground = true }; worker.Start();
        // 合集编辑页是卫月原来的代码，每个插件都要取一次列表。底部的“更新插件”在这一页也能点。
        var profiles = installer.profileManagerWidget; var owner = Service<ProfileManager>.Get(); var config = Service<DalamudConfiguration>.Get(); var enabled = config.ProfilesEnabled; config.ProfilesEnabled = true; config.ProfilesHasSeenTutorial = true;
        var sample = owner.AddNewProfile(); foreach (var entry in owner.DefaultProfile.modelV1.Plugins.Take(6)) sample.modelV1.Plugins.Add(entry); var edited = sample.Guid;
        void Edit(bool on) { Set(profiles, "mode", Enum.ToObject(typeof(ProfileManagerWidget).GetNestedType("Mode", BindingFlags.NonPublic)!, on ? 1 : 0)); Set(profiles, "editingProfileGuid", on ? edited : null); }
        foreach (var way in new[] { PluginInstallerWindow.LoadingIndicatorKind.UpdatingSingle, PluginInstallerWindow.LoadingIndicatorKind.UpdatingAll, PluginInstallerWindow.LoadingIndicatorKind.Installing })
        {
            groups.CurrentGroupKind = way == PluginInstallerWindow.LoadingIndicatorKind.UpdatingAll ? PluginCategoryManager.GroupKind.Installed : PluginCategoryManager.GroupKind.Available;
            installer.loadingIndicatorKind = way; for (var i = 0; i < 160; i++) { Idle(1); Interlocked.Increment(ref drawn); if (Has("正在刷新……")) retried++; }
        }
        Console.WriteLine($"更新途中整个窗口变成“正在刷新”: {retried} 帧（应为 0）");
        groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Installed; groups.CurrentCategoryKind = PluginCategoryManager.CategoryKind.PluginProfiles; Edit(true); var edits = 0;
        for (var i = 0; i < 120; i++) { Idle(1); Interlocked.Increment(ref drawn); if (Has("背包搜索")) edits++; }
        Console.WriteLine($"更新途中合集编辑页: 120 帧里有 {edits} 帧画出了插件"); Edit(false);
        Volatile.Write(ref stop, true); worker.Join(); Console.WriteLine($"更新途中不卡死: 画了 {drawn} 帧，后台换了 {notified} 次列表");

        // 插件列表一直被占着时，逐页看画面会不会停下来等。更新时会停在哪一页由用户决定，每一页都要能画。
        void Held(string name)
        {
            using var held = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); var waited = false;
            var holder = new Thread(() => { using (manager.GetSyncScope()) { held.Set(); waited = !release.Wait(700); } }) { IsBackground = true }; holder.Start(); held.Wait();
            Idle(3); release.Set(); holder.Join(); Console.WriteLine($"列表被占着时 {name}: {(waited ? "画面在等" : "照常画")}");
        }
        foreach (var (g, c, name) in new[]
        {
            (PluginCategoryManager.GroupKind.Installed, PluginCategoryManager.CategoryKind.All, "已安装"), (PluginCategoryManager.GroupKind.Installed, PluginCategoryManager.CategoryKind.UpdateablePlugins, "可更新"),
            (PluginCategoryManager.GroupKind.Installed, PluginCategoryManager.CategoryKind.PluginProfiles, "合集"), (PluginCategoryManager.GroupKind.Available, PluginCategoryManager.CategoryKind.All, "所有插件"),
            (PluginCategoryManager.GroupKind.Changelog, PluginCategoryManager.CategoryKind.PluginChangelogs, "更新日志"),
        })
        {
            groups.CurrentGroupKind = g; groups.CurrentCategoryKind = c; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Idle; Idle(50); Held(name);
            installer.loadingIndicatorKind = PluginInstallerWindow.LoadingIndicatorKind.UpdatingAll; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.InProgress; Idle(20); Held(name + "，正在更新");
        }
        groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Installed; groups.CurrentCategoryKind = PluginCategoryManager.CategoryKind.PluginProfiles; installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Idle; Edit(true); Idle(60); Held("合集编辑");
        Idle(4); Console.WriteLine($"平时合集编辑页画出了插件={Has("背包搜索")}"); Shot("合集编辑"); Edit(false);
        owner.profiles.Remove(sample); config.SavedProfiles?.Remove(sample.Model); config.ProfilesEnabled = enabled;
        (installer.pluginListInstalled, installer.pluginListUpdatable, installer.pluginListAvailable) = lists;
        installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Idle; installer.loadingIndicatorKind = kind; groups.CurrentGroupKind = group; groups.CurrentCategoryKind = category; Idle(60);
    }

    private static void Search(DalamudInterface ui, SearchBox box, OptionsWindow panel, Options options, SearchHotkey hotkey, CoreWindows core)
    {
        var down = keys;
        // 开关动画逐帧看：放大淡入，关闭时收起，选中条滑动
        // 卫月自己的窗口关闭时要截图淡出，离线没有那个服务，所以只在这几步打开动画
        Service<DalamudConfiguration>.Get().ReduceMotions = false;
        io.DeltaTime = 1f / 60; box.ToggleSearch(); for (var i = 1; i <= 10; i++) { Frame(Away); if (i is 3 or 5 or 10) Shot("动效-打开" + i); }
        Idle(6);
        // 展开过程逐帧看高度，应当一路变高，不能跳也不能来回
        foreach (var letter in "窗口") io.AddInputCharacter(letter); var heights = new List<float>(); for (var i = 0; i < 20; i++) { Frame(Away); heights.Add(ImGuiP.FindWindowByName("###EorzeaUiSearch").Size.Y); if (i is 2 or 5) Shot("动效-展开" + i); }
        Console.WriteLine("展开高度: " + string.Join(" ", heights) + $"，一路变高={heights.Zip(heights.Skip(1)).All(x => x.Second >= x.First)}");
        for (var i = 0; i < 2; i++) { io.AddKeyEvent(ImGuiKey.Backspace, true); Frame(Away); io.AddKeyEvent(ImGuiKey.Backspace, false); Frame(Away); }
        heights.Clear(); for (var i = 0; i < 20; i++) { Frame(Away); heights.Add(ImGuiP.FindWindowByName("###EorzeaUiSearch").Size.Y); } Console.WriteLine("收回高度: " + string.Join(" ", heights));
        io.AddKeyEvent(ImGuiKey.DownArrow, true); Frame(Away); io.AddKeyEvent(ImGuiKey.DownArrow, false); Idle(24);
        io.AddKeyEvent(ImGuiKey.DownArrow, true); Frame(Away); io.AddKeyEvent(ImGuiKey.DownArrow, false); Frame(Away); Frame(Away); Shot("动效-选中条滑动"); Idle(20);
        // 鼠标停着不抢选择，动了才跟着选
        var spot = ImGuiP.FindWindowByName("###EorzeaUiSearch").Pos + new Vector2(200, 60 + 4 + 30 + 40 + 20); Frame(spot); Frame(spot); Frame(spot); Shot("动效-鼠标选中"); Idle(20);
        box.ToggleSearch(); for (var i = 1; i <= 8; i++) { Frame(Away); if (i is 3) Shot("动效-关闭3"); if (!box.IsOpen) { Console.WriteLine($"关闭动画 {i} 帧后真正关闭"); break; } }
        box.ToggleSearch(); Idle(4); box.ToggleSearch(); Idle(2); box.ToggleSearch(); Idle(12); Console.WriteLine("关到一半又打开: 打开=" + box.IsOpen); var frame = ImGuiP.FindWindowByName("###EorzeaUiSearch"); var cross = frame.Pos + new Vector2(frame.Size.X - 14, 15); Frame(cross); Frame(cross); Frame(cross, true); Frame(cross); Idle(12); Console.WriteLine($"点右上角没有反应={box.IsOpen}"); Shot("搜索-没有叉"); Press(ImGuiKey.Escape); Idle(12); Console.WriteLine($"  按 Esc 能关={!box.IsOpen}"); box.ToggleSearch(); Idle(20); Click(1100, 780); Idle(12); Console.WriteLine($"  点旁边能关={!box.IsOpen}"); Service<DalamudConfiguration>.Get().ReduceMotions = true;
        io.DeltaTime = 1f / 20;
        string List() => string.Join("、", box.Results.Take(4).Select(x => x.Title)) + $"（{box.Results.Count} 条）";
        void Type(string text) { foreach (var letter in text) io.AddInputCharacter(letter); Idle(3); }
        box.ToggleSearch(); Idle(12); Shot("搜索-空"); var bare = ImGuiP.FindWindowByName("###EorzeaUiSearch"); Press(ImGuiKey.Enter); Console.WriteLine($"没输入按回车没有反应={box.IsOpen}，高度={bare.Size.Y}");
        Press(ImGuiKey.DownArrow); Idle(12); Shot("搜索-按下键展开"); Console.WriteLine($"按下键展开常用页面: 高度={bare.Size.Y}"); Type("更新"); Idle(8); for (var i = 0; i < 2; i++) Press(ImGuiKey.Backspace); Idle(12); Console.WriteLine($"删光后收回一条: 高度={bare.Size.Y}"); Console.WriteLine("没输入: " + List() + " 打开=" + box.IsOpen);
        Type("战斗"); Shot("搜索-战斗"); Console.WriteLine("输入“战斗”: " + List());
        Press(ImGuiKey.DownArrow); Press(ImGuiKey.Enter); Console.WriteLine($"下键加回车后: DACT 收到“{ran}”，搜索框打开={box.IsOpen}");
        var config = Service<DalamudConfiguration>.Get(); var before = config.DutyFinderTaskbarFlash;
        box.ToggleSearch(); Idle(8); Type("任务栏"); Shot("搜索-开关");
        Press(ImGuiKey.Enter); Idle(3); Console.WriteLine($"回车切换开关: {before}->{config.DutyFinderTaskbarFlash}，搜索框打开={box.IsOpen}"); config.DutyFinderTaskbarFlash = before;
        Type("qzqz"); Console.WriteLine("切换后还能继续输入: " + (box.Results.Count == 0)); Shot("搜索-无结果");
        Press(ImGuiKey.Escape); box.ToggleSearch(); Idle(8); Type("翻译"); Console.WriteLine("翻译: " + List() + string.Join("、", box.Results.Select(x => x.Where))); Press(ImGuiKey.Escape);
        box.ToggleSearch(); Idle(8); Type("窗口"); Shot("搜索-窗口"); Console.WriteLine("窗口: " + List());
        Press(ImGuiKey.Escape); Console.WriteLine("Esc 后打开: " + box.IsOpen);
        box.ToggleSearch(); Idle(8); Type("窗口合并"); Console.WriteLine("窗口合并: " + List()); Press(ImGuiKey.Enter); Idle(4); Shot("搜索-跳到设置");
        Console.WriteLine("跳转后: 设置窗口打开=" + ui.settingsWindow.IsOpen + " 搜索词=" + ui.settingsWindow.searchInput);
        box.ToggleSearch(); Idle(8); Type("外观 设置"); Console.WriteLine("外观 设置: " + List()); Press(ImGuiKey.Enter); Idle(4); Shot("搜索-跳到分类");
        Console.WriteLine($"再跳到分类后: 搜索词=“{ui.settingsWindow.searchInput}” 分类={ui.settingsWindow.tabs.FirstOrDefault(x => x.IsOpen)?.Kind}"); ui.settingsWindow.IsOpen = false; Idle();
        // 点列表空白处、连着打字，输入框都不能丢字
        box.ToggleSearch(); Idle(8); Type("更"); var pane = ImGuiP.FindWindowByName("###EorzeaUiSearch"); Click(pane.Pos.X + 100, pane.Pos.Y + 60 + 16); Type("新"); Console.WriteLine($"点空白处后接着打字: {List()}"); Press(ImGuiKey.Escape);
        box.ToggleSearch(); Idle(2); foreach (var letter in "更新") { io.AddInputCharacter(letter); Frame(Away); } Idle(6); Console.WriteLine($"刚打开就打字: {List()}"); Press(ImGuiKey.Escape);
        // 大字号和矮屏幕
        io.FontGlobalScale = 1.5f; box.ToggleSearch(); Idle(12); Type("窗口"); Idle(8); Shot("搜索-字号150%"); Press(ImGuiKey.Escape); io.FontGlobalScale = 1;
        io.DisplaySize = new(1180, 480); box.ToggleSearch(); Idle(12); Press(ImGuiKey.DownArrow); Idle(8); Shot("搜索-矮屏幕"); pane = ImGuiP.FindWindowByName("###EorzeaUiSearch"); Console.WriteLine($"矮屏幕 480: 窗口底边在 {pane.Pos.Y + pane.Size.Y}"); Press(ImGuiKey.Escape); io.DisplaySize = new(1180, 800); Idle(4);
        box.ToggleSearch(); Idle(8); ImGui.SetWindowFocus((string)null!); Idle(8); Console.WriteLine("失去焦点后打开: " + box.IsOpen);

        // 搜索的匹配和排序：左边是输入，右边是应当排第一的名称，空的表示不应当有结果
        box.ToggleSearch(); Idle(4); options.Recent.Clear(); box.ToggleSearch(); Idle(12); box.ToggleSearch(); var wrong = 0; var cases = new (string Text, string First)[]
        {
            ("更新日志", "更新日志"), ("gengxinrizhi", "更新日志"), ("gxrz", "更新日志"), ("geng xin ri zhi", "更新日志"), ("gengxrz", "更新日志"), ("GXRZ", "更新日志"), ("beibaosousuo", "背包搜索"), ("bbss", "背包搜索"), ("bei bao", "背包搜索"),
            ("设置", "卫月设置"), ("插件仓库", "插件仓库"), ("cjck", "插件仓库"), ("chongzhi", "清空当前战斗"), ("qingkong", "清空当前战斗"), ("报错", "日志窗口"), ("baocuo", "日志窗口"), ("console", "日志窗口"), ("字号", "字体和界面大小"), ("外观 设置", "外观"), ("anzhuang", "已安装插件"), ("xiazai", "所有插件"), ("hong", "宏编辑器"), ("hbjq sz", "宏编辑器 设置"),
            ("/sample0", "/sample0"), ("sample0", "/sample0"), ("/sample0 open now", "/sample0 open now"), ("/nothing here", ""), ("qzqz", ""), (" 更新日志 ", "更新日志"),
        };
        foreach (var (text, first) in cases) { box.Find(text); var got = box.Results.Count == 0 ? "" : box.Results[0].Title; if (got == first) continue; wrong++; Console.WriteLine($"搜索不对“{text}”: 第一条是“{got}”，应为“{first}”；" + string.Join("、", box.Results.Take(6).Select((x, i) => $"{x.Title}<{box.Heads[i]}>"))); }
        Console.WriteLine($"搜索用例: {cases.Length} 个，不对 {wrong} 个");
        foreach (var text in new[] { "g", "s", "sh", "wrath", "翻译", "插件", "战斗", "dact", "窗口", "auto" }) { box.Find(text); Console.WriteLine($"搜索样子“{text}” {box.Results.Count} 条: " + string.Join(" ", box.Results.Select((x, i) => (i == 0 || box.Heads[i] != box.Heads[i - 1] ? $"【{box.Heads[i]}】" : "、") + x.Title).Take(16))); }
        // 每打一个字都要重算一遍，条目很多时也不能让游戏掉帧
        var watch = System.Diagnostics.Stopwatch.StartNew(); var many = Enumerable.Range(0, 2000).Select(i => new Matcher(Samples[i % Samples.Length].Name + " 设置 AutoDuty " + i, "InternalName" + i + " 安装 下载", "卫月设置 · 插件 · 说明里写了一长段文字，用来看看包含判断要多久")).ToArray(); var made = watch.Elapsed.TotalMilliseconds;
        var slowest = 0d; foreach (var text in new[] { "g", "gengxin", "wrathcombo", "shezhishezhishezhi", "插件 设置", "nnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnn" }) { watch.Restart(); foreach (var one in many) one.Score(text); slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds); }
        Console.WriteLine($"搜索速度: 准备 2000 条 {made:0.0} 毫秒，最慢一次匹配 {slowest:0.0} 毫秒");
        // 带参数的命令原样执行；用过的排到前面，也出现在没输入时的列表里
        ran = "没收到"; box.Find("/actcompat meter on"); Press(ImGuiKey.Enter); Idle(3); Console.WriteLine($"搜索执行命令: 收到“{ran}”，搜索框打开={box.IsOpen}");
        box.ToggleSearch(); Idle(8); Type("性能"); Press(ImGuiKey.Enter); Idle(4); kept = 0; box.ToggleSearch(); Idle(8); Type("任务栏"); Press(ImGuiKey.Enter); Idle(3); var flash = config.DutyFinderTaskbarFlash; Press(ImGuiKey.Enter); Idle(3); Press(ImGuiKey.Escape); Idle(3);
        Console.WriteLine($"搜索记住用过的: {string.Join("、", options.Recent.Select(x => x.Replace("\n", ":")))}，保存 {kept} 次，开关来回切换后={config.DutyFinderTaskbarFlash == before}（中间={flash != before}）");
        box.ToggleSearch(); Idle(12); Press(ImGuiKey.DownArrow); Idle(12); Shot("搜索-最近用过"); Console.WriteLine("搜索没输入时: " + string.Join("、", box.Results.Take(4).Select((x, i) => $"{x.Title}<{box.Heads[i]}>")) + "，重复 " + (box.Results.Count - box.Results.Select(x => x.Key).Distinct().Count()) + " 条");
        Type("gengx"); Idle(8); Shot("搜索-拼音"); Press(ImGuiKey.Escape); box.ToggleSearch(); Idle(8); Type("更新"); Idle(8); Shot("搜索-更新"); Press(ImGuiKey.Escape); box.ToggleSearch(); Idle(8); Type("/sample0 open now"); Idle(8); Shot("搜索-带参数"); Press(ImGuiKey.Escape); options.Recent.Clear(); Idle(8);

        foreach (var word in new[] { "更新", "字体", "示例" }) { box.Find(word); Console.WriteLine($"说明里的例子“{word}”: {List()}"); }

        box.ToggleSearch(); Idle(8); Type("仓库"); Press(ImGuiKey.Enter); Idle(4); Console.WriteLine($"搜“仓库”回车: 分类={ui.settingsWindow.tabs.FirstOrDefault(x => x.IsOpen)?.Kind}，列表 {List()}"); ui.settingsWindow.IsOpen = false; Idle();
        Shared(box, List, Type);

        // 快捷键：按住只触发一次，修饰键多了少了都不触发，录制后用新按键。
        bool Poll(params int[] keys) { down.Clear(); down.UnionWith(keys); return hotkey.Poll(() => true); }
        Console.WriteLine($"快捷键: 按下 {Poll(17, 16, 'T')} 按住 {Poll(17, 16, 'T')} 松开 {Poll()} 再按 {Poll(17, 16, 'T')} 少 Shift {Poll()}{Poll(17, 'T')} 多 Alt {Poll()}{Poll(17, 16, 18, 'T')}");
        panel.IsOpen = true; panel.Position = new(300, 200); Idle(4); Shot("设置-本插件"); foreach (var (name, url) in new[] { ("作者的 GitHub", "https://github.com/JackyWilliam"), ("DACT 仓库", "https://github.com/JackyWilliam/DalamudActCompat") }) { var link = TextAt(name); for (var i = 0; i < 4; i++) Frame(link); Console.WriteLine($"本插件设置里的链接“{name}”: 悬停显示地址={Has(url)}"); if (name[0] == 'D') Shot("设置-链接悬停"); } Idle(); hotkey.Recording = true; Idle(2); Shot("设置-录制快捷键");
        Poll(); Poll('J'); var alone = hotkey.Recording; Poll(18, 'J');
        Console.WriteLine($"录制: 单独字母被忽略={alone}，录到 {SearchHotkey.Name(options.Key, options.Modifiers)}，录完按着不触发={!Poll(18, 'J')}，松开再按={Poll()}{Poll(18, 'J')}");
        panel.IsOpen = false; Idle(); system.RemoveWindow(box); system.RemoveWindow(panel); io.DeltaTime = 1f / 60; Idle();
    }

    // 插件拿到的接口对象，只有 IPC 是真的。
    private static readonly Dalamud.Plugin.IDalamudPluginInterface Gates = Make<Dalamud.Plugin.IDalamudPluginInterface>((method, arguments) =>
    {
        if (!method.Name.StartsWith("GetIpc")) return null;
        var types = method.GetGenericArguments(); var open = new[] { typeof(CallGatePubSub<>), typeof(CallGatePubSub<,>), typeof(CallGatePubSub<,,>) }[types.Length - 1];
        return Activator.CreateInstance(open.MakeGenericType(types), arguments![0], null);
    });

    // 新版 DACT 带搜索接口的情况：登记和 DACT 的 SearchIpc 相同名称、相同类型的三个通道。
    private static void Shared(SearchBox box, Func<string> list, Action<string> type)
    {
        var on = new Dictionary<string, bool?> { ["a"] = null, ["b"] = null, ["c"] = true, ["d"] = false, ["e"] = false, ["f"] = null }; var opened = ""; var running = true; var broken = false;
        var lister = Gates.GetIpcProvider<List<(string, int, string, string, string, bool?)>>("DalamudActCompat.Search.List");
        var opener = Gates.GetIpcProvider<string, bool>("DalamudActCompat.Search.Open"); var setter = Gates.GetIpcProvider<string, bool, bool>("DalamudActCompat.Search.Set");
        lister.RegisterFunc(() => broken ? throw new InvalidOperationException("DACT 出错") :
        [
            ("a", 1, "战斗统计", "", "战斗统计 Combat Meter", on["a"]), ("b", 1, "声音与播报", "", "声音与播报 Audio", on["b"]),
            ("c", 0, "启用解析", "主页 · 基础设置", "启用解析 Enable parsing", on["c"]), ("d", 0, "精简模式", "主页 · 基础设置", "精简模式 Simple mode", on["d"]),
            ("e", 0, "我的倒计时", "悬浮窗 · 自定义网址", "我的倒计时 悬浮窗 Overlays", on["e"]), ("f", 2, "怎么设置悬浮窗", "帮助", "悬浮窗 overlay help", on["f"]),
        ]);
        opener.RegisterFunc(id => { opened = id; return true; });
        setter.RegisterFunc((id, value) => { if (id == "e" && !running) return false; on[id] = value; if (id == "d") on["e"] = false; return true; });

        box.ToggleSearch(); Idle(12); Shot("搜索-接口-空"); Console.WriteLine("有接口，没输入: " + string.Join("、", box.Results.Where(x => x.Group == 0).Select(x => x.Title)));
        type("悬浮窗"); Shot("搜索-接口-悬浮窗"); Console.WriteLine("悬浮窗: " + string.Join("、", box.Results.Select(x => $"{x.Title}[{x.Group}]")));
        Press(ImGuiKey.Escape); box.ToggleSearch(); Idle(8); type("倒计时"); Press(ImGuiKey.Enter); Idle(3);
        Console.WriteLine($"回车打开悬浮窗: {on["e"]}，列表里={box.Results[0].Get!()}，搜索框打开={box.IsOpen}"); Shot("搜索-接口-已打开");
        // 精简模式会带着关掉悬浮窗，列表里的状态要跟着变
        Press(ImGuiKey.Escape); box.ToggleSearch(); Idle(8); type("dact"); var row = box.Results.ToList().FindIndex(x => x.Title == "精简模式"); for (var i = 0; i < row; i++) Press(ImGuiKey.DownArrow); Press(ImGuiKey.Enter); Idle(3);
        Console.WriteLine($"切换精简模式: {on["d"]}，悬浮窗在列表里={box.Results.First(x => x.Title == "我的倒计时").Get!()}，条数不变={box.Results.Count}");
        running = false; Press(ImGuiKey.Escape); box.ToggleSearch(); Idle(8); type("倒计时"); Press(ImGuiKey.Enter); Idle(3); Shot("搜索-接口-没切换成功"); Console.WriteLine($"解析器没运行时打开: {on["e"]}");
        Press(ImGuiKey.Escape); box.ToggleSearch(); Idle(8); type("声音与播报"); Press(ImGuiKey.Enter); Idle(3); Console.WriteLine($"打开页面: DACT 收到“{opened}”，搜索框打开={box.IsOpen}");
        broken = true; box.ToggleSearch(); Idle(8); Console.WriteLine("DACT 出错时: " + string.Join("、", box.Results.Where(x => x.Group == 0).Select(x => x.Title))); Press(ImGuiKey.Escape); broken = false;
        // 搜索框开着时 DACT 被停用
        box.ToggleSearch(); Idle(8); type("启用解析"); lister.UnregisterFunc(); opener.UnregisterFunc(); setter.UnregisterFunc(); Press(ImGuiKey.Enter); Idle(3);
        Console.WriteLine($"开着时停用 DACT 再切换: 启用解析仍为 {on["c"]}，剩 {box.Results.Count} 条"); Press(ImGuiKey.Escape); Idle();
    }

    // 列出盖住某个像素的三角形，用来判断画面上的小点来自哪里。
    private static void Dot(int x, int y)
    {
        var data = ImGui.GetDrawData(); Vector2 at = new(x + .5f, y + .5f);
        for (var n = 0; n < data.CmdListsCount; n++)
        {
            var list = new ImDrawListPtr(data.CmdLists[n]);
            for (var c = 0; c < list.CmdBuffer.Size; c++) for (var i = 0; i < list.CmdBuffer[c].ElemCount; i += 3)
            {
                var cmd = list.CmdBuffer[c]; Vector2[] p = new Vector2[3]; var corner = new ImDrawVert[3];
                for (var k = 0; k < 3; k++) { corner[k] = list.VtxBuffer[(int)(list.IdxBuffer[(int)(cmd.IdxOffset + i) + k] + cmd.VtxOffset)]; p[k] = corner[k].Pos; }
                float Side(Vector2 a, Vector2 b) => (b.X - a.X) * (at.Y - a.Y) - (b.Y - a.Y) * (at.X - a.X);
                float s0 = Side(p[0], p[1]), s1 = Side(p[1], p[2]), s2 = Side(p[2], p[0]);
                if (!(s0 >= 0 && s1 >= 0 && s2 >= 0 || s0 <= 0 && s1 <= 0 && s2 <= 0)) continue;
                Console.WriteLine($"  像素({x},{y}) 列表{n} 命令{c} 贴图{cmd.TextureId.Handle} {p[0]} {p[1]} {p[2]} 边值 {s0:0.##},{s1:0.##},{s2:0.##} 颜色 {corner[0].Col:x8} uv {corner[0].Uv}");
            }
        }
    }

    // 各种尺寸的按钮和卫月自带组件，专门看比例。全是普通插件会写的代码。
    private sealed class SizesWindow() : Window("控件比例", ImGuiWindowFlags.None)
    {
        private bool a = true, b, c = true; private float slider = 35, narrow = .5f; private int whole = 3, combo = 1, count = 7; private string text = "已输入的文字", empty = "", many = "第一行\n第二行"; private float drag = 1.5f, tall = .6f; private Vector4 color = new(.9f, .5f, .2f, 1);
        public override void Draw()
        {
            using var icon = Dalamud.Interface.Utility.Raii.ImRaii.PushId("sizes");
            var s = ImGuiHelpers.GlobalScale;
            ImGui.Button("确定"); ImGui.SameLine(); ImGui.Button("保存并关闭"); ImGui.SameLine(); ImGui.Button("宽按钮", new Vector2(220, 0) * s); ImGui.SameLine(); ImGui.SmallButton("小按钮"); ImGui.SameLine(); ImGui.Button("矮", new Vector2(60, 20) * s); ImGui.SameLine(); ImGui.Button("高按钮\n两行", new Vector2(110, 48) * s);
            ImGui.Button("X"); ImGui.SameLine(); ImGui.Button("+", new Vector2(28, 28) * s); ImGui.SameLine(); ImGui.Button("-", new Vector2(28, 28) * s); ImGui.SameLine(); ImGui.Button("?", new Vector2(24, 24) * s); ImGui.SameLine(); ImGui.Button("A", new Vector2(28, 28) * s); ImGui.SameLine(); ImGui.ArrowButton("##l", ImGuiDir.Left); ImGui.SameLine(); ImGui.ArrowButton("##r", ImGuiDir.Right);
            foreach (var (glyph, i) in new[] { Dalamud.Interface.FontAwesomeIcon.Trash, Dalamud.Interface.FontAwesomeIcon.Cog, Dalamud.Interface.FontAwesomeIcon.Folder, Dalamud.Interface.FontAwesomeIcon.Search, Dalamud.Interface.FontAwesomeIcon.Plus, Dalamud.Interface.FontAwesomeIcon.Times, Dalamud.Interface.FontAwesomeIcon.Save, Dalamud.Interface.FontAwesomeIcon.ArrowUp, Dalamud.Interface.FontAwesomeIcon.Sync, Dalamud.Interface.FontAwesomeIcon.Bug }.Select((x, i) => (x, i)))
            { if (i > 0) ImGui.SameLine(); Dalamud.Interface.Components.ImGuiComponents.IconButton("i" + i, glyph); }
            ImGui.SameLine(); Dalamud.Interface.Components.ImGuiComponents.IconButton("big", Dalamud.Interface.FontAwesomeIcon.Trash, new Vector2(40, 40));
            ImGui.SameLine(); Dalamud.Interface.Components.ImGuiComponents.IconButton("red", Dalamud.Interface.FontAwesomeIcon.Trash, new Vector4(.7f, .1f, .1f, 1));
            ImGui.SameLine(); foreach (var glyph in new[] { Dalamud.Interface.FontAwesomeIcon.PowerOff, Dalamud.Interface.FontAwesomeIcon.SyncAlt, Dalamud.Interface.FontAwesomeIcon.Bolt, Dalamud.Interface.FontAwesomeIcon.Cog }) { Dalamud.Interface.Components.ImGuiComponents.IconButton("on" + (int)glyph, glyph, new Vector4(.36f, .72f, .36f, 1)); ImGui.SameLine(); }
            ImGui.NewLine();
            Dalamud.Interface.Components.ImGuiComponents.IconButtonWithText(Dalamud.Interface.FontAwesomeIcon.Download, "图标加文字"); ImGui.SameLine();
            Dalamud.Interface.Components.ImGuiComponents.ToggleButton("t1", ref a); ImGui.SameLine(); Dalamud.Interface.Components.ImGuiComponents.ToggleButton("t2", ref b); ImGui.SameLine(); Dalamud.Interface.Components.ImGuiComponents.DisabledToggleButton("t3", true); ImGui.SameLine(); Dalamud.Interface.Components.ImGuiComponents.DisabledToggleButton("t4", false);
            ImGui.SameLine(); ImGui.BeginDisabled(); ImGui.Button("禁用按钮"); ImGui.SameLine(); ImGui.Checkbox("禁用复选", ref c); ImGui.EndDisabled();
            ImGui.Checkbox("复选框", ref a); ImGui.SameLine(); ImGui.Checkbox("未选", ref b); ImGui.SameLine(); ImGui.RadioButton("单选甲", true); ImGui.SameLine(); ImGui.RadioButton("单选乙", false);
            ImGui.SetNextItemWidth(220); ImGui.InputText("输入框", ref text, 100); ImGui.SameLine(); ImGui.SetNextItemWidth(180); ImGui.InputTextWithHint("##hint", "提示文字", ref empty, 100);
            ImGui.SetNextItemWidth(220); ImGui.Combo("下拉框", ref combo, ["名称", "最近更新", "下载量"], 3); ImGui.SameLine(); ImGui.SetNextItemWidth(150); ImGui.InputInt("数字", ref count, 1);
            ImGui.SetNextItemWidth(220); ImGui.SliderFloat("滑条", ref slider, 0, 100, "%.1f %%"); ImGui.SameLine(); ImGui.SetNextItemWidth(60); ImGui.SliderFloat("窄滑条", ref narrow, 0, 1); ImGui.SameLine(); ImGui.SetNextItemWidth(90); ImGui.DragFloat("拖动", ref drag);
            ImGui.InputTextMultiline("##many", ref many, 200, new Vector2(220, 60)); ImGui.SameLine(); ImGui.VSliderFloat("##tall", new Vector2(24, 60), ref tall, 0, 1); ImGui.SameLine(); ImGui.ColorEdit4("颜色", ref color, ImGuiColorEditFlags.NoInputs);
            ImGui.SameLine(); ImGui.BeginChild("panel", new Vector2(200, 60), true, ImGuiWindowFlags.HorizontalScrollbar); ImGui.Text("带边框的子窗口，内容很长很长很长会横向滚动"); ImGui.Text("二"); ImGui.Text("三"); ImGui.EndChild();
            if (ImGui.CollapsingHeader("折叠标题", ImGuiTreeNodeFlags.DefaultOpen)) { if (ImGui.TreeNode("普通树节点")) ImGui.TreePop(); ImGui.TreeNodeEx("展开的树节点", ImGuiTreeNodeFlags.DefaultOpen); ImGui.Text("子项"); ImGui.TreePop(); }
            ImGui.CollapsingHeader("收起的标题");
            if (ImGui.BeginTabBar("tabs")) { foreach (var tab in new[] { "一般", "自动更新", "插件仓库", "名字比较长的一个标签页" }) if (ImGui.BeginTabItem(tab)) { ImGui.Text("标签内容紧跟在下面"); ImGui.EndTabItem(); } ImGui.EndTabBar(); }
            ImGui.ProgressBar(.62f, new Vector2(300, 0), "62%"); ImGui.SameLine(); ImGui.ProgressBar(.3f, new Vector2(200, 14), "");
        }
    }

    // 国服在卫月设置里有分组开关，国际服没有，只有我们自己的
    private static void Group(Options options, bool on) { if (Compat.DalamudGrouping is null) options.Grouped = on; else Compat.DalamudGrouping = on; }

    // 已安装列表的排序、搜索框的小叉、默认不分组
    private static void Listing(PluginInstallerWindow installer, CoreWindows core, Options options)
    {
        var groups = installer.categoryManager; var config = Service<DalamudConfiguration>.Get();
        groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Installed; groups.CurrentCategoryKind = PluginCategoryManager.CategoryKind.All;
        // 新装的人：卫月的开关是开的，本插件还没记过
        Compat.DalamudGrouping = true; options.Grouped = new Options().Grouped; options.DalamudGrouped = null; Idle(6);
        bool Headed() => texts.Any(x => x.Text.StartsWith("来自 ") || x.Text == "本机的开发版");
        Console.WriteLine($"新装时有分组标题={Headed()}（应为 False），卫月的开关没被改={Compat.DalamudGrouping is not false}");
        Tap("筛选"); Shot("列表-筛选默认"); Click(900, 700);
        Group(options, false); Idle(); Group(options, true); Idle(); Console.WriteLine($"在卫月设置里重新选分组后={Headed()}（应为 True）");
        Group(options, false); Idle(); Console.WriteLine($"再改回不分组后={Headed()}（应为 False）");

        // 重现真实的先后：插件还没启动完，卫月就排好了序，之后才变成已启动，而且不再通知
        var kind = installer.sortKind; installer.sortKind = PluginInstallerWindow.PluginSortKind.EnabledDisabled;
        var names = installer.pluginListInstalled.Select(x => x.Manifest.Name).ToList(); var late = installer.pluginListInstalled.First(x => x.State == PluginState.Unloaded); var name = late.Manifest.Name;
        string Shown() => string.Join(" ", texts.Where(x => names.Contains(x.Text) && x.At.X < 640).OrderBy(x => x.At.Y).Select(x => x.Text));
        installer.ResortPlugins(); Idle(6); Console.WriteLine($"启动前: {Shown()}");
        var wanted = Service<ProfileManager>.Get().DefaultProfile.modelV1.Plugins.First(x => x.InternalName == late.InternalName); wanted.IsEnabled = true;
        // 启用的过程中先不动，做完才换位置
        installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.InProgress; Set(late, "State", PluginState.Loaded); Idle(6); Console.WriteLine($"启用还没做完时: {Shown()}");
        core.Update(false); Idle(2); core.Update(true); Idle(6); Console.WriteLine($"还没做完就第一次显示: {Shown()}");
        installer.enableDisableStatus = PluginInstallerWindow.OperationStatus.Idle; Idle(6); Console.WriteLine($"“{name}”启动后: {Shown()}"); Shot("列表-启用状态");
        Console.WriteLine($"卫月自己的列表里它排第 {installer.pluginListInstalled.IndexOf(late) + 1}，共 {names.Count} 个；已启动 {installer.pluginListInstalled.Count(x => x.IsLoaded)} 个");
        config.PinnedPluginInternalName.Add(late.InternalName); Idle(3); Console.WriteLine($"置顶后第一个是它={Shown().StartsWith(name)}"); config.PinnedPluginInternalName.Clear();
        Set(late, "State", PluginState.Unloaded); wanted.IsEnabled = false; Idle(6); Console.WriteLine($"停用后: {Shown()}"); installer.sortKind = kind; installer.ResortPlugins(); Idle();

        Vector2 cross = new(937, 71);
        Click(500, 71); foreach (var letter in "战斗") { io.AddInputCharacter(letter); Frame(Away); } Idle(); Console.WriteLine($"打字后搜索=“{installer.searchText}”"); Shot("搜索-有叉");
        for (var i = 0; i < 6; i++) Frame(cross); Shot("搜索-指着叉"); Click(cross.X, cross.Y); Console.WriteLine($"点叉后搜索=“{installer.searchText}”（应为空）"); Shot("搜索-清空后");
        io.AddInputCharacter('图'); Idle(); Console.WriteLine($"不点输入框接着打字=“{installer.searchText}”（应为 图）");
        // 正在输入时 ImGui 用的是自己的缓冲，要先离开输入框，换进去的长文字才算数
        Click(900, 700); installer.searchText = string.Concat(Enumerable.Repeat("名字很长的插件", 12)); Compat.SearchChanged(installer); Idle(); Shot("搜索-很长"); Click(500, 71); Shot("搜索-很长-输入中"); Console.WriteLine($"长文字还在={installer.searchText.Length}（应为 84）"); Click(cross.X, cross.Y); Console.WriteLine($"很长时点叉后=“{installer.searchText}”（应为空）");
        Click(900, 700); Click(cross.X, cross.Y); io.AddInputCharacter('a'); Idle(); Console.WriteLine($"没有字时点右端仍能打字=“{installer.searchText}”（应为 a）"); installer.ClearSearch(); Click(900, 700);
        options.Grouped = true; Compat.DalamudGrouping = true; options.DalamudGrouped = Compat.DalamudGrouping; Idle();
    }

    private static void Scenario(PluginInstallerWindow installer, SettingsWindow settings, CoreWindows core, Options options)
    {
        var groups = installer.categoryManager;
        foreach (var (group, category, name) in new[]
        {
            (PluginCategoryManager.GroupKind.Installed, PluginCategoryManager.CategoryKind.All, "已安装"),
            (PluginCategoryManager.GroupKind.Installed, PluginCategoryManager.CategoryKind.UpdateablePlugins, "可更新"),
            (PluginCategoryManager.GroupKind.Installed, PluginCategoryManager.CategoryKind.FavoritePlugins, "收藏为空"),
            (PluginCategoryManager.GroupKind.Installed, PluginCategoryManager.CategoryKind.PluginProfiles, "合集"),
            (PluginCategoryManager.GroupKind.Changelog, PluginCategoryManager.CategoryKind.PluginChangelogs, "更新日志"),
            (PluginCategoryManager.GroupKind.Available, PluginCategoryManager.CategoryKind.All, "所有插件"),
        }) {
            groups.CurrentGroupKind = group; groups.CurrentCategoryKind = category; Idle(6);
            if (group == PluginCategoryManager.GroupKind.Changelog) { SpinWait.SpinUntil(() => installer.dalamudChangelogManager?.Changelogs is not null, 3000); Idle(2); }
            Shot("安装器-" + name);
        }

        groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Installed; groups.CurrentCategoryKind = PluginCategoryManager.CategoryKind.All; Idle(6);
        Tap("示例战斗统计"); Idle(4); Shot("复制-命令"); var command = texts.Select(x => x.Text).First(x => x.StartsWith("/sample"));
        ImGui.SetClipboardText(""); Tap(command); Console.WriteLine($"点命令按钮 {command}: 剪贴板=“{ImGui.GetClipboardText()}”，显示已复制={Has("已复制")}"); Shot("复制-点过"); Thread.Sleep(1600); Idle(); Console.WriteLine("之后变回命令=" + (Has(command) && !Has("已复制")));
        // 说明里每条带后缀的命令都要有自己的按钮，点了复制的是那一条
        foreach (var tail in new[] { " auto", " debug" })
        {
            var use = texts.Select(x => x.Text).FirstOrDefault(x => x.StartsWith("/wrath") && x.EndsWith(tail)); if (use is null) { Console.WriteLine("后缀命令没有按钮:" + tail); continue; }
            ImGui.SetClipboardText(""); Tap(use); Console.WriteLine($"点后缀命令 {use}: 剪贴板=“{ImGui.GetClipboardText()}”"); Thread.Sleep(1600); Idle();
        }
        var cut = texts.Select(x => x.Text).FirstOrDefault(x => x.StartsWith("/wrath") && x.EndsWith("…")); Console.WriteLine("太长的命令按钮上显示: " + (cut ?? "没有截短"));
        // 说明变长以后，下面几个按钮要滚下去才点得到
        var spot = TextAt("命令"); for (var i = 0; i < 40; i++) { ImGui.GetIO().AddMouseWheelEvent(0, -1); Frame(spot); } Idle(4); Shot("复制-滚到底");
        if (cut is not null) { ImGui.SetClipboardText(""); Tap(cut); Console.WriteLine("太长的命令复制到: " + ImGui.GetClipboardText()); }
        Tap("复制来源"); Console.WriteLine("复制来源: " + ImGui.GetClipboardText()); groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Available; Idle(6);

        // 用鼠标真实点击：选中未安装的插件、右键菜单、折叠仓库、筛选、搜索。
        var config = Service<DalamudConfiguration>.Get();
        Click(420, 300); Shot("操作-点选未安装插件");
        Right(420, 300); Shot("操作-右键菜单"); Click(900, 700);
        foreach (var url in new[]
        {
            "https://raw.githubusercontent.com/AtmoOmen/DalamudPlugins/main/pluginmaster.json", "https://gh.atmoomen.top/raw.githubusercontent.com/AtmoOmen/DalamudPlugins/main/pluginmaster.json",
            "https://gh.atmoomen.top/raw.githubusercontent.com/Dalamud-DailyRoutines/PluginDistD17/main/pluginmaster.json", "https://raw.githubusercontent.com/Dalamud-DailyRoutines/PluginDistD17/main/pluginmaster.json",
            "https://gitee.com/chainya/almond-plugins-cn/raw/master/pluginmaster.json", "https://puni.sh/api/repository/erdelf", "https://love.puni.sh/ment.json", "https://raw.githubusercontent.com/only", "不是网址",
        }) Console.WriteLine($"仓库名: {EorzeaUi.Windows.InstallerView.RepoName(url)}  <- {url}");
        const string group1 = "来自 plugins.example.com"; var pin = TextAt(group1);
        Tap(group1); Shot("操作-折叠仓库"); Console.WriteLine($"点标题后收起={!Has("聊天翻译")}"); Tap(group1); Console.WriteLine($"再点后展开={Compat.Collapsed(installer).Count == 0}"); // 国际服排序不同，展开的内容可能在屏幕外
#if !GLOBAL
        pin = TextAt(group1); Right(pin.X, pin.Y); Idle(3); Shot("操作-仓库右键"); Tap("置顶该插件库"); Console.WriteLine($"右键置顶: {string.Join(",", config.PinnedRepoUrls)}"); config.PinnedRepoUrls.Clear(); Idle(3);
#endif
        for (var i = 0; i < 20; i++) Frame(pin); Shot("悬停-分组标题"); var item = TextAt("传送收藏"); for (var i = 0; i < 20; i++) Frame(item); Shot("悬停-插件"); var picked = TextAt(FirstPicked); for (var i = 0; i < 20; i++) Frame(picked); Shot("悬停-选中的插件");
        Click(1026, 71); for (var i = 0; i < 20; i++) Frame(new(1010, 130)); Shot("悬停-下拉"); Click(900, 700);
        Tap("筛选"); Shot("操作-筛选"); Tap("按来源仓库分组"); Click(900, 700); Shot("操作-关掉分组"); Console.WriteLine($"关掉后还有分组标题={Has(group1)}，设置={Compat.DalamudGrouping ?? options.Grouped}");
        Tap("筛选"); Tap("按来源仓库分组"); Click(900, 700); Console.WriteLine($"重新打开后有分组标题={Has(group1)}，设置={Compat.DalamudGrouping ?? options.Grouped}");
        var hidden = installer.showUnsupportedPlugins; installer.showUnsupportedPlugins = true; installer.searchText = "插件"; Compat.SearchChanged(installer); Idle(); Shot("操作-搜索旧版插件");
        installer.searchText = "没有这个"; Compat.SearchChanged(installer); Idle(); Shot("操作-搜索无结果"); installer.ClearSearch(); installer.showUnsupportedPlugins = hidden;
        Click(100, 111); Console.WriteLine("点击侧栏后的分组: " + groups.CurrentGroupKind);
        Group(options, false); Idle(); Shot("操作-不按仓库分组"); Group(options, true);
        Listing(installer, core, options);
        installer.Size = new(830, 570); Idle(); Shot("边界-最小窗口");
        installer.Size = new(760, 500); io.FontGlobalScale = 1.5f; Idle(6); Shot("边界-字号150%"); io.FontGlobalScale = 1; installer.Size = new(1140, 760); Idle();
        groups.CurrentGroupKind = PluginCategoryManager.GroupKind.DevTools; Idle(6); Shot("安装器-开发版插件"); groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Installed; Idle();
        var plugins = Service<PluginManager>.Get();
        Set(plugins, "PluginsReady", false); Idle(); Shot("状态-加载中"); Set(plugins, "PluginsReady", true);
        Set(plugins, "SafeMode", true); groups.CurrentGroupKind = PluginCategoryManager.GroupKind.Available; Idle(); Shot("状态-安全模式"); Set(plugins, "SafeMode", false);
        var stuck = plugins.Repos[1]; Set(stuck, "State", PluginRepositoryState.Fail); Idle(); Shot("状态-仓库失败"); Set(stuck, "State", PluginRepositoryState.Success);

        installer.IsOpen = false; Idle();
        var sizes = new SizesWindow { IsOpen = true, Position = new(20, 20), Size = new(1000, 740), SizeCondition = ImGuiCond.Always }; system.AddWindow(sizes);
        Idle(6); Shot("比例-控件"); Click(500, 400); Shot("比例-有焦点");
        io.FontGlobalScale = 1.5f; Idle(6); Shot("比例-字号150%"); io.FontGlobalScale = 1; system.RemoveWindow(sizes);
        settings.IsOpen = true; settings.Position = new(120, 60); settings.Size = new(940, 680);
        Idle(6); Shot("设置-新排版");
#if GLOBAL
        // “关于”页一打开就要问游戏在哪个场景，还会放音乐。这里没有游戏，跳过打开那一步，只看画得对不对
        var about = (Dalamud.Interface.Internal.Windows.Settings.Tabs.SettingsTabAbout)settings.tabs.First(x => x.Kind == Dalamud.Interface.SettingsOpenKind.About);
        about.IsOpen = true; about.creditsText = "\nDalamud\nA FFXIV Plugin Framework\n\n\nCreated by:\n\ngoat\nYour plugins were made by:\n\n示例战斗统计 by 示例作者\n"; about.creditsThrottler.Start();
#endif
        foreach (var tab in settings.tabs) { settings.setActiveTab = tab; Idle(tab == settings.tabs[^1] ? 560 : 6); Shot("设置-" + tab.Kind); }
        settings.searchInput = "窗口"; Idle(6); Shot("设置-搜索"); settings.searchInput = "";
        Tap("常规"); Console.WriteLine("点击侧栏后的设置分类: " + string.Join(",", settings.tabs.Where(x => x.IsOpen).Select(x => x.Kind)));
        // 改一项不保存，切回原版再切过来，修改应当还在；按“不保存，关闭”再打开才恢复。
        var box = (Dalamud.Interface.Internal.Windows.Settings.Widgets.SettingsEntry<bool>)settings.tabs[0].Entries.First(x => x is Dalamud.Interface.Internal.Windows.Settings.Widgets.SettingsEntry<bool>);
        var before = box.Value; Tap(box.Name.ToString()!); var changed = box.Value;
        core.Detach(); Idle(); var kept = box.Value; core.Update(true); Idle();
        Console.WriteLine($"复选框点击 {before}->{changed}，换回原版后 {kept}，再换过来 {box.Value}");
        Click(1000, 713); Console.WriteLine("点“不保存，关闭”后窗口打开: " + settings.IsOpen); settings.IsOpen = true; Idle(); Console.WriteLine("重新打开后复选框恢复: " + (box.Value == before));
        settings.Size = new(752, 610); Idle(); Shot("边界-设置最小窗口");
        settings.IsOpen = false; Idle(); settings.IsOpen = true; Idle();
        Console.WriteLine("设置关闭再打开后，打开的分类数: " + settings.tabs.Count(x => x.IsOpen));
    }

    private static void Services(ImFontPtr iconFont, string assets, Func<int, Wrap> gameIcon)
    {
        ImGuiHelpers.MainViewport = ImGui.GetMainViewport();
        // 游戏框架指针指向空：等同于还没登录角色，合集判断会走“未登录”的分支。
        var nothing = (nint)System.Runtime.InteropServices.NativeMemory.AllocZeroed(64);
        FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Addresses.Instance.Value = nothing;
        FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Addresses.Instance.Value = (nint)System.Runtime.InteropServices.NativeMemory.AllocZeroed(16384);
        if (LangCode == "en") CheapLoc.Loc.SetupWithFallbacks(typeof(DalamudConfiguration).Assembly); else CheapLoc.Loc.Setup(File.ReadAllText(Path.Combine(assets, "loc", "dalamud", $"dalamud_{LangCode}.json")), typeof(DalamudConfiguration).Assembly);
        Service<ServiceContainer>.Provide(new ServiceContainer());
        var config = new DalamudConfiguration { DoPluginTest = true }; config.SetDefaults(); config.DtrOrder = []; config.DtrIgnore = [];
        config.EnablePluginUISoundEffects = false; config.IsFocusManagementEnabled = false; config.ReduceMotions = true; config.EnablePluginUiAdditionalOptions = false;
        Service<DalamudConfiguration>.Provide(config);

        var substance = (IFontHandleSubstance)null!;
        var manager = Make<IFontHandleManager>((m, _) => m.Name == "get_Substance" ? substance : null);
        var root = Make<IRefCountable>((_, _) => null);
        substance = Make<IFontHandleSubstance>((m, _) => m.Name switch { "get_DataRoot" => root, "GetFontPtr" => iconFont, _ => null });
#if GLOBAL
        ThreadSafety.MarkMainThread(); // 国际服真的会检查是不是在主线程上画，国服不查
#endif
        var fonts = Blank<InterfaceManager>();
#if GLOBAL
        Set(fonts, "assertHandler", new Dalamud.Interface.Internal.Asserts.AssertHandler());
#endif
        Set(fonts, "dalamudAtlas", Make<IFontAtlas>((m, _) => m.Name switch { "get_HasBuiltAtlas" => true, "get_BuildTask" => Task.CompletedTask, _ => null }));
        foreach (var name in new[] { "IconFontHandle", "IconFontFixedWidthHandle" }) Set(fonts, name, new Handle(manager));
        var plain = (IFontHandleSubstance)null!; var textManager = Make<IFontHandleManager>((m, _) => m.Name == "get_Substance" ? plain : null); var text = io.Fonts.Fonts[0];
        plain = Make<IFontHandleSubstance>((m, _) => m.Name switch { "get_DataRoot" => root, "GetFontPtr" => text, _ => null }); Set(fonts, "MonoFontHandle", new Handle(textManager));
        Set(fonts, "deferredDisposeDisposables", Activator.CreateInstance(typeof(InterfaceManager).GetField("deferredDisposeDisposables", BindingFlags.Instance | BindingFlags.NonPublic)!.FieldType));
        Service<InterfaceManager>.Provide(fonts);

        var art = Blank<DalamudAssetManager>();
        Set(art, "textureWraps", Enumerable.Range(0, Enum.GetValues<DalamudAsset>().Max(x => (int)x) + 1).Select(_ => Task.FromResult<IDalamudTextureWrap>(gameIcon(62019))).ToArray());
        Service<DalamudAssetManager>.Provide(art);
        var images = Blank<PluginImageCache>();
        Set(images, "dalamudAssetManager", art);
        var iconMap = new ConcurrentDictionary<string, PluginImageCache.LoadedIcon?>(); Set(images, "pluginIconMap", iconMap);
        var imageMap = new ConcurrentDictionary<string, IDalamudTextureWrap?[]?>(); Set(images, "pluginImagesMap", imageMap);
        Service<PluginImageCache>.Provide(images);

        var profiles = new ProfileManager(config); Service<ProfileManager>.Provide(profiles);
        var plugins = Blank<PluginManager>();
        foreach (var (name, value) in new (string, object?)[]
        {
            ("pluginListLock", new Lock()), ("bannedPlugins", Array.Empty<BannedPlugin>()), ("configuration", config), ("profileManager", profiles),
            ("PluginsReady", true), ("repoRefreshTask", Task.CompletedTask),
            ("PluginConfigs", new Dalamud.Configuration.PluginConfigurations(Path.Combine(output, "configs"))),
        }) Set(plugins, name, value);
#if !GLOBAL
        Set(plugins, "HasLoadedRepos", true); Set(plugins, "repoRefreshLock", new Lock()); Set(plugins, "lastRepoRefresh", DateTimeOffset.Now);
#endif
        Service<PluginManager>.Provide(plugins);

        var repos = new[] { MainRepo, "https://plugins.example.com/repo.json" }.Select(url =>
        {
            var repo = Blank<PluginRepository>(); Set(repo, "PluginMasterUrl", url);
#if GLOBAL
            Set(repo, "IsThirdParty", url != MainRepo);
#endif
            Set(repo, "IsEnabled", true); Set(repo, "State", PluginRepositoryState.Success); return repo;
        }).ToList();
        Set(plugins, "Repos", repos);
        var available = new List<RemotePluginManifest>(); var installed = new List<LocalPlugin>(); var updates = new List<AvailablePluginUpdate>();
        Set(plugins, "availablePluginsList", available); Set(plugins, "installedPluginsList", installed); Set(plugins, "updatablePluginsList", updates);
        Set(plugins, "openInstallerWindowPluginChangelogsLink", null);
        var commands = Blank<CommandManager>(); var map = new ConcurrentDictionary<string, IReadOnlyCommandInfo>(); var owner = new ConcurrentDictionary<(string, IReadOnlyCommandInfo), string>();
        Set(commands, "commandMap", map); Set(commands, "commandAssemblyNameMap", owner); Service<CommandManager>.Provide(commands);
        var dact = new CommandInfo((_, text) => ran = text) { HelpMessage = "Open Control Center. Args: on, off, meter" }; map["/actcompat"] = dact; owner[("/actcompat", dact)] = "DalamudActCompat";

        foreach (var (row, i) in Samples.Select((x, i) => (x, i)))
        {
            var remote = new RemotePluginManifest
            {
                Name = row.Name, InternalName = "Sample" + i, Author = row.Author, Punchline = row.Line, Description = row.Text ?? row.Line + "\n\n这里是插件作者写的完整说明，会按窗口宽度自动换行，长一点的介绍也能完整看到，不需要展开。",
                AssemblyVersion = new(1, i, 0, 3), DownloadCount = 98000 / (i + 1), LastUpdate = 1790000000 - i * 90000, RepoUrl = "https://example.com/" + i, CategoryTags = [row.Tag],
                Changelog = "・修复切换区域后窗口位置错误\n・新增按职业筛选\n・减少战斗中的内存占用", DalamudApiLevel = row.State == "旧" ? 14 : 15,
                TestingAssemblyVersion = i == 9 ? new(2, 0, 0, 0) : null, TestingDalamudApiLevel = i == 9 ? 15 : null,
            };
            Set(remote, "SourceRepo", repos[i % 5 == 4 ? 1 : 0]); available.Add(remote); iconMap[remote.InternalName] = new(gameIcon(row.Icon), DateTime.Now);
            if (i is 1 or 8) imageMap[remote.InternalName] = [gameIcon(row.Icon), gameIcon(row.Icon + 1), null, null, null]; else imageMap[remote.InternalName] = [];
            if (row.State is "" or "旧") { if (i % 2 == 0) config.SeenPluginInternalName.Add(remote.InternalName); continue; }
            var id = Guid.NewGuid();
            var manifest = new LocalPluginManifest
            {
                Name = row.Name, InternalName = remote.InternalName, Author = row.Author, Punchline = row.Line, Description = remote.Description, RepoUrl = remote.RepoUrl, DownloadCount = remote.DownloadCount,
                AssemblyVersion = row.State == "更新" ? new(1, 0, 0, 0) : remote.AssemblyVersion, WorkingPluginId = id, InstalledFromUrl = remote.SourceRepo.PluginMasterUrl == MainRepo ? MainSource : remote.SourceRepo.PluginMasterUrl, DalamudApiLevel = 15, CategoryTags = [row.Tag],
            };
            var plugin = new LocalPlugin(new FileInfo(Path.Combine(output, "none", remote.InternalName + ".dll")), manifest);
            Set(plugin, "State", row.State switch { "停用" => PluginState.Unloaded, "失败" => PluginState.LoadError, _ => PluginState.Loaded });
            Set(plugin, "dalamudInterface", plugin.IsLoaded ? Interface() : null);
            installed.Add(plugin); iconMap[id.ToString()] = iconMap[remote.InternalName];
            profiles.DefaultProfile.modelV1.Plugins.Add(new() { InternalName = remote.InternalName, WorkingPluginId = id, IsEnabled = row.State != "停用" });
            if (row.State == "更新") updates.Add(new(plugin, remote, false));
            if (i is 0 or 1) foreach (var (command, help) in new[] { ("/sample" + i, "打开主窗口"), ("/sample" + i + " config", "打开设置"), ("/wrath" + i, Wrath.Replace("/wrath", "/wrath" + i) + "\n/wrath" + i + " auto target <damage|healer> <mode> <very long placeholder> - Sets the target mode") })
            { var info = new CommandInfo((_, _) => { }) { HelpMessage = help }; map[command] = info; owner[(command, info)] = remote.InternalName; }
        }

#if GLOBAL
        // 国际服每次打开安装器都会重新下载仓库。这里不联网，把同一份清单照原样发回去；全程同步完成，画面才是确定的。
        var lists = available.GroupBy(x => x.SourceRepo.PluginMasterUrl).ToDictionary(x => x.Key, x => Newtonsoft.Json.JsonConvert.SerializeObject(x));
        var http = Blank<Dalamud.Networking.Http.HappyHttpClient>(); Set(http, "SharedHttpClient", new HttpClient(new Offline(lists))); Service<Dalamud.Networking.Http.HappyHttpClient>.Provide(http);
        var self = Blank<Dalamud.Dalamud>(); Set(self, "StartInfo", new Dalamud.Common.DalamudStartInfo { GameVersion = Dalamud.Common.Game.GameVersion.Any }); Set(plugins, "dalamud", self); Service<Dalamud.Dalamud>.Provide(self);
#endif

        // 画面只需要这些服务存在，不会真的调用它们的功能。
        Service<Dalamud.Interface.ImGuiNotification.Internal.NotificationManager>.Provide(Blank<Dalamud.Interface.ImGuiNotification.Internal.NotificationManager>());
        var atlas = Blank<FontAtlasFactory>(); Service<FontAtlasFactory>.Provide(atlas);
#if GLOBAL
        // 国际服的“关于”和“徽章”两页一创建就要用到这两项；渲染后端永远等不到，字体就不会真的去建
        Set(atlas, "InterfaceManager", fonts); Set(atlas, "BackendTask", new TaskCompletionSource<Dalamud.Interface.ImGuiBackend.IImGuiBackend>().Task);
        Service<Dalamud.Interface.Internal.Badge.BadgeManager>.Provide(new(config));
#endif
        var words = new Localization(Path.Combine(assets, "loc", "dalamud"), "dalamud_"); 
#if GLOBAL
        Set(words, "DalamudLanguageCultureInfo", Localization.GetCultureInfoFromLangCode(LangCode));
#else
        Set(words, "CurrentLanguageCode", LangCode);
#endif
        Service<Localization>.Provide(words);
        Service<Dalamud.Console.ConsoleManager>.Provide(new Dalamud.Console.ConsoleManager());
        Service<Dalamud.Game.Player.PlayerState>.Provide(Blank<Dalamud.Game.Player.PlayerState>());
        Service<Dalamud.Game.Gui.GameGui>.Provide(Blank<Dalamud.Game.Gui.GameGui>());
        Directory.CreateDirectory(Path.Combine(output, "none")); // 开发版插件会监视所在文件夹，文件夹必须存在
        var dev = new LocalDevPlugin(new FileInfo(Path.Combine(output, "none", "DevSample.dll")), new LocalPluginManifest { Name = "开发中的插件", InternalName = "DevSample", Author = "示例作者", Punchline = "从本地文件夹加载", AssemblyVersion = new(0, 1, 0, 0), DalamudApiLevel = 15, WorkingPluginId = Guid.NewGuid() }, new());
        Set(dev, "State", PluginState.Loaded); Set(dev, "dalamudInterface", Interface()); installed.Add(dev); profiles.DefaultProfile.modelV1.Plugins.Add(new() { InternalName = "DevSample", WorkingPluginId = dev.EffectiveWorkingPluginId, IsEnabled = true });
        var bar = Blank<DtrBar>(); Set(bar, "entriesLock", Activator.CreateInstance(typeof(DtrBar).GetField("entriesLock", BindingFlags.Instance | BindingFlags.NonPublic)!.FieldType)); Set(bar, "entries", new List<DtrBarEntry>());
        Service<DtrBar>.Provide(bar);
        var ui = Blank<DalamudInterface>(); system = new("DalamudCore"); Set(ui, "WindowSystem", system);
        Service<DalamudInterface>.Provide(ui);
        var installer = new PluginInstallerWindow(images, config); var settings = new SettingsWindow();
        Set(ui, "pluginWindow", installer); Set(ui, "settingsWindow", settings);
        system.AddWindow(installer); system.AddWindow(settings);
        var console = new ConsoleWindow(config); Set(ui, "consoleWindow", console); system.AddWindow(console);
        config.SavedStyles = [Compat.Copy(Dalamud.Interface.Style.StyleModelV1.DalamudStandard), Compat.Copy(Dalamud.Interface.Style.StyleModelV1.DalamudClassic), Compat.Copy(Dalamud.Interface.Style.StyleModelV1.DalamudHazy)]; config.ChosenStyle = config.SavedStyles[0].Name; config.CharacterStyleAssignments = [];
        var data = new Dalamud.Interface.Internal.Windows.Data.DataWindow(system); Set(ui, "dataWindow", data); system.AddWindow(data);
        var stat = new PluginStatWindow(); Set(ui, "pluginStatWindow", stat); system.AddWindow(stat);
        var editor = new Dalamud.Interface.Internal.Windows.StyleEditor.StyleEditorWindow { IsOpen = false }; Set(ui, "styleEditorWindow", editor); system.AddWindow(editor);
        var title = TitleMenu(config, gameIcon); Set(ui, "titleScreenMenuWindow", title); system.AddWindow(title);
        SpinWait.SpinUntil(() => installer.dalamudChangelogManager is not null, 3000);
    }

#if GLOBAL
    private sealed class Offline(Dictionary<string, string> lists) : HttpMessageHandler
    {
        // 官方仓库的插件，更新日志也要向卫月的服务器要
        private string Answer(string url) => lists.TryGetValue(url, out var list) ? list
            : url.Contains("/Plugin/History/") ? """{"Versions":[{"Version":"1.2.0.0","Dip17Track":null,"Changelog":"・修复切换区域后窗口位置错误\n・新增按职业筛选","PublishedAt":"2026-12-20T08:00:00Z","PublishedBy":"示例作者"}]}"""
            : """[{"date":"2026-12-18T08:00:00Z","version":"15.0.5.0","changes":[{"author":"goat","message":"Fix installer","sha":"0123456789","date":"2026-12-18T08:00:00Z"}]}]""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage { Content = new StringContent(Answer(request.RequestUri!.ToString())) });
    }

    // 两边列表的默认排序不同，点同一个位置选中的不是同一个插件
    private const string FirstPicked = "副本倒计时";
    private const string MainRepo = PluginRepository.MainRepoUrl, MainSource = "OFFICIAL"; // 国际服从官方仓库装的插件不记网址
#else
    private const string FirstPicked = "队伍招募筛选";
    private const string MainRepo = "https://raw.githubusercontent.com/example/PluginDist/main/pluginmaster.json", MainSource = MainRepo;
#endif

    private static readonly (string Name, string Author, string Line, string Tag, string State, int Icon, string? Text)[] Samples =
    [
        ("示例战斗统计", "示例作者", "在悬浮窗里显示团队秒伤和战斗记录", "ui", "启用", 62001, null),
        ("背包搜索", "Sample Dev", "跨雇员、部队箱和背包查找物品，并标出存放位置", "inventory", "更新", 62002, null),
        ("采集时间提醒", "示例作者", "限时采集点出现前提醒，可按职业筛选", "jobs", "启用", 62003, null),
        ("小地图增强", "Another Dev", "给小地图加上坐标、缩放和标记", "ui", "停用", 62004, null),
        ("聊天翻译", "Sample Dev", "翻译聊天框里的外语消息", "social", "失败", 62005, null),
        ("宏编辑器", "示例作者", "更大的宏编辑窗口，支持搜索和分组", "utility", "启用", 62006, null),
        ("钓鱼计时", "Another Dev", "显示咬钩时间和鱼饵记录", "jobs", "", 62007, null),
        ("音量快捷键", "示例作者", "用快捷键分别调节各类音量", "sound", "", 62008, null),
        ("幻化预览", "Sample Dev", "在任意地点试穿并保存多套幻化方案，名称很长的插件也不会挤掉状态", "ui", "", 62009, null),
        ("队伍招募筛选", "Another Dev", "按副本、职能和备注筛选招募", "social", "", 62010, null),
        ("旧版插件", "示例作者", "很久没有更新的插件", "utility", "旧", 62011, null),
        ("金碟助手", "Sample Dev", "九宫幻卡与仙人微彩提示", "minigames", "", 62012, null),
        ("传送收藏", "示例作者", "给常用传送点分组", "utility", "", 62013, null),
        ("副本倒计时", "Another Dev", "显示副本剩余时间", "ui", "", 62014, null),
    ];
}
