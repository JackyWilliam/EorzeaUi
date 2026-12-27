using System.Numerics;
using System.Reflection;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration.Internal;
using Dalamud.Game.Player;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Internal.Windows.StyleEditor;
using Dalamud.Interface.Style;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Serilog;

namespace EorzeaUi.Windows;

// 样式编辑器：左边是样式列表，右边改颜色和尺寸，底部是保存和关闭。原版把所有样式操作做成一排只有图标的按钮，
// 每个颜色和尺寸都用英文变量名，换样式时没保存的修改直接丢掉。编辑的仍是卫月当前样式，保存也走原窗口。
internal sealed class StyleEditorView(StyleEditorWindow window, Nav side)
{
    // 卫月启动时总会把自带的三个样式放在最前面并还原，改了也留不住
    private const int BuiltIn = 3;

    private static readonly (string Title, (string Key, string Name)[] Items)[] ColorNames =
    [
        ("文字和底色", [("Text", "文字"), ("TextDisabled", "次要文字"), ("TextSelectedBg", "选中的文字底色"), ("WindowBg", "窗口底色"), ("ChildBg", "子区域底色"), ("PopupBg", "弹出菜单底色"), ("Border", "边框"), ("BorderShadow", "边框阴影")]),
        ("标题栏和菜单栏", [("TitleBg", "标题栏"), ("TitleBgActive", "标题栏，当前窗口"), ("TitleBgCollapsed", "标题栏，折叠时"), ("MenuBarBg", "菜单栏")]),
        ("按钮", [("Button", "按钮"), ("ButtonHovered", "按钮，指着时"), ("ButtonActive", "按钮，按下时")]),
        ("输入框和滑条", [("FrameBg", "输入框"), ("FrameBgHovered", "输入框，指着时"), ("FrameBgActive", "输入框，编辑时"), ("CheckMark", "勾选标记"), ("SliderGrab", "滑块"), ("SliderGrabActive", "滑块，拖动时")]),
        ("列表和标签页", [("Header", "选中的列表项"), ("HeaderHovered", "列表项，指着时"), ("HeaderActive", "列表项，按下时"), ("Tab", "标签页"), ("TabHovered", "标签页，指着时"), ("TabActive", "标签页，选中时"), ("TabUnfocused", "标签页，窗口不在前面"), ("TabUnfocusedActive", "选中的标签页，窗口不在前面")]),
        ("滚动条和分隔线", [("ScrollbarBg", "滚动条底色"), ("ScrollbarGrab", "滚动条"), ("ScrollbarGrabHovered", "滚动条，指着时"), ("ScrollbarGrabActive", "滚动条，拖动时"), ("Separator", "分隔线"), ("SeparatorHovered", "分隔线，指着时"), ("SeparatorActive", "分隔线，拖动时"), ("ResizeGrip", "窗口缩放角"), ("ResizeGripHovered", "缩放角，指着时"), ("ResizeGripActive", "缩放角，拖动时")]),
        ("表格和图表", [("TableHeaderBg", "表头"), ("TableBorderStrong", "表格外框"), ("TableBorderLight", "表格内线"), ("TableRowBg", "表格行"), ("TableRowBgAlt", "表格隔行"), ("PlotLines", "折线"), ("PlotLinesHovered", "折线，指着时"), ("PlotHistogram", "进度条和柱状图"), ("PlotHistogramHovered", "柱状图，指着时")]),
        ("拖放和切换窗口", [("DragDropTarget", "拖放目标"), ("DockingPreview", "停靠预览"), ("DockingEmptyBg", "空停靠区"), ("NavHighlight", "键盘选中框"), ("NavWindowingHighlight", "切换窗口时的高亮"), ("NavWindowingDimBg", "切换窗口时的遮罩"), ("ModalWindowDimBg", "对话框后面的遮罩")]),
        ("插件常用颜色", [("DalamudRed", "红"), ("DalamudOrange", "橙"), ("DalamudYellow", "黄"), ("DalamudViolet", "紫"), ("DalamudWhite", "白"), ("DalamudWhite2", "白 2"), ("DalamudGrey", "灰"), ("DalamudGrey2", "灰 2"), ("DalamudGrey3", "灰 3"), ("TankBlue", "防护职业"), ("HealerGreen", "治疗职业"), ("DPSRed", "进攻职业")]),
        ("提示信息", [("InfoForeground", "说明文字"), ("InfoBackground", "说明底色"), ("SuccessForeground", "成功文字"), ("SuccessBackground", "成功底色"), ("WarningForeground", "警告文字"), ("WarningBackground", "警告底色"), ("ErrorForeground", "错误文字"), ("ErrorBackground", "错误底色"), ("AttentionForeground", "注意文字"), ("AttentionBackground", "注意底色")]),
        ("评分颜色", [("ParsedGrey", "灰"), ("ParsedGreen", "绿"), ("ParsedBlue", "蓝"), ("ParsedPurple", "紫"), ("ParsedOrange", "橙"), ("ParsedPink", "粉"), ("ParsedGold", "金")]),
    ];
    private static readonly Dictionary<string, ImGuiCol> Slots = Enum.GetValues<ImGuiCol>().Where(slot => slot != ImGuiCol.Count).ToDictionary(slot => slot.ToString());
    private static readonly Dictionary<string, PropertyInfo> Shared = typeof(DalamudColors).GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(x => x.PropertyType == typeof(Vector4?)).ToDictionary(x => x.Name);
    // 卫月以后新增的颜色也要能改，没起中文名的放在最后，用原名
    private static readonly (string Title, (string Key, string Name)[] Items)[] ColorGroups = [.. ColorNames, .. Unnamed()];

    private static IEnumerable<(string, (string, string)[])> Unnamed()
    {
        var known = ColorNames.SelectMany(group => group.Items).Select(item => item.Key).ToHashSet();
        var rest = Slots.Keys.Concat(Shared.Keys).Where(key => !known.Contains(key)).Select(key => (key, key)).ToArray();
        if (rest.Length > 0) yield return (T("其他"), rest);
    }

    private StyleModel? editing, untouched; // 正在编辑的样式，和它没改过时的副本
    private bool dirty, copied;
    private Action? later, blocked;
    private string find = "", problem = "";
    private string? popup;

    public void Draw()
    {
        var config = Service<DalamudConfiguration>.Get(); var styles = config.SavedStyles!;
        if (window.currentSel < 0 || window.currentSel >= styles.Count) window.currentSel = 0;
        var model = styles[window.currentSel];
        if (editing != model)
        {
            // 早期保存的样式没有插件常用颜色，补上标准值才能编辑
            model.BuiltInColors ??= Compat.StandardColors();
            editing = model; untouched = Compat.Copy(model); dirty = copied = false;
        }
        var s = ImGuiHelpers.GlobalScale; var footer = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y * 3; var row = ImGui.GetFrameHeightWithSpacing();
        using (ImRaii.Group())
        {
            using (var nav = ImRaii.Child("##nav", new Vector2(Room(200) * s, -footer - row), true, ImGuiWindowFlags.AlwaysUseWindowPadding)) if (nav) List(config, styles);
            var half = new Vector2((Room(200) * s - ImGui.GetStyle().ItemSpacing.X) / 2, 0);
            if (ImGui.Button(T("复制一份"), half)) Leave(Duplicate);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("以选中的样式为底新建一份"));
            ImGui.SameLine();
            if (ImGui.Button(T("导入"), half)) Leave(() => Import(config));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("从剪贴板导入别人分享的样式"));
        }
        ImGui.SameLine();
        using (ImRaii.Group())
        {
            Heading(model);
            using var body = ImRaii.Child("##body", new Vector2(0, -footer));
            if (body) Body(config, model);
        }
        Footer(config, model);
        if (popup is not null) { ImGui.OpenPopup(popup); popup = null; }
        Dialogs(config, model);
        // 换样式会整套改掉正在使用的颜色和间距，等这一帧画完再做，免得一个窗口里前后两截用的不是同一套
        var run = later; later = null; run?.Invoke();
    }

    // 窗口关闭时原窗口会重新套用保存过的样式，但插件常用颜色和毛玻璃是直接改在样式对象上的，要先换回没改过的副本，
    // 否则没保存的修改会留在内存里，下次卫月存配置时被一起写进去。
    public void Closing() { Revert(); editing = null; problem = find = ""; }

    private void Revert()
    {
        var styles = Service<DalamudConfiguration>.Get().SavedStyles!; var at = editing is null ? -1 : styles.IndexOf(editing);
        if (dirty && at >= BuiltIn) styles[at] = untouched!;
        editing = null; dirty = false;
    }

    private void List(DalamudConfiguration config, List<StyleModel> styles)
    {
        for (var i = 0; i < styles.Count; i++)
        {
            if (i is 0 or BuiltIn) { if (i > 0) ImGuiHelpers.ScaledDummy(6); ImGui.TextColored(ImGuiColors.DalamudGrey, i == 0 ? T("自带") : T("我的")); }
            var index = i;
            if (side.Item($"{styles[i].Name}##{i}", i == window.currentSel, tail: styles[i].Name == config.ChosenStyle ? T("使用中") : null) && i != window.currentSel) Leave(() => Select(config, index));
        }
    }

    // 有改动没保存时先问一声，再换到别的样式
    private void Leave(Action then) { if (dirty) { blocked = then; popup = T("还没保存"); } else later = then; }

    private void Select(DalamudConfiguration config, int index)
    {
        window.currentSel = index; problem = ""; editing = null;
        config.SavedStyles![index].Apply(); window.Change();
    }

    private void Add(DalamudConfiguration config, StyleModel style, string name)
    {
        style.Name = Unique(config, name); config.SavedStyles!.Add(style);
        Select(config, config.SavedStyles.Count - 1); config.QueueSave();
    }

    // 保存或放弃修改都会换掉列表里的样式对象，所以真正执行时再取，不能提前拿着旧的那份
    private void Duplicate()
    {
        var config = Service<DalamudConfiguration>.Get(); var source = config.SavedStyles![window.currentSel];
        Add(config, Compat.Copy(source), F($"{source.Name} 副本"));
    }

    // 卫月按名称记住用的是哪个样式，重名就分不清了
    private static string Unique(DalamudConfiguration config, string name)
    {
        var result = name;
        for (var i = 2; config.SavedStyles!.Any(style => style.Name == result); i++) result = $"{name} {i}";
        return result;
    }

    private void Import(DalamudConfiguration config)
    {
        try
        {
            var style = StyleModel.Deserialize(ImGui.GetClipboardText().Trim()) ?? throw new FormatException(T("内容是空的"));
            Add(config, style, string.IsNullOrWhiteSpace(style.Name) ? T("导入的样式") : style.Name);
        }
        catch (Exception exception) { Log.Error(exception, "Could not import style"); problem = T("剪贴板里不是有效的样式"); }
    }

    private void Heading(StyleModel model)
    {
        string rename = T("重命名"), delete = T("删除"); var copy = copied ? T("已复制") : T("复制分享码");
        var gap = ImGui.GetStyle().ItemSpacing.X; var start = ImGui.GetCursorPosX(); var room = ImGui.GetContentRegionAvail().X; var own = window.currentSel >= BuiltIn;
        var buttons = new[] { rename, T("复制分享码"), delete }.Sum(text => ImGuiHelpers.GetButtonSize(text).X) + gap * 2;
        ImGui.AlignTextToFramePadding();
        var at = ImGui.GetCursorScreenPos(); ImGui.PushClipRect(at, at + new Vector2(room - buttons - gap, ImGui.GetFrameHeight()), true);
        ImGui.TextColored(ImGuiColors.DalamudOrange, model.Name); ImGui.PopClipRect();
        ImGui.SameLine(); ImGui.SetCursorPosX(start + room - buttons); // 在分组里 SameLine 的偏移会多算一次分组的位置
        using (ImRaii.Disabled(!own)) if (ImGui.Button(rename)) { window.renameText = model.Name; popup = T("重命名样式"); }
        ImGui.SameLine();
        if (ImGui.Button(copy + "###copy", new Vector2(ImGuiHelpers.GetButtonSize(T("复制分享码")).X, 0)))
        {
            // 自带样式用保存的那份；自己的样式连没保存的修改一起复制，所见即所得
            var style = own ? StyleModelV1.Get() : Compat.Copy(model); style.Name = model.Name;
            ImGui.SetClipboardText(style.Serialize()); copied = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("复制到剪贴板，别人点“导入”就能用")); else copied = false;
        ImGui.SameLine();
        using (ImRaii.Disabled(!own)) if (ImGui.Button(delete)) popup = T("删除样式");
    }

    private void Body(DalamudConfiguration config, StyleModel model)
    {
        using var tabs = ImRaii.TabBar("##tabs");
        if (!tabs) return;
        using (var tab = ImRaii.TabItem(T("颜色"))) if (tab) { Warn(); Sampled("##colors", () => Colors(model)); }
        using (var tab = ImRaii.TabItem(T("尺寸"))) if (tab) { Warn(); Sampled("##sizes", Sizes); }
        if (model is StyleModelV1 style) using (var tab = ImRaii.TabItem(T("毛玻璃"))) if (tab) { Warn(); using var area = ImRaii.Child("##blur", Vector2.Zero, true, ImGuiWindowFlags.AlwaysUseWindowPadding); if (area) using (Locked()) Blur(style); }
        using (var tab = ImRaii.TabItem(T("角色"))) if (tab) Characters(config);
    }

    private ImRaii.DisabledDisposable Locked() => ImRaii.Disabled(window.currentSel < BuiltIn);

    private void Warn()
    {
        if (window.currentSel < BuiltIn) { ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetStyle().WindowPadding.X); ImGui.TextColored(ImGuiColors.DalamudOrange, T("自带的样式不能改，点左下角“复制一份”后再改")); }
    }

    // 编辑区下面放一排常用控件，改完马上看得到效果
    private void Sampled(string id, Action draw)
    {
        var sample = ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y * 2;
        using (var area = ImRaii.Child(id, new Vector2(0, -sample - ImGui.GetStyle().ItemSpacing.Y), true, ImGuiWindowFlags.AlwaysUseWindowPadding)) if (area) draw();
        using var box = ImRaii.Child("##sample", new Vector2(0, sample), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (box) Sample();
    }

    private bool tick = true; private int choice; private float level = 60; private string typed = "";
    private void Sample()
    {
        var width = 130 * ImGuiHelpers.GlobalScale;
        ImGui.TextColored(ImGuiColors.DalamudGrey, T("效果示例"));
        ImGui.Button(T("按钮")); ImGui.SameLine();
        using (ImRaii.Disabled()) ImGui.Button(T("不可用"));
        ImGui.SameLine(); ImGui.Checkbox(T("勾选"), ref tick);
        ImGui.SameLine(); if (ImGui.RadioButton(T("甲"), choice == 0)) choice = 0;
        ImGui.SameLine(); if (ImGui.RadioButton(T("乙"), choice == 1)) choice = 1;
        ImGui.SameLine(); ImGui.TextDisabled(T("次要文字"));
        ImGui.SetNextItemWidth(width); ImGui.InputTextWithHint("##typed", T("输入框"), ref typed, 60);
        ImGui.SameLine(); ImGui.SetNextItemWidth(width); ImGui.Combo("##choice", ref choice, [T("选项甲"), T("选项乙")], 2);
        ImGui.SameLine(); ImGui.SetNextItemWidth(width); ImGui.SliderFloat("##level", ref level, 0, 100, "%.0f");
        ImGui.SameLine(); ImGui.ProgressBar(level / 100, new Vector2(-1, 0));
    }

    private void Changed() { dirty = true; window.Change(); }

    private void Colors(StyleModel model)
    {
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        // 自带样式虽然不能改，仍然可以搜索查看
        ImGui.InputTextWithHint("##find", T("搜索颜色"), ref find, 60, ImGuiInputTextFlags.AutoSelectAll);
        ImGui.SameLine(); Short.Note(T("点色块调颜色，指着名称看原名"), ImGuiColors.DalamudGrey, ImGui.GetContentRegionAvail().X);
        using var locked = Locked();
        var columns = Math.Max(1, (int)(ImGui.GetContentRegionAvail().X / (Room(215) * ImGuiHelpers.GlobalScale))); var any = false;
        foreach (var (title, items) in ColorGroups)
        {
            var found = items.Where(x => (Slots.ContainsKey(x.Key) || Shared.ContainsKey(x.Key)) && (T(x.Name).Contains(find.Trim(), StringComparison.OrdinalIgnoreCase) || x.Key.Contains(find.Trim(), StringComparison.OrdinalIgnoreCase) || T(title).Contains(find.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
            if (found.Count == 0) continue;
            any = true;
            Title(T(title));
            using var table = ImRaii.Table("##" + title, columns, ImGuiTableFlags.SizingStretchSame);
            if (table) foreach (var (key, name) in found) { ImGui.TableNextColumn(); Swatch(model, key, T(name)); }
        }
        if (!any) ImGui.TextColored(ImGuiColors.DalamudGrey, T("没有匹配的颜色"));
    }

    private void Swatch(StyleModel model, string key, string name)
    {
        var shared = Shared.GetValueOrDefault(key);
        Vector4 From(StyleModel style) => (Vector4?)shared!.GetValue(style.BuiltInColors) ?? (Vector4?)shared.GetValue(StyleModelV1.DalamudStandard.BuiltInColors) ?? Vector4.One;
        var now = shared is null ? ImGui.GetStyle().Colors[(int)Slots[key]] : From(model);
        var before = shared is not null ? From(untouched!) : untouched is StyleModelV1 style && style.Colors.TryGetValue(key, out var kept) ? kept : now;
        if (Pick(key, name, now, before) is { } value)
        {
            if (shared is null) ImGui.GetStyle().Colors[(int)Slots[key]] = value;
            else { shared.SetValue(model.BuiltInColors, value); model.BuiltInColors!.Apply(); }
        }
        ImGui.SameLine(0, 6 * ImGuiHelpers.GlobalScale); ImGui.AlignTextToFramePadding(); ImGui.Text(name);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(key);
    }

    // 色块和取色框。ImGui 自带的取色框里“现在”和“原来”两栏是英文，这里换成中文，点“改之前”可以单独恢复这一个颜色。
    private Vector4? Pick(string key, string name, Vector4 now, Vector4 before)
    {
        using var id = ImRaii.PushId(key);
        Vector4? changed = null; var side = new Vector2(ImGui.GetFrameHeight());
        if (ImGui.ColorButton("##color", now, ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.NoTooltip, side)) ImGui.OpenPopup("##pick");
        using var popup = ImRaii.Popup("##pick");
        if (!popup) return null;
        ImGui.TextColored(ImGuiColors.DalamudOrange, name); var value = now;
        ImGui.SetNextItemWidth(240 * ImGuiHelpers.GlobalScale);
        if (ImGui.ColorPicker4("##picker", ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.NoSidePreview | ImGuiColorEditFlags.NoSmallPreview | ImGuiColorEditFlags.NoLabel)) changed = value;
        ImGui.SameLine();
        using (ImRaii.Group())
        {
            var size = new Vector2(60, 40) * ImGuiHelpers.GlobalScale; const ImGuiColorEditFlags flags = ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.NoTooltip;
            ImGui.Text(T("现在")); ImGui.ColorButton("##now", now, flags, size);
            ImGui.Text(T("改之前")); if (ImGui.ColorButton("##before", before, flags, size) && before != now) changed = before;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("点一下恢复成这个颜色"));
        }
        if (changed is not null) Changed();
        return changed;
    }

    private static void Title(string text) { ImGuiHelpers.ScaledDummy(4); ImGui.TextColored(ImGuiColors.DalamudOrange, text); ImGui.Separator(); }

    // 名称占一列、控件占一列，对得齐。返回时光标停在控件的位置。
    private static void Label(string name, string key, string? note = null)
    {
        ImGui.AlignTextToFramePadding(); ImGui.Text(name);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(note is null ? key : $"{key}\n{note}");
        ImGui.SameLine(Room(170) * ImGuiHelpers.GlobalScale); ImGui.SetNextItemWidth(Math.Min(320 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
    }

    private void Sizes()
    {
        using var locked = Locked();
        var style = ImGui.GetStyle(); var changed = false;
        void One(string name, string key, ref float value, float max, float min = 0) { Label(name, key); changed |= ImGui.SliderFloat("##" + key, ref value, min, max, "%.0f"); }
        void Two(string name, string key, ref Vector2 value, float max, string format = "%.0f", string? note = null) { Label(name, key, note); changed |= ImGui.SliderFloat2("##" + key, ref value, 0, max, format); }
        // 边框只有画和不画两种，不需要滑条
        void Line(string name, string key, ref float value, bool first = false)
        {
            if (!first) ImGui.SameLine(0, style.ItemSpacing.X * 2);
            var on = value > 0; if (ImGui.Checkbox(name + "##" + key, ref on)) { value = on ? 1 : 0; changed = true; }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(key);
        }

        Title(T("间距（横向、纵向）"));
        Two(T("窗口内边距"), "WindowPadding", ref style.WindowPadding, 20); Two(T("控件内边距"), "FramePadding", ref style.FramePadding, 20); Two(T("表格内边距"), "CellPadding", ref style.CellPadding, 20);
        Two(T("控件之间"), "ItemSpacing", ref style.ItemSpacing, 20); Two(T("控件和它的文字之间"), "ItemInnerSpacing", ref style.ItemInnerSpacing, 20); One(T("缩进"), "IndentSpacing", ref style.IndentSpacing, 30);
        Title(T("圆角"));
        One(T("窗口"), "WindowRounding", ref style.WindowRounding, 12); One(T("子区域"), "ChildRounding", ref style.ChildRounding, 12); One(T("按钮和输入框"), "FrameRounding", ref style.FrameRounding, 12); One(T("弹出菜单"), "PopupRounding", ref style.PopupRounding, 12);
        One(T("标签页"), "TabRounding", ref style.TabRounding, 12); One(T("滑块"), "GrabRounding", ref style.GrabRounding, 12); One(T("滚动条"), "ScrollbarRounding", ref style.ScrollbarRounding, 12);
        Title(T("边框"));
        Line(T("窗口"), "WindowBorderSize", ref style.WindowBorderSize, true); Line(T("子区域"), "ChildBorderSize", ref style.ChildBorderSize); Line(T("弹出菜单"), "PopupBorderSize", ref style.PopupBorderSize); Line(T("按钮和输入框"), "FrameBorderSize", ref style.FrameBorderSize); Line(T("标签页"), "TabBorderSize", ref style.TabBorderSize);
        Title(T("滑块和滚动条"));
        One(T("滚动条宽度"), "ScrollbarSize", ref style.ScrollbarSize, 20, 1); One(T("滑块最小长度"), "GrabMinSize", ref style.GrabMinSize, 20, 1); One(T("对数滑条的零点宽度"), "LogSliderDeadzone", ref style.LogSliderDeadzone, 12);
        Title(T("对齐（0 靠左或靠上，1 靠右或靠下）"));
        Two(T("窗口标题"), "WindowTitleAlign", ref style.WindowTitleAlign, 1, "%.2f"); Two(T("按钮文字"), "ButtonTextAlign", ref style.ButtonTextAlign, 1, "%.2f", T("按钮比文字大时才看得出来")); Two(T("列表文字"), "SelectableTextAlign", ref style.SelectableTextAlign, 1, "%.2f", T("列表项比文字大时才看得出来"));
        Label(T("窗口折叠按钮"), "WindowMenuButtonPosition"); var place = (int)style.WindowMenuButtonPosition + 1;
        if (ImGui.Combo("##WindowMenuButtonPosition", ref place, [T("不显示"), T("在左边"), T("在右边")], 3)) { style.WindowMenuButtonPosition = (ImGuiDir)(place - 1); changed = true; }
        Title(T("屏幕和触控"));
        Two(T("屏幕边缘留空"), "DisplaySafeAreaPadding", ref style.DisplaySafeAreaPadding, 30, "%.0f", T("看不到屏幕边缘时才需要，比如没调好缩放的电视")); Two(T("触控范围放大"), "TouchExtraPadding", ref style.TouchExtraPadding, 10);
        if (changed) Changed();
    }

    private void Blur(StyleModelV1 style)
    {
        // 改的是样式对象，同时写到卫月正在使用的默认值，才能马上看到效果
        var strength = style.WindowBlurStrength * 100;
        Label(T("强度"), "WindowBlurStrength", T("0 是关闭")); if (ImGui.SliderFloat("##strength", ref strength, 0, 100, "%.0f%%")) { WindowSystem.DefaultBackgroundBlurStrength = style.WindowBlurStrength = strength / 100; Changed(); }
        var old = untouched as StyleModelV1 ?? style;
        if (Tone(T("叠加颜色"), "WindowBlurTint", style.WindowBlurTint, old.WindowBlurTint) is { } tint) WindowSystem.DefaultBackgroundBlurTint = style.WindowBlurTint = tint;
        if (Tone(T("叠加颜色，当前窗口"), "WindowBlurTintActive", style.WindowBlurTintActive, old.WindowBlurTintActive) is { } active) WindowSystem.DefaultBackgroundBlurTintActive = style.WindowBlurTintActive = active;
        if (Tone(T("统一明暗"), "WindowBlurLuminosity", style.WindowBlurLuminosity, old.WindowBlurLuminosity) is { } light) WindowSystem.DefaultBackgroundBlurLuminosity = style.WindowBlurLuminosity = light;
        ImGuiHelpers.ScaledDummy(6); ImGui.PushTextWrapPos(0);
        ImGui.TextColored(ImGuiColors.DalamudGrey, T("窗口后面的游戏画面会变模糊。有些插件的窗口不支持。\n“统一明暗”把背景的明暗拉向选定颜色，越不透明效果越强，背景反差太大看不清字时可以用。"));
        ImGui.PopTextWrapPos();
    }

    private Vector4? Tone(string name, string key, Vector4 now, Vector4 before) { Label(name, key); return Pick(key, name, now, before); }

    // 给每个角色指定样式，登录时自动换上。这里的修改马上生效，不用点保存。
    private static void Characters(DalamudConfiguration config)
    {
        Short.Wrapped(T("角色登录时自动换成指定的样式。这一页改完马上生效，不用保存。"), ImGuiColors.DalamudGrey);
        var player = Service<PlayerState>.Get();
        if (!player.IsLoaded) ImGui.TextColored(ImGuiColors.DalamudGrey, T("登录游戏后可以添加当前角色"));
        else using (ImRaii.Disabled(config.CharacterStyleAssignments.Any(x => x.ContentId == player.ContentId)))
            if (ImGui.Button(F($"添加当前角色：{player.CharacterName}"))) { config.CharacterStyleAssignments.Add(new(player.CharacterName, player.ContentId, player.HomeWorld.Value.Name.ExtractText())); config.QueueSave(); }
        using var area = ImRaii.Child("##characters", Vector2.Zero, true, ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!area) return;
        if (config.CharacterStyleAssignments.Count == 0) { ImGui.TextColored(ImGuiColors.DalamudGrey, T("还没有指定过角色")); return; }
        CharacterStyleAssignment? removed = null; string last = T("跟随上次选的样式"), remove = T("移除"); var gap = ImGui.GetStyle().ItemSpacing.X;
        foreach (var item in config.CharacterStyleAssignments)
        {
            using var id = ImRaii.PushId(item.ContentId.ToString());
            ImGui.AlignTextToFramePadding(); ImGui.Text(string.IsNullOrEmpty(item.DisplayName) ? item.ContentId.ToString() : $"{item.DisplayName}  {item.ServerName}");
            var side = ImGuiHelpers.GetButtonSize(remove).X + 240 * ImGuiHelpers.GlobalScale + gap;
            ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - side); ImGui.SetNextItemWidth(240 * ImGuiHelpers.GlobalScale);
            // 指定的样式被删掉后，卫月会退回上次选的那个
            var chosen = config.SavedStyles!.Any(x => x.Name == item.StyleName) ? item.StyleName : null;
            using (var combo = ImRaii.Combo("##style", chosen ?? last)) if (combo)
            {
                if (ImGui.Selectable(last, chosen is null)) { item.StyleName = null; config.QueueSave(); }
                foreach (var style in config.SavedStyles!) if (ImGui.Selectable(style.Name, style.Name == chosen)) { item.StyleName = style.Name; config.QueueSave(); }
            }
            ImGui.SameLine(); if (ImGui.Button(remove)) removed = item;
        }
        if (removed is not null) { config.CharacterStyleAssignments.Remove(removed); config.QueueSave(); }
    }

    private void Footer(DalamudConfiguration config, StyleModel model)
    {
        ImGui.Separator();
        if (ImGui.Button(T("保存"))) later = () => Save(config);
        ImGui.SameLine();
        if (ImGui.Button(T("保存并关闭"))) later = () => { Save(config); window.IsOpen = false; };
        ImGui.SameLine(); ImGui.AlignTextToFramePadding();
        string close = T("不保存，关闭"); var room = Short.Before(ImGuiHelpers.GetButtonSize(close).X);
        if (problem.Length > 0) Short.Note(problem, ImGuiColors.DalamudRed, room);
        else if (dirty) Short.Note(T("有改动还没保存"), ImGuiColors.DalamudOrange, room);
        else if (model.Name != config.ChosenStyle) Short.Note(T("保存后开始使用这个样式"), ImGuiColors.DalamudOrange, room);
        else
        {
            // 皮肤开着时用户看不到这里的效果，不说清楚会以为没改成
            var why = T("编辑时 FFUI 的皮肤会暂时关掉，关闭窗口后恢复"); var fit = Short.Fit(why, room); ImGui.TextColored(ImGuiColors.DalamudGrey, fit);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip((fit == why ? "" : why + "\n") + T("这里改的是卫月自己的样式，关掉 FFUI 的皮肤后才会用到"));
        }
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - ImGuiHelpers.GetButtonSize(close).X);
        if (ImGui.Button(close)) window.IsOpen = false;
    }

    private void Save(DalamudConfiguration config)
    {
        window.SaveStyle(); editing = null; dirty = false; problem = "";
        // 原窗口关闭时会按这个名称重新套用；一起改掉，保存后继续改再放弃，退回的就是刚保存的样子
        window.initialStyle = config.ChosenStyle = config.SavedStyles![window.currentSel].Name;
        // 选中自带样式时原窗口的保存什么都不写，换了样式却没存进配置，重启后又变回去
        config.QueueSave();
    }

    private void Dialogs(DalamudConfiguration config, StyleModel model)
    {
        using (var modal = Modal(T("还没保存"))) if (modal)
        {
            ImGui.Text(F($"“{model.Name}”改过还没保存。"));
            if (ImGui.Button(T("保存"))) Go(() => { window.SaveStyle(); editing = null; dirty = false; });
            ImGui.SameLine(); if (ImGui.Button(T("不保存"))) Go(Revert);
            ImGui.SameLine(); if (ImGui.Button(T("继续编辑"))) { blocked = null; ImGui.CloseCurrentPopup(); }
            void Go(Action first) { var then = blocked; blocked = null; later = () => { first(); then?.Invoke(); }; ImGui.CloseCurrentPopup(); }
        }
        using (var modal = Modal(T("删除样式"))) if (modal)
        {
            ImGui.Text(F($"删除“{model.Name}”？删掉后找不回来。"));
            if (ImGui.Button(T("删除"))) { later = () => Delete(config, model); ImGui.CloseCurrentPopup(); }
            ImGui.SameLine(); if (ImGui.Button(T("取消"))) ImGui.CloseCurrentPopup();
        }
        using (var modal = Modal(T("重命名样式"))) if (modal)
        {
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(280 * ImGuiHelpers.GlobalScale);
            var enter = ImGui.InputText("##name", ref window.renameText, 255, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
            var name = window.renameText.Trim(); var taken = config.SavedStyles!.Any(style => style != model && style.Name == name);
            if (taken) ImGui.TextColored(ImGuiColors.DalamudRed, T("已经有同名的样式"));
            using (ImRaii.Disabled(name.Length == 0 || taken)) if ((ImGui.Button(T("确定")) || enter) && name.Length > 0 && !taken) { Rename(config, model, name); ImGui.CloseCurrentPopup(); }
            ImGui.SameLine(); if (ImGui.Button(T("取消"))) ImGui.CloseCurrentPopup();
        }
    }

    private static ImRaii.PopupDisposable Modal(string title)
    {
        ImGui.SetNextWindowPos(ImGui.GetWindowPos() + ImGui.GetWindowSize() / 2, ImGuiCond.Appearing, new Vector2(.5f));
        return ImRaii.PopupModal(title, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings);
    }

    // 样式之间的引用全靠名称。原版改名时不更新这些引用，正在用的样式一改名，重启后就退回默认样式。
    private void Rename(DalamudConfiguration config, StyleModel model, string name)
    {
        var old = model.Name; model.Name = name; if (untouched is not null) untouched.Name = name;
        if (config.ChosenStyle == old) config.ChosenStyle = name;
        if (window.initialStyle == old) window.initialStyle = name;
        foreach (var item in config.CharacterStyleAssignments) if (item.StyleName == old) item.StyleName = name;
        config.QueueSave();
    }

    private void Delete(DalamudConfiguration config, StyleModel model)
    {
        var next = config.SavedStyles!.IndexOf(model) - 1; if (next < BuiltIn - 1) return;
        foreach (var item in config.CharacterStyleAssignments) if (item.StyleName == model.Name) item.StyleName = null;
        config.SavedStyles.Remove(model); dirty = false;
        var name = config.SavedStyles[next].Name;
        if (config.ChosenStyle == model.Name) config.ChosenStyle = name;
        if (window.initialStyle == model.Name) window.initialStyle = name;
        Select(config, next); config.QueueSave();
    }
}
