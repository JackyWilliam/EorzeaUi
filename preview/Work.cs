using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using EorzeaUi;
using Reloaded.Hooks;

internal static unsafe class Work
{
    internal sealed class Direct : IHooker
    {
        private static readonly List<object> alive = []; // 静态保存：钩子委托一旦被回收，原生代码回调就会崩溃
        public T Hook<T>(nint address, T detour) where T : Delegate
        {
            // 与 Dalamud 的 ReloadedHook 完全相同的创建方式
            var hook = ReloadedHooks.Instance.CreateHook(detour, address.ToInt64()); hook.Activate(); alive.Add(hook); alive.Add(detour);
            return hook.OriginalFunction;
        }
    }

    public static int Run(nint cimgui, string sqpack, string output)
    {
        Directory.CreateDirectory(output);
        ImGui.CreateContext();
        foreach (ProcessModule m in Process.GetCurrentProcess().Modules) if (m.ModuleName.StartsWith("cimgui", StringComparison.OrdinalIgnoreCase)) Console.WriteLine($"{m.BaseAddress:x} {(m.BaseAddress == cimgui ? "本次拦截" : "另一份")}");
        var io = ImGui.GetIO(); io.IniFilename = null; io.LogFilename = null; io.DisplaySize = new(1180, 800); io.DeltaTime = 1f / 60;
        ushort* ranges = stackalloc ushort[] { 0x20, 0x024f, 0x2000, 0x30ff, 0x4e00, 0x9fff, 0xff00, 0xffef, 0 };
        io.Fonts.AddFontFromFileTTF(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc"), 16, default, ranges); io.Fonts.Build();
        var raster = new NativeUiRasterizer(io.Fonts); CoreWork.Pages(io.Fonts, raster);
        var game = new Lumina.GameData(sqpack); var ids = new Dictionary<string, ImTextureID>();
        foreach (var name in GameArt.Files)
        {
            var file = game.GetFile<Lumina.Data.Files.TexFile>(GameArt.PathFor(name, true)) ?? throw new FileNotFoundException(name);
            var rgba = file.ImageData.ToArray(); for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
            var id = new ImTextureID(3000ul + (ulong)ids.Count); ids.Add(name, id); raster.AddTexture(id, rgba, file.Header.Width, file.Header.Height);
        }
        var style = EorzeaStyle.Build(true); style.Apply();
        Exception? error = null;
        var hooks = new SkinHooks(cimgui, new Direct(), new GameArt(n => ids.TryGetValue(n, out var id) ? id : null), e => error = e)
        {
            Base = [.. Enumerable.Range(0, (int)ImGuiCol.Count).Select(i => style.Colors[((ImGuiCol)i).ToString()])],
        };
        Console.WriteLine("ImGui " + ImGui.GetVersion().ToString());
        Console.WriteLine("未找到入口: " + (hooks.Missing.Count == 0 ? "无" : string.Join(",", hooks.Missing)));
        for (var f = 0; f < 4; f++) Draw(io, new(70, 232), false, () => Main("shot"));
        raster.Save(ImGui.GetDrawData(), Path.Combine(output, "拦截前.png"));
        for (var f = 0; f < 6; f++) Draw(io, new(1100, 700), false, () => Extra("shot"));
        raster.Save(ImGui.GetDrawData(), Path.Combine(output, "其他控件-拦截前.png"));
        var plain = Replay(io, "plain");

        hooks.Enabled = true;
        for (var f = 0; f < 4; f++) { Draw(io, new(70, 232), false, () => Main("shot")); CheckCommands(); }
        raster.Save(ImGui.GetDrawData(), Path.Combine(output, "拦截后.png"));
        for (var f = 0; f < 6; f++) { Draw(io, f < 4 ? new(420, 82) : new(400, 160), f == 1, () => Main("shot")); CheckCommands(); }
        raster.Save(ImGui.GetDrawData(), Path.Combine(output, "拦截后-下拉展开.png"));
        for (var f = 0; f < 6; f++) { Draw(io, new(1100, 700), false, () => Extra("shot")); CheckCommands(); }
        raster.Save(ImGui.GetDrawData(), Path.Combine(output, "其他控件-拦截后.png"));
        var skinnedLog = Replay(io, "skin");

        // 标签按游戏的宽度加宽了，下面的内容也会下移几像素，所以位置只统计移动量；返回值、悬停、按住必须逐条相同。
        // 滑条把右侧让给了数值，点同一处得到的值不同，所以它的“值有没有变”也不比较。
        static string Deed(string row) => row[..row.IndexOf(' ')] + row[row.IndexOf(row.StartsWith("滑条", StringComparison.Ordinal) ? " 悬停=" : " 返回=", StringComparison.Ordinal)..];
        var different = plain.Zip(skinnedLog).Where(p => Deed(p.First) != Deed(p.Second)).ToList();
        Console.WriteLine($"位置有变化的记录 {plain.Zip(skinnedLog).Count(p => p.First != p.Second)} 条");
        Console.WriteLine($"点击回放: {plain.Count} 条记录，其中点中 {plain.Count(x => x.Contains("返回=True"))} 次，拦截前后不同 {different.Count} 条，条数{(plain.Count == skinnedLog.Count ? "一致" : "不一致")}");
        foreach (var (x, y) in different.Take(5)) Console.WriteLine($"  前 {x}\n  后 {y}");
        Console.WriteLine($"绘制命令检查: {commandLists} 个窗口绘制列表，问题 {commandProblems} 个");
        Console.WriteLine(error is null ? "绘制无异常" : error.ToString());
        return error is null && different.Count == 0 && plain.Count == skinnedLog.Count && commandProblems == 0 ? 0 : 1;
    }

    private static int commandLists, commandProblems;

    // 纸面和选中光带会调换、拆分绘制命令。每个三角形必须恰好画一次，否则游戏里会缺块或重影。
    private static void CheckCommands()
    {
        var data = ImGui.GetDrawData();
        for (var n = 0; n < data.CmdListsCount; n++)
        {
            var list = new ImDrawListPtr(data.CmdLists[n]); commandLists++;
            var used = new int[list.IdxBuffer.Size];
            for (var c = 0; c < list.CmdBuffer.Size; c++)
            {
                var cmd = list.CmdBuffer[c];
                for (var i = cmd.IdxOffset; i < cmd.IdxOffset + cmd.ElemCount; i++) if (i < used.Length) used[i]++; else commandProblems++;
            }
            commandProblems += used.Count(x => x != 1);
        }
    }

    // 依次点击第一帧里每个控件的中心，记录每一帧每个控件的位置和返回值。
    private static List<string> Replay(ImGuiIOPtr io, string run)
    {
        on = true; off = false; pinned = true; radio = 0; combo = 1; combo2 = 0; slider = .62f; drag = 12.5f;
        for (var f = 0; f < 3; f++) Draw(io, new(1100, 700), false, () => Main(run));
        var centers = rects.ToArray(); var all = new List<string>();
        foreach (var center in centers) for (var step = 0; step < 4; step++)
        {
            log.Clear(); Draw(io, center, step == 1, () => Main(run)); if (step == 3) io.AddMouseButtonEvent(0, false);
            all.AddRange(log);
        }
        return all;
    }

    private static readonly List<string> log = []; private static readonly List<Vector2> rects = [];

    private static void Log(string name, bool result)
    {
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        rects.Add((min + max) * .5f);
        log.Add($"{name} {min}-{max} 返回={result} 悬停={ImGui.IsItemHovered()} 按住={ImGui.IsItemActive()}");
    }

    private static bool down;
    private static void Draw(ImGuiIOPtr io, Vector2 mouse, bool press, Action scene)
    {
        io.AddMousePosEvent(mouse.X, mouse.Y);
        if (press != down) { io.AddMouseButtonEvent(0, press); down = press; }
        rects.Clear(); ImGui.NewFrame(); scene(); ImGui.Render();
    }

    private static bool on = true, off, pinned = true;
    private static int radio, combo = 1, combo2;
    private static float slider = .62f, drag = 12.5f;

    // 下面全是普通 ImGui 代码，没有一行与皮肤有关，等同于别的插件。
    private static void Main(string run)
    {
        ImGui.SetNextWindowPos(new(30, 30)); ImGui.SetNextWindowSize(new(650, 511));
        ImGui.Begin("插件安装器##" + run, ref pinned);
        ImGui.SetNextItemWidth(300); Log("拖动", ImGui.DragFloat("##d", ref drag));
        ImGui.SameLine(); ImGui.SetNextItemWidth(150); Log("下拉", ImGui.Combo("##c", ref combo, ["名称", "最近更新", "下载量"], 3));
        ImGui.SameLine(); Log("按钮", ImGui.Button("扫描开发插件"));
        if (ImGui.BeginTabBar("tabs"))
        {
            foreach (var tab in new[] { "已安装", "全部插件", "更新日志" }) { var shown = ImGui.BeginTabItem(tab); Log("标签", shown); if (shown) ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
        ImGui.BeginChild("side", new(150, 370), true);
        foreach (var (item, i) in new[] { "全部", "界面", "战斗", "生活职业", "社交", "工具" }.Select((x, i) => (x, i))) Log("列表项", ImGui.Selectable(item, i == 1));
        ImGui.EndChild(); ImGui.SameLine();
        ImGui.BeginChild("main", new(0, 370), true);
        Plugin("示例插件 A", "1.4.2.0", "已启用", ImGuiColors.HealerGreen, "更新", null);
        Plugin("示例插件 B", "0.9.1.0", "有可用更新", ImGuiColors.DalamudOrange, "全部更新", null);
        Plugin("示例插件 C", "2.0.0.3", "加载失败", ImGuiColors.DalamudRed, "删除", new Vector4(.7f, .1f, .1f, 1));
        ImGui.ProgressBar(.62f, new(-1, 0), "正在下载 62%"); Log("进度条", false);
        ImGui.Spacing(); ImGui.ProgressBar(.25f, new Vector2(-1, 0)); ImGui.ProgressBar(.8f);
        Log("折叠标题", ImGui.CollapsingHeader("更多信息", ImGuiTreeNodeFlags.DefaultOpen));
        ImGui.TextDisabled("禁用状态的文字");
        ImGui.EndChild(); ImGui.End();

        ImGui.SetNextWindowPos(new(720, 30)); ImGui.SetNextWindowSize(new(430, 420));
        ImGui.Begin("卫月设置##" + run, ref pinned);
        Log("复选", ImGui.Checkbox("登录时显示欢迎信息", ref on)); Log("复选", ImGui.Checkbox("自动更新插件", ref off));
        Log("单选", ImGui.RadioButton("简体中文", ref radio, 0)); ImGui.SameLine(); Log("单选", ImGui.RadioButton("English", ref radio, 1));
        ImGui.SetNextItemWidth(240); Log("滑条", ImGui.SliderFloat("界面缩放", ref slider, 0, 1));
        ImGui.SetNextItemWidth(240); Log("下拉", ImGui.Combo("更新频道", ref combo2, ["正式版", "测试版"], 2));
        ImGui.Separator();
        if (ImGui.BeginTable("t", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
        {
            ImGui.TableSetupColumn("职业"); ImGui.TableSetupColumn("秒伤"); ImGui.TableSetupColumn("评价"); ImGui.TableHeadersRow();
            foreach (var (a, b, c) in new[] { ("骑士", "12,480", "99"), ("白魔法师", "9,105", "95"), ("武士", "18,922", "78") })
            { ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.Text(a); ImGui.TableNextColumn(); ImGui.Text(b); ImGui.TableNextColumn(); ImGui.Text(c); }
            ImGui.EndTable();
        }
        ImGui.Spacing(); Log("按钮", ImGui.Button("保存并关闭")); ImGui.SameLine(); ImGui.BeginDisabled(); Log("禁用按钮", ImGui.Button("恢复默认")); ImGui.EndDisabled();
        ImGui.SameLine(); Log("小按钮", ImGui.SmallButton("小按钮")); ImGui.SameLine(); Log("方按钮", ImGui.Button("+", new Vector2(26, 26)));
        ImGui.End();

        // 自带主题的窗口：底色不同，应当原样不动
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.05f, .07f, .1f, 1)); ImGui.PushStyleColor(ImGuiCol.Text, Vector4.One); ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.15f, .3f, .5f, 1));
        ImGui.SetNextWindowPos(new(720, 490)); ImGui.SetNextWindowSize(new(430, 120));
        ImGui.Begin("自带主题的插件##" + run); ImGui.Text("底色不是本皮肤，整窗保持原样"); Log("自带主题按钮", ImGui.Button("它自己的按钮")); ImGui.End();
        ImGui.PopStyleColor(3);
    }

    private static void Plugin(string name, string version, string state, Vector4 color, string action, Vector4? fill)
    {
        ImGui.Text(name); ImGui.SameLine(); ImGui.TextColored(ImGuiColors.DalamudGrey3, version); ImGui.SameLine(190); ImGui.TextColored(color, state); ImGui.SameLine(330);
        if (fill is { } f) ImGui.PushStyleColor(ImGuiCol.Button, f);
        Log("按钮", ImGui.Button(action));
        if (fill is not null) ImGui.PopStyleColor();
        ImGui.TextColored(ImGuiColors.DalamudGrey, "一行插件简介，说明它做什么。"); ImGui.Separator();
    }

    private static int number = 7, picked = 2; private static bool menu = true; private static float tall = .4f;

    // 上一个画面没覆盖到的情况：滚动、树、数字框、透明窗口、停靠、折叠、模态、嵌套菜单、提示、图标按钮。
    private static void Extra(string run)
    {
        var frame = ImGui.GetFrameCount();
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.DockingEnable;
        ImGui.SetNextWindowPos(new(30, 30)); ImGui.SetNextWindowSize(new(360, 330));
        ImGui.Begin("滚动与表格##" + run, ref menu, ImGuiWindowFlags.MenuBar);
        if (ImGui.BeginMenuBar()) { ImGui.MenuItem("文件"); ImGui.MenuItem("编辑"); ImGui.EndMenuBar(); }
        ImGui.SetNextItemWidth(150); ImGui.InputInt("数量", ref number, 1);
        ImGui.Button("##icon", new Vector2(28, 28)); var at = ImGui.GetItemRectMin(); ImGui.GetWindowDrawList().AddText(at + new Vector2(8, 6), ImGui.GetColorU32(ImGuiCol.Text), "图"); 
        ImGui.SameLine(); ImGui.ArrowButton("##arrow", ImGuiDir.Right); ImGui.SameLine(); ImGui.VSliderFloat("##v", new Vector2(24, 60), ref tall, 0, 1);
        if (ImGui.TreeNodeEx("树节点", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.Framed)) { ImGui.Text("子项"); ImGui.TreePop(); }
        if (ImGui.BeginTable("t", 2, ImGuiTableFlags.Borders))
        {
            for (var i = 0; i < 8; i++) { ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.Selectable("整行 " + i, i == picked, ImGuiSelectableFlags.SpanAllColumns); ImGui.TableNextColumn(); ImGui.Selectable("单格 " + i, i == 1); }
            ImGui.EndTable();
        }
        ImGui.End();

        ImGui.SetNextWindowPos(new(420, 30)); ImGui.SetNextWindowSize(new(300, 90)); ImGui.SetNextWindowBgAlpha(.4f);
        ImGui.Begin("四成透明##" + run); ImGui.Button("按钮"); ImGui.End();
        ImGui.SetNextWindowPos(new(420, 150)); ImGui.SetNextWindowSize(new(300, 90));
        ImGui.Begin("无背景##" + run, ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoTitleBar); ImGui.Button("无背景窗口保持原样"); ImGui.End();
        ImGui.SetNextWindowPos(new(420, 230)); ImGui.SetNextWindowSize(new(300, 90)); ImGui.SetNextWindowCollapsed(true);
        ImGui.Begin("折叠的窗口##" + run); ImGui.End();

        ImGui.SetNextWindowDockID(0x1234, ImGuiCond.Always); ImGui.Begin("停靠甲##" + run); ImGui.Button("停靠里的按钮"); ImGui.ProgressBar(.5f, new Vector2(-1, 0)); ImGui.End();
        ImGui.SetNextWindowDockID(0x1234, ImGuiCond.Always); ImGui.Begin("停靠乙##" + run); ImGui.End();
        ImGui.SetWindowPos("停靠甲##" + run, new Vector2(420, 300)); ImGui.SetWindowSize("停靠甲##" + run, new Vector2(300, 150));

        ImGui.SetNextWindowPos(new(760, 30)); ImGui.SetNextWindowSize(new(380, 200));
        ImGui.Begin("弹出层##" + run);
        ImGui.Text("右侧是菜单和模态窗口"); if (frame % 1 == 0 && !ImGui.IsPopupOpen("模态窗口")) ImGui.OpenPopup("模态窗口");
        ImGui.SetNextWindowPos(new(780, 260));
        if (ImGui.BeginPopupModal("模态窗口", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.Text("确定要删除这个插件吗？"); ImGui.Button("确定"); ImGui.SameLine(); ImGui.Button("取消");
            if (!ImGui.IsPopupOpen("菜单")) ImGui.OpenPopup("菜单");
            ImGui.SetNextWindowPos(new(800, 400));
            if (ImGui.BeginPopup("菜单")) { ImGui.MenuItem("复制"); ImGui.MenuItem("已勾选", true); ImGui.Separator(); ImGui.MenuItem("不可用", false); ImGui.EndPopup(); }
            ImGui.EndPopup();
        }
        ImGui.End();
        ImGui.SetNextWindowPos(new(40, 420)); ImGui.BeginTooltip(); ImGui.Text("这是一条提示"); ImGui.Text("第二行"); ImGui.EndTooltip();
    }
}
