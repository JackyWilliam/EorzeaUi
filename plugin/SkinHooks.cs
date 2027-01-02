using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using EorzeaUi.Hosted;

namespace EorzeaUi;

// 由宿主提供的挂钩方式：游戏里用 Dalamud 的 IGameInteropProvider，离线预览直接用同一个 Reloaded.Hooks。
internal interface IHooker { T Hook<T>(nint address, T detour) where T : Delegate; }

// 拦截 ImGui 内部的控件函数：点击、焦点、布局仍由 ImGui 处理，只把原来的外观变透明再画上游戏贴图。
internal sealed unsafe class SkinHooks
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ButtonFn(byte* label, Vector2* size, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte InvisibleFn(byte* label, Vector2* size, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte CheckboxFn(byte* label, byte* value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte RadioFn(byte* label, byte active);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ProgressFn(float fraction, Vector2* size, byte* overlay);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ComboFn(byte* label, byte* preview, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FrameFn(Vector2 min, Vector2 max, uint color, byte border, float rounding);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ArrowFn(ImDrawList* draw, Vector2 pos, uint color, int direction, float scale);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CheckMarkFn(ImDrawList* draw, Vector2 pos, uint color, float size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte BeginFn(byte* name, byte* open, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EndFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte CloseFn(uint id, Vector2* pos);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte CollapseFn(uint id, Vector2* pos, void* node);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ScrollFn(Vector4* box, uint id, int axis, long* scroll, long visible, long total, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte TabBarFn(ImGuiTabBar* bar, Vector4* box, int flags, void* node);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate Vector2* TabSizeFn(Vector2* size, byte* label, byte close);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TabBackFn(ImDrawList* draw, Vector4* box, int flags, uint color);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TabLabelFn(ImDrawList* draw, Vector4* box, int flags, Vector2 padding, byte* label, uint tab, uint close, byte visible, byte* closed, byte* clipped);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte SliderFn(byte* label, int type, void* data, void* min, void* max, byte* format, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte TallSliderFn(byte* label, Vector2* size, int type, void* data, void* min, void* max, byte* format, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte SliderBehaviorFn(Vector4* box, uint id, int type, void* v, void* min, void* max, byte* format, int flags, Vector4* grab);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte SelectableFn(byte* label, byte selected, int flags, Vector2* size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte TreeFn(uint id, int flags, byte* label, byte* end);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SeparatorFn(int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte NumberFn(byte* label, int type, void* data, void* step, void* fast, byte* format, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte InputFn(byte* label, byte* hint, byte* text, int size, Vector2* box, int flags, void* callback, void* user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RenderFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void WriteFn(ImFont* font, ImDrawList* list, float size, Vector2* at, uint color, Vector4* clip, byte* begin, byte* end, float wrap, byte fine);

    // 有些控件由调用方在按钮之后自己画内容（卫月的图标按钮、圆形开关），画底图时还不知道后面是什么。
    // 先记下位置，整帧画完、提交之前再看后面写了什么。
    private enum Late { Text, Icon, Switch }
    private readonly record struct Pending(Late Kind, nint Draw, int Base, int Spare, int Start, Vector2 Min, Vector2 Max, uint Ink, nint Font, uint Id, char Icon);
    // 每个图标按钮上一帧写的是什么图标。知道了才能按游戏的样子画，所以按钮出现的第一帧先用普通样式。
    private readonly Dictionary<uint, char> icons = [];
    private readonly List<Pending> pending = [];
    private int pendingFrame;

    private readonly GameArt art;
    private readonly Action<Exception> fail;
    private readonly HashSet<uint> skinned = [];
    private readonly delegate* unmanaged[Cdecl]<byte*, int, int, void*, byte*, int> formatValue;
    private readonly ButtonFn? button; private readonly InvisibleFn? invisible; private readonly CheckboxFn? checkbox; private readonly RadioFn? radio; private readonly ProgressFn? progress;
    private readonly ComboFn? combo; private readonly FrameFn? frame; private readonly ArrowFn? arrow; private readonly CheckMarkFn? checkMark; private readonly BeginFn? begin; private readonly CloseFn? close;
    private readonly CollapseFn? collapse; private readonly ScrollFn? scroll; private readonly TabBarFn? tabBar; private readonly TabSizeFn? tabSize; private readonly TabBackFn? tabBack; private readonly TabLabelFn? tabLabel;
    private readonly SliderFn? slider; private readonly TallSliderFn? tallSlider; private readonly SliderBehaviorFn? sliderBehavior; private readonly SelectableFn? selectable; private readonly TreeFn? tree;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PushColorFn(int slot, Vector4* color);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TitleRectFn(Vector4* rect, ImGuiWindow* window);
    private readonly PushColorFn? pushColor; private readonly TitleRectFn? titleRect;
    private readonly SeparatorFn? separator; private readonly RenderFn? render; private readonly EndFn? end; private readonly NumberFn? number; private readonly InputFn? input;
    // 正在画的、插件自己配成深色的窗口和菜单，以及画它之前的颜色。里面可以再开菜单，所以是一摞。
    private readonly Stack<(uint Window, bool Paper, List<(int Slot, Vector4 Color)> Saved)> night = new();

    // 正在 ImGui 的哪个控件内部。同一个底层函数（画框、画箭头）被许多控件共用，要靠它区分。
    private bool inTitle, inHeader, inSlider, inNumber; private float valueRoom;

    public bool Enabled { get => art.Skinned; set => art.Skinned = value; }

    // 正在画托管的窗口时，按钮的底色另有意思，要先问它
    public IHostSkin? Host { get; set; }

    private IHostSkin? Hosting => Host is { Drawing: true } host ? host : null;
    public List<string> Missing { get; } = [];

    // 本皮肤样式的颜色快照。某个颜色与快照不同，说明插件自己指定了它：窗口底色不同就整窗不碰（比如 DACT 自带主题），
    // 单个控件颜色不同就尊重插件的选择。
    public Vector4[] Base { get; set; } = [];
    // 用户自己样式的颜色，画浅色文字的菜单时用
    public Vector4[] Plain { get; set; } = EorzeaStyle.Plain(null);
    // 停靠标签等处的颜色经过整数格式中转，会有极小误差，所以按 8 位颜色比较。
    private static bool Same(Vector4 a, Vector4 b) => ImGui.ColorConvertFloat4ToU32(a) == ImGui.ColorConvertFloat4ToU32(b);
    private bool Untouched(ImGuiCol slot) => Same(Color(slot), Base[(int)slot]);

    public SkinHooks(nint cimgui, IHooker hooker, GameArt art, Action<Exception> fail)
    {
        this.art = art; this.fail = fail; readable = new(art);
        // 找不到入口的控件保持原样，不影响其余控件。
        T? On<T>(string export, T detour, bool direct = false) where T : Delegate
        {
            var address = direct ? CimguiTargets.Direct(cimgui, export) : CimguiTargets.Resolve(cimgui, export);
            if (address != 0) return hooker.Hook(address, detour);
            Missing.Add(export); return null;
        }
        // 滑条的数值要挪到右侧由我们画，格式仍用 ImGui 自己的格式化函数，小数位才会一致。
        formatValue = NativeLibrary.TryGetExport(cimgui, "igDataTypeFormatString", out var format) ? (delegate* unmanaged[Cdecl]<byte*, int, int, void*, byte*, int>)format : null;
        button = On<ButtonFn>("igButtonEx", OnButton);
        invisible = On<InvisibleFn>("igInvisibleButton", OnInvisible);
        checkbox = On<CheckboxFn>("igCheckbox", OnCheckbox);
        radio = On<RadioFn>("igRadioButton_Bool", OnRadio);
        progress = On<ProgressFn>("igProgressBar", OnProgress);
        combo = On<ComboFn>("igBeginCombo", OnCombo);
        frame = On<FrameFn>("igRenderFrame", OnFrame);
        arrow = On<ArrowFn>("igRenderArrow", OnArrow);
        checkMark = On<CheckMarkFn>("igRenderCheckMark", OnCheckMark);
        begin = On<BeginFn>("igBegin", OnBegin);
        close = On<CloseFn>("igCloseButton", OnClose);
        collapse = On<CollapseFn>("igCollapseButton", OnCollapse);
        scroll = On<ScrollFn>("igScrollbarEx", OnScroll);
        tabBar = On<TabBarFn>("igBeginTabBarEx", OnTabBar);
        tabSize = On<TabSizeFn>("igTabItemCalcSize", OnTabSize);
        tabBack = On<TabBackFn>("igTabItemBackground", OnTabBack);
        tabLabel = On<TabLabelFn>("igTabItemLabelAndCloseButton", OnTabLabel);
        selectable = On<SelectableFn>("igSelectable_Bool", OnSelectable);
        tree = On<TreeFn>("igTreeNodeBehavior", OnTree);
        slider = On<SliderFn>("igSliderScalar", OnSlider);
        tallSlider = On<TallSliderFn>("igVSliderScalar", OnTallSlider);
        sliderBehavior = On<SliderBehaviorFn>("igSliderBehavior", OnSliderBehavior);
        separator = On<SeparatorFn>("igSeparatorEx", OnSeparator);
        number = On<NumberFn>("igInputScalar", OnNumber);
        input = On<InputFn>("igInputTextEx", OnInput);
        render = On<RenderFn>("igRender", OnRender);
        write = On<WriteFn>("ImFont_RenderText", OnWrite);
        end = On<EndFn>("igEnd", OnEnd);
        pushColor = On<PushColorFn>("igPushStyleColor_Vec4", OnPushColor, true);
        titleRect = On<TitleRectFn>("ImGuiWindow_TitleBarRect", OnTitleRect, true);
    }

    // 直接改样式再还原，不用 Push/Pop：Begin 会记录样式栈深度，跨 Begin 压栈会让插件的栈检查对不上。
    private readonly ref struct Hidden : IDisposable
    {
        private readonly ReadOnlySpan<ImGuiCol> slots; private readonly Vector4[] saved;
        public Hidden(ReadOnlySpan<ImGuiCol> slots)
        {
            this.slots = slots; saved = new Vector4[slots.Length];
            var colors = ImGui.GetStyle().Colors;
            for (var i = 0; i < slots.Length; i++) { saved[i] = colors[(int)slots[i]]; colors[(int)slots[i]] = Vector4.Zero; }
        }
        public void Dispose()
        {
            var colors = ImGui.GetStyle().Colors;
            for (var i = 0; i < slots.Length; i++) colors[(int)slots[i]] = saved[i];
        }
    }

    private static ImGuiWindowPtr Current => ImGui.GetCurrentContext().CurrentWindow;
    private static ref ImGuiContext Context => ref *ImGui.GetCurrentContext().Handle;
    private static Vector4 Color(ImGuiCol slot) => ImGui.GetStyle().Colors[(int)slot];
    private static bool Off => (Context.CurrentItemFlags & ImGuiItemFlags.Disabled) != 0;
    // 写在按钮、标签这类底上的字，游戏八套主题都用白色
    private Vector4 OnDark(Vector4 ink) => Same(ink, Base[(int)ImGuiCol.Text]) ? Vector4.One : ink;

    private bool Active
    {
        get
        {
            if (!Enabled) return false;
            var window = Current;
            return !window.IsNull && !window.SkipItems && skinned.Contains(new ImGuiWindowPtr(window.RootWindow).ID);
        }
    }

    // 标题栏按钮和滚动条在 Begin 途中绘制，窗口第一次出现时还没登记。
    private bool Skinning => Enabled && (inTitle || Active);

    // 异常一旦穿过原生代码会让游戏直接崩溃，所以绘制出错时关掉皮肤、记下原因，控件照常可用。
    private void Safe(Action draw)
    {
        try { draw(); }
        catch (Exception exception) { Enabled = false; fail(exception); }
    }

    private static string Caption(byte* label)
    {
        if (label == null) return "";
        var length = 0;
        while (label[length] != 0 && !(label[length] == '#' && label[length + 1] == '#')) length++;
        return Encoding.UTF8.GetString(label, length);
    }

    private static Vector2 Whole(Vector2 at) => new(MathF.Round(at.X), MathF.Round(at.Y));

    // 深色控件上的白字，带一点阴影，与游戏的浮雕文字接近。
    private static void WhiteText(ImDrawListPtr draw, Vector2 at, Vector4 ink, string text)
    {
        draw.AddText(at + new Vector2(0, 1), ImGui.GetColorU32(new Vector4(.12f, .08f, .04f, .55f)), text);
        draw.AddText(at, ImGui.GetColorU32(ink), text);
    }

    private void Later(Pending item)
    {
        if (pendingFrame != ImGui.GetFrameCount()) { pending.Clear(); pendingFrame = ImGui.GetFrameCount(); }
        pending.Add(item);
    }

    private byte OnButton(byte* label, Vector2* size, int flags)
    {
        if (InNotice && Color(ImGuiCol.Button).W == 0 && Caption(label) is { Length: 1 } sign) return NoticeButton(label, size, flags, sign[0]);
        // 完全透明的按钮是插件当文字或热区用的，保持原样。
        if (Active && Hosting?.Row(Color(ImGuiCol.Button), Color(ImGuiCol.ButtonHovered)) is { } chosen) return RowButton(label, size, flags, chosen);
        if (!Active || Color(ImGuiCol.Button).W == 0) return button!(label, size, flags);
        var fill = Color(ImGuiCol.Button); var ink = Color(ImGuiCol.Text);
        byte pressed;
        using (new Hidden([ImGuiCol.Text, ImGuiCol.Button, ImGuiCol.ButtonHovered, ImGuiCol.ButtonActive, ImGuiCol.Border])) pressed = button!(label, size, flags);
        if (!ImGui.IsItemVisible()) return pressed;
        var caption = Caption(label);
        Safe(() =>
        {
            var draw = ImGui.GetWindowDrawList(); var min = ImGui.GetItemRectMin(); var max = ImGui.GetItemRectMax();
            bool held = ImGui.IsItemActive(), hovered = ImGui.IsItemHovered(), off = Off;
            var s = GameArt.Scale; float width = max.X - min.X, height = max.Y - min.Y;
            // 找不到渲染入口就没法把后写的深色字改白，只能给浅色凹槽，保证看得清。
            if (caption.Length == 0 && render is null) { art.Field(draw, min, max, hovered, held, off); return; }
            Vector4? meaning = Same(fill, Base[(int)ImGuiCol.Button]) ? null : Hosting is { } host ? host.Meaning(fill) : fill;
            var small = width <= 48 * s && height <= 34 * s;
            Hosting?.Dark(min, max, width < height * 1.3f, meaning is { } tone && tone.Y > tone.X * 1.15f);
            // 字由插件另外画上去的按钮，上一帧已经认出跟在后面的是图标还是字。装得下两个字的画成圆，会把字切掉
            var worded = caption.Length == 0 && width > height * 1.5f && icons.TryGetValue(Context.LastItemData.ID, out var first) && !Symbol(first);
            if (small && caption.Length <= 1 && !worded) { SmallButton(draw, caption, min, max, held, hovered, off, meaning, ink); return; }
            art.Button(draw, min, max, held, hovered, off, meaning);
            if (caption.Length == 0) { Later(new(Late.Text, (nint)draw.Handle, 0, 0, draw.VtxBuffer.Size, min, max, ImGui.ColorConvertFloat4ToU32(ink) & 0xFFFFFF, 0, 0, '\0')); return; }
            var text = ImGui.CalcTextSize(caption);
            var at = min + (max - min - text) * .5f;
            at = Whole(new(Math.Max(at.X, min.X + 2), at.Y + (held ? 1 : 0)));
            // 按钮面比占位矮，但文字允许用满整个占位，字号大的插件才不会被切掉。
            draw.PushClipRect(min, max, true);
            WhiteText(draw, at, OnDark(ink), caption);
            draw.PopClipRect();
        });
        return pressed;
    }

    // 托管窗口的侧栏，每一行是一个铺满的按钮，字由它自己接着写。底用边栏那套金色，不画成深色按钮。
    private byte RowButton(byte* label, Vector2* size, int flags, bool chosen)
    {
        byte pressed;
        using (new Hidden([ImGuiCol.Button, ImGuiCol.ButtonHovered, ImGuiCol.ButtonActive, ImGuiCol.Border]))
        {
            pressed = button!(label, size, flags);
        }
        if (!ImGui.IsItemVisible()) return pressed;
        Safe(() =>
        {
            var hovered = ImGui.IsItemHovered();
            var amount = Lit(Context.LastItemData.ID, hovered);
            art.NavRow(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), chosen, hovered && ImGui.IsItemActive() ? 1.25f : amount);
        });
        return pressed;
    }

    // 图标字体里的字都在这一段
    private static bool Symbol(char c) => c is >= '\ue000' and <= '\uf8ff';

    // 小方按钮：游戏里是圆形图标或加减方块，不是压短的胶囊。
    private void SmallButton(ImDrawListPtr draw, string caption, Vector2 min, Vector2 max, bool held, bool hovered, bool off, Vector4? meaning, Vector4 ink)
    {
        var icon = caption.Length == 1 ? caption[0] : '\0'; var id = Context.LastItemData.ID;
        if (meaning is null && icon is '+' or '-') { art.Stepper(draw, icon == '+', min, max, held, hovered, off); return; }
        if (meaning is null) icon = icon switch { 'x' or 'X' or '×' => '\uf00d', '?' => '\uf128', _ => icon };
        var shown = icon == '\0' ? icons.GetValueOrDefault(id) : icon;
        if (Symbol(shown))
        {
            // 插件常用绿色底表示开、红色底表示危险或关。游戏里开着是金环，警告只把图标染红。
            var lit = meaning is { } on && on.Y > on.X * 1.15f && on.Y > on.Z;
            Vector4? tone = meaning is { } color && !lit ? color.X > color.Y * 1.3f ? new(.95f, .45f, .38f, 1) : Vector4.Lerp(color with { W = 1 }, Vector4.One, .45f) : null;
            art.Icon(draw, shown, min, max, held, hovered, off, lit, tone);
        }
        else art.Blank(draw, min, max, held, hovered, off, meaning);
        if (icon == '\0') Later(new(Late.Icon, (nint)draw.Handle, 0, 0, draw.VtxBuffer.Size, min, max, ImGui.ColorConvertFloat4ToU32(ink) & 0xFFFFFF, (nint)ImGui.GetFont().Handle, id, Symbol(shown) ? shown : '\0'));
        else if (!Symbol(icon)) WhiteText(draw, Whole((min + max - ImGui.CalcTextSize(caption)) * .5f + new Vector2(0, held ? 1 : 0)), OnDark(ink), caption);
    }

    // 卫月的圆形开关是一个看不见的按钮加两笔手画的图形，换成 DACT 的开关。
    private byte OnInvisible(byte* label, Vector2* size, int flags)
    {
        var pressed = invisible!(label, size, flags);
        var height = ImGui.GetFrameHeight();
        if (!Active || Math.Abs(size->Y - height) > .5f || Math.Abs(size->X - height * 1.55f) > .5f || !ImGui.IsItemVisible() || render is null) return pressed;
        Safe(() =>
        {
            var draw = ImGui.GetWindowDrawList(); Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax(); var from = draw.VtxBuffer.Size;
            // 这时还不知道是开是关：两种都画好，提交前按圆点位置隐藏掉不对的那一种。
            var hovered = ImGui.IsItemHovered();
            art.Switch(draw, (min + max) * .5f, false, hovered);
            var spare = draw.VtxBuffer.Size;
            art.Switch(draw, (min + max) * .5f, true, hovered);
            Later(new(Late.Switch, (nint)draw.Handle, from, spare, draw.VtxBuffer.Size, min, max, 0, 0, 0, '\0'));
        });
        return pressed;
    }

    // 一帧画完、提交之前，处理调用方后画的内容。只改顶点的颜色和位置，不动绘制命令，表格合并各列也不受影响。
    private void OnRender()
    {
        Tighten(); titled = null;
        if (Enabled && pendingFrame == ImGui.GetFrameCount()) Safe(() => { foreach (var item in pending) Finish(item); });
        pending.Clear();
        if (Enabled && !unreadable)
        {
            // 这一步要读其他插件画的东西，遇到不合常规的画法可能出错。那就只停掉换深浅，不连累整套皮肤。
            try { readable.Apply(Skins()); }
            catch (Exception exception) { unreadable = true; Warn?.Invoke(exception); }
        }
        readable.Clear();
        // 插件画菜单画到一半出错时，结束那一步可能没走到
        while (night.Count > 0) Dawn();
        render!();
        Guard();
    }

    private readonly Readable readable; private readonly WriteFn? write; private bool unreadable;
    public Action<Exception>? Warn { get; set; }

    // 所有文字最后都走到这里，只记下写了哪一段顶点
    private void OnWrite(ImFont* font, ImDrawList* list, float size, Vector2* at, uint color, Vector4* clip, byte* begin, byte* end, float wrap, byte fine)
    {
        if (loose && TitleIcon(list, color, begin, end)) return;
        var start = list->VtxBuffer.Size; write!(font, list, size, at, color, clip, begin, end, wrap, fine);
        if (Enabled && !unreadable) readable.Note(new(list), start);
    }

    private List<ImGuiWindowPtr> Skins()
    {
        ref var windows = ref ImGui.GetCurrentContext().Windows; var found = new List<ImGuiWindowPtr>();
        for (var i = 0; i < windows.Size; i++) { var window = windows[i]; if (window.Active && !window.Hidden && skinned.Contains(window.ID) && window.Handle == window.RootWindow) found.Add(window); }
        return found;
    }

    // 最后一道保险：卫月把每条命令的数量原样交给显卡，一旦算错，轻则卡死重则闪退。越界的命令宁可不画。
    private void Guard()
    {
        var data = ImGui.GetDrawData(); var bad = 0;
        for (var n = 0; n < data.CmdListsCount; n++)
        {
            ImDrawListPtr list = data.CmdLists[n];
            foreach (ref var command in new Span<ImDrawCmd>(list.CmdBuffer.Data, list.CmdBuffer.Size))
                if ((ulong)command.IdxOffset + command.ElemCount > (ulong)list.IdxBuffer.Size) { command.ElemCount = 0; bad++; }
        }
        if (bad > 0 && !guarded) { guarded = true; fail(new InvalidOperationException(F($"有 {bad} 条绘制命令越界，已跳过"))); }
    }
    private bool guarded;

    private static readonly Dictionary<(nint Font, float U, float V), char> glyphs = [];

    private static char GlyphAt(nint handle, Vector2 uv)
    {
        var font = new ImFontPtr((ImFont*)handle);
        // 字体图集重建后同一位置可能换成别的字，所以缓存用之前要核对。
        if (glyphs.TryGetValue((handle, uv.X, uv.Y), out var known) && font.FindGlyphNoFallback(known) is var check && check != null && check->U0 == uv.X && check->V0 == uv.Y) return known;
        for (var i = 0; i < font.Glyphs.Size; i++)
        {
            ref var glyph = ref ((ImFontGlyph*)font.Glyphs.Data)[i];
            if (glyph.U0 == uv.X && glyph.V0 == uv.Y) return glyphs[(handle, uv.X, uv.Y)] = (char)glyph.Codepoint;
        }
        return '\0';
    }

    private void Finish(Pending item)
    {
        var vertices = new Span<ImDrawVert>(new ImDrawListPtr((ImDrawList*)item.Draw).VtxBuffer.Data, new ImDrawListPtr((ImDrawList*)item.Draw).VtxBuffer.Size);
        // 按钮里的内容紧跟在按钮后面写，看前几百个顶点就够，不必扫完整个列表。
        var end = Math.Min(vertices.Length, item.Start + 600);
        bool Inside(ref ImDrawVert vertex) => vertex.Pos.X >= item.Min.X - 1 && vertex.Pos.X <= item.Max.X + 1 && vertex.Pos.Y >= item.Min.Y - 1 && vertex.Pos.Y <= item.Max.Y + 1;
        static void Hide(Span<ImDrawVert> part) { foreach (ref var vertex in part) vertex.Col &= 0xFFFFFF; }
        if (item.Kind == Late.Switch)
        {
            // 开关后面紧跟底色和圆点两种颜色；圆点在右半边就是开。禁用的开关圆点是灰的，所以按“与底色不同”来认。
            float sum = 0; int count = 0, stop = item.Start; var back = item.Start < end ? vertices[item.Start].Col & 0xFFFFFF : 0; var dim = false;
            while (stop < end && Inside(ref vertices[stop]))
            {
                var color = vertices[stop].Col & 0xFFFFFF;
                if (color != back) { sum += vertices[stop].Pos.X; count++; dim = color != 0xFFFFFF; }
                stop++;
            }
            if (count == 0) { Hide(vertices[item.Base..item.Start]); return; }
            var on = sum / count > (item.Min.X + item.Max.X) * .5f;
            Hide(vertices[item.Start..stop]);
            Hide(on ? vertices[item.Base..item.Spare] : vertices[item.Spare..item.Start]);
            if (dim) foreach (ref var vertex in vertices[item.Base..item.Start]) vertex.Col = vertex.Col & 0xFFFFFF | (vertex.Col >> 25) << 24;
            return;
        }
        if (item.Kind == Late.Icon)
        {
            // 不能只按颜色找：插件可能给图标单独指定了颜色。看贴图坐标是不是这个图标字体里的字。
            for (var i = item.Start; i + 3 < end && Inside(ref vertices[i]) && Inside(ref vertices[i + 2]); i += 4)
            {
                var icon = GlyphAt(item.Font, vertices[i].Uv);
                if (icon == '\0') continue;
                icons[item.Id] = icon;
                // 图标已经由我们按游戏样式画过，调用方写的这一份藏起来。
                if (item.Icon != '\0') { Hide(vertices.Slice(i, 4)); return; }
                break;
            }
        }
        // 写在深色按钮里的正文色文字改成白字。图片和插件自选颜色的内容不动。
        for (var i = item.Start; i < end; i++) if ((vertices[i].Col & 0xFFFFFF) == item.Ink && Inside(ref vertices[i])) vertices[i].Col |= 0xFFFFFF;
    }

    // 复选框、单选框共用：贴图 16 见方，文字从 20 开始，与游戏一致。占位和点击范围不变。
    private void DrawMark(string name, byte* label, bool on)
    {
        var caption = Caption(label);
        Safe(() =>
        {
            var draw = ImGui.GetWindowDrawList(); var min = ImGui.GetItemRectMin(); var side = ImGui.GetFrameHeight(); var s = GameArt.Scale;
            var center = new Vector2(caption.Length == 0 ? min.X + side * .5f : min.X + 9 * s, min.Y + side * .5f);
            art.Mark(draw, name, center, on, ImGui.IsItemHovered(), Off);
            if (caption.Length > 0) draw.AddText(Whole(new(min.X + 21 * s, min.Y + ImGui.GetStyle().FramePadding.Y)), ImGui.GetColorU32(ImGuiCol.Text), caption);
        });
    }

    private byte OnCheckbox(byte* label, byte* value)
    {
        if (!Active) return checkbox!(label, value);
        byte changed;
        using (new Hidden([ImGuiCol.FrameBg, ImGuiCol.FrameBgHovered, ImGuiCol.FrameBgActive, ImGuiCol.CheckMark, ImGuiCol.Border, ImGuiCol.Text])) changed = checkbox!(label, value);
        if (ImGui.IsItemVisible()) DrawMark("CheckBoxA", label, *value != 0);
        return changed;
    }

    private byte OnRadio(byte* label, byte active)
    {
        if (!Active) return radio!(label, active);
        byte pressed;
        using (new Hidden([ImGuiCol.FrameBg, ImGuiCol.FrameBgHovered, ImGuiCol.FrameBgActive, ImGuiCol.CheckMark, ImGuiCol.Border, ImGuiCol.Text])) pressed = radio!(label, active);
        if (ImGui.IsItemVisible()) DrawMark("RadioButtonA", label, active != 0);
        return pressed;
    }

    private void OnProgress(float fraction, Vector2* size, byte* overlay)
    {
        if (!Active) { progress!(fraction, size, overlay); return; }
        // 绑定库把省略的尺寸翻译成了无限宽，原生画法靠裁剪看不出来，拉伸贴图会出错；按 ImGui 的本意改成撑满整行。
        var fixedSize = *size;
        if (Math.Abs(fixedSize.X) > 1e6f) fixedSize.X = -1;
        using (new Hidden([ImGuiCol.FrameBg, ImGuiCol.PlotHistogram, ImGuiCol.Border, ImGuiCol.Text])) progress!(fraction, &fixedSize, overlay);
        if (!ImGui.IsItemVisible()) return;
        var text = overlay == null ? $"{fraction * 100 + .01f:0}%" : Marshal.PtrToStringUTF8((nint)overlay)!;
        Safe(() =>
        {
            var draw = ImGui.GetWindowDrawList(); var min = ImGui.GetItemRectMin(); var max = ImGui.GetItemRectMax();
            // 游戏的施法条高 13；占位不变，只把条画在中间。
            var inset = Math.Max(0, MathF.Floor((max.Y - min.Y - 13 * GameArt.Scale) * .5f));
            art.Gauge(draw, min + new Vector2(0, inset), max - new Vector2(0, inset), fraction);
            if (text.Length > 0) Outlined(draw, Whole(min + (max - min - ImGui.CalcTextSize(text)) * .5f), text);
        });
    }

    private static void Outlined(ImDrawListPtr draw, Vector2 at, string text)
    {
        var edge = ImGui.GetColorU32(new Vector4(.16f, .09f, .03f, .9f));
        foreach (var offset in (Vector2[])[new(-1, 0), new(1, 0), new(0, -1), new(0, 1)]) draw.AddText(at + offset, edge, text);
        draw.AddText(at, ImGui.GetColorU32(Vector4.One), text);
    }

    private byte OnCombo(byte* label, byte* preview, int flags)
    {
        const int noArrow = (int)ImGuiComboFlags.NoArrowButton, noPreview = (int)ImGuiComboFlags.NoPreview;
        if (!Active || (flags & noPreview) != 0) return combo!(label, preview, flags);
        // 展开后当前窗口会变成弹出层，所以先记下所在窗口和位置，画完底再让 ImGui 处理交互和弹出层。
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(ImGui.CalcItemWidth(), ImGui.GetFrameHeight());
        var draw = ImGui.GetWindowDrawList(); var s = GameArt.Scale; var ink = OnDark(Color(ImGuiCol.Text)); var arrowed = (flags & noArrow) == 0;
        Safe(() =>
        {
            var open = ImGuiP.IsPopupOpen(ImGuiP.ImHashStr("##ComboPopup", ImGui.GetID(Marshal.PtrToStringUTF8((nint)label)!)), ImGuiPopupFlags.None);
            art.DropDown(draw, min, max, arrowed, open, ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max), Off);
            if (preview == null) return;
            // 游戏里箭头在左、文字从 20 开始；原来的文字位置会压住箭头，所以由这里画。
            draw.PushClipRect(min, max - new Vector2(8 * s, 0), true);
            WhiteText(draw, Whole(min + new Vector2((arrowed ? 21 : 14) * s, ImGui.GetStyle().FramePadding.Y)), ink, Caption(preview));
            draw.PopClipRect();
        });
        using (new Hidden([ImGuiCol.FrameBg, ImGuiCol.FrameBgHovered, ImGuiCol.Border])) return combo!(label, null, flags | noArrow);
    }

    // 列表项的底色在文字之前就画好了，直接补画会盖住文字，所以把贴图插到这一项的绘制内容前面。
    private byte OnSelectable(byte* label, byte selected, int flags, Vector2* size)
    {
        // 深色菜单不算换过皮肤的窗口，但高亮条仍用游戏的
        var dark = Enabled && night.Count > 0 && night.Peek().Paper && !Current.SkipItems && Same(Color(ImGuiCol.HeaderHovered), Plain[(int)ImGuiCol.HeaderHovered]);
        // 横跨表格各列的选中行画在表格的背景通道里，不能这样插入，保持平涂的金色。
        if (!dark && (!Active || !Untouched(ImGuiCol.Header)) || (flags & (int)ImGuiSelectableFlags.SpanAllColumns) != 0) return selectable!(label, selected, flags, size);
        var draw = ImGui.GetWindowDrawList();
        int start = draw.IdxBuffer.Size, corner = draw.VtxBuffer.Size;
        byte pressed;
        using (new Hidden([ImGuiCol.Header, ImGuiCol.HeaderHovered, ImGuiCol.HeaderActive])) pressed = selectable!(label, selected, flags, size);
        var hovered = ImGui.IsItemHovered(); var amount = Lit(Context.LastItemData.ID, hovered);
        if (selected == 0 && amount <= 0 || !ImGui.IsItemVisible()) return pressed;
        Safe(() =>
        {
            Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
            void Row() { if (!dark) art.NavRow(draw, min, max, selected != 0, hovered && ImGui.IsItemActive() ? 1.25f : amount); else if (hovered || selected != 0) art.NightRow(draw, min, max); }
            // 和我们自己的边栏一样，指着时文字往右推一点。菜单和表格里的文字要上下对齐，不推；只占半行的也不推，免得碰到旁边的东西。
            var slide = !dark && ImGui.GetCurrentContext().CurrentTable.IsNull && (Current.Flags & (ImGuiWindowFlags.Popup | ImGuiWindowFlags.ChildMenu | ImGuiWindowFlags.Tooltip)) == 0 && max.X - min.X > (Current.WorkRect.Max.X - Current.WorkRect.Min.X) * .8f;
            if (slide) for (var i = corner; i < draw.VtxBuffer.Size; i++) { var point = draw.VtxBuffer[i]; point.Pos.X += 4 * GameArt.Scale * amount; draw.VtxBuffer[i] = point; }
            Under(draw, start, Row);
        });
        return pressed;
    }

    // 把 paint 画的东西垫到从 start 起的那些内容下面。
    // 游戏字体的字分在好几张贴图上，一行字可能占好几条命令，每条都要留着自己的贴图，所以整段搬，不能只当成一条。
    private static void Under(ImDrawListPtr draw, int start, Action paint)
    {
        var length = draw.IdxBuffer.Size - start;
        if (length == 0) { paint(); return; }
        draw.AddDrawCmd(); var own = draw.CmdBuffer.Size - 1;
        paint();
        // 第一条命令要拆成“更早的内容”和“这一项”两条，多占一格；最后再留一条空的给后面的内容用
        draw.AddDrawCmd(); draw.AddDrawCmd();
        var all = new Span<ImDrawCmd>(draw.CmdBuffer.Data, draw.CmdBuffer.Size);
        // 内容从哪条命令开始要按数量往回数，不能用画之前记下的命令序号：当前命令是空的、贴图又和更早一条相同时，
        // ImGui 会删掉空命令、接着写进更早那条，记下的序号就错位了，减出来是负数，显卡会收到几十亿个索引。
        var first = own; var earlier = -length; while (earlier < 0 && first > 0) earlier += (int)all[--first].ElemCount;
        if (earlier < 0) return;
        var item = all[first..own].ToArray(); var under = all[own..^2].ToArray();
        item[0].ElemCount -= (uint)earlier; all[first].ElemCount = (uint)earlier;
        under.CopyTo(all[(first + 1)..]); item.CopyTo(all[(first + 1 + under.Length)..]);
        // 表格合并各列时会按命令先后重新计算索引位置，所以索引本身也要跟着换先后，不能只改命令里的偏移。
        var indices = new Span<ushort>(draw.IdxBuffer.Data, draw.IdxBuffer.Size)[start..]; var letters = indices[..length].ToArray();
        indices[length..].CopyTo(indices); letters.CopyTo(indices[^length..]);
        var offset = all[first].IdxOffset;
        for (var i = first; i < all.Length; i++) { all[i].IdxOffset = offset; offset += all[i].ElemCount; }
    }

    // 每一行亮起的程度，移开后很快淡掉。直接跳变在快速划过时会闪。快慢和我们自己的边栏（Nav）相同。
    private readonly Dictionary<uint, float> lit = [];

    private float Lit(uint id, bool hovered)
    {
        var amount = Math.Clamp(lit.GetValueOrDefault(id) + ImGui.GetIO().DeltaTime / (hovered ? .06f : -.12f), 0, 1);
        // 窗口突然关掉时，正亮着的几行不会再来报到，攒多了就清掉
        if (lit.Count > 256) lit.Clear();
        if (amount > 0) lit[id] = amount; else lit.Remove(id);
        return amount;
    }

    // 不带底的树节点就是列表里的一行，和列表行用同一种底色。箭头用的是贴图，画完再往前插会打乱顺序，所以先画底再画内容，亮度用上一帧的。
    private void TreeRow(uint id, int flags)
    {
        var selected = (flags & (int)ImGuiTreeNodeFlags.Selected) != 0; var amount = lit.GetValueOrDefault(id);
        if (!selected && amount <= 0) return;
        // 位置和高度的算法与 ImGui 的 TreeNodeBehavior 相同
        var line = Current.DC; var style = ImGui.GetStyle(); var font = ImGui.GetFontSize();
        var pad = (flags & (int)ImGuiTreeNodeFlags.FramePadding) != 0 ? style.FramePadding.Y : Math.Min(line.CurrLineTextBaseOffset, style.FramePadding.Y);
        var high = Math.Max(Math.Min(line.CurrLineSize.Y, font + style.FramePadding.Y * 2), font + pad * 2);
        var min = new Vector2((flags & (int)ImGuiTreeNodeFlags.SpanFullWidth) != 0 ? Current.WorkRect.Min.X : line.CursorPos.X, line.CursorPos.Y);
        Safe(() => art.NavRow(ImGui.GetWindowDrawList(), min, new(Current.WorkRect.Max.X, min.Y + high), selected, amount));
    }

    // 折叠标题和带底的树节点：游戏里是深色长条配圆形箭头，文字用白色。
    private byte OnTree(uint id, int flags, byte* label, byte* end)
    {
        if (!Active || !Untouched(ImGuiCol.Header)) return tree!(id, flags, label, end);
        var colors = ImGui.GetStyle().Colors; var saved = colors[(int)ImGuiCol.Text];
        // 箭头与文字的间隔是内边距的两三倍。本皮肤的内边距较宽，会把文字推得很远，游戏里箭头和文字是挨着的。
        ref var padding = ref ImGui.GetStyle().Handle->FramePadding; var wide = padding; padding.X = Math.Min(padding.X, 4 * GameArt.Scale);
        inHeader = (flags & (int)ImGuiTreeNodeFlags.Framed) != 0;
        if (inHeader) colors[(int)ImGuiCol.Text] = OnDark(saved);
        try
        {
            if (inHeader) return tree!(id, flags, label, end);
            TreeRow(id, flags); byte open;
            using (new Hidden([ImGuiCol.Header, ImGuiCol.HeaderHovered, ImGuiCol.HeaderActive])) open = tree!(id, flags, label, end);
            Lit(id, ImGui.IsItemHovered()); return open;
        }
        finally { inHeader = false; ImGui.GetStyle().Colors[(int)ImGuiCol.Text] = saved; ImGui.GetStyle().Handle->FramePadding = wide; }
    }

    private void OnFrame(Vector2 min, Vector2 max, uint color, byte border, float rounding)
    {
        if (!Active || (color >> 24) == 0) { frame!(min, max, color, border, rounding); return; }
        bool Is(ImGuiCol slot) => color == ImGui.GetColorU32(slot);
        // 滑条整体由 OnSliderBehavior 画，那时才知道旋钮在哪。
        if (inSlider) return;
        if (Hosting?.Input(color) == true)
        {
            var typing = Context.ActiveId != 0 && Context.ActiveId == Context.LastItemData.ID;
            Safe(() => art.Field(ImGui.GetWindowDrawList(), min, max, false, typing, Off));
            return;
        }
        // 插件指定了自己的底色，按它的来。
        if (!Untouched(ImGuiCol.FrameBg) && !Untouched(ImGuiCol.Button)) { frame!(min, max, color, border, rounding); return; }
        var focused = Context.ActiveId != 0 && Context.ActiveId == Context.LastItemData.ID;
        if (Is(ImGuiCol.FrameBg) || Is(ImGuiCol.FrameBgHovered) || Is(ImGuiCol.FrameBgActive)) Safe(() => art.Field(ImGui.GetWindowDrawList(), min, max, !Is(ImGuiCol.FrameBg), focused, Off));
        else if (Is(ImGuiCol.Button) || Is(ImGuiCol.ButtonHovered) || Is(ImGuiCol.ButtonActive))
        {
            var half = new Vector2(Math.Min(max.Y - min.Y, 24 * GameArt.Scale) * .5f); var center = (min + max) * .5f;
            if (max.X - min.X > 48 * GameArt.Scale) half.X = (max.X - min.X) * .5f;
            Safe(() => art.Plate(ImGui.GetWindowDrawList(), center - half, center + half, Is(ImGuiCol.ButtonActive), !Is(ImGuiCol.Button), Off, null));
        }
        else if (Untouched(ImGuiCol.Header) && (Is(ImGuiCol.Header) || Is(ImGuiCol.HeaderHovered) || Is(ImGuiCol.HeaderActive)))
        {
            if (inHeader) Safe(() => art.Header(ImGui.GetWindowDrawList(), min, max, !Is(ImGuiCol.Header)));
            else Safe(() => art.Row(ImGui.GetWindowDrawList(), min, max, Is(ImGuiCol.Header), !Is(ImGuiCol.Header)));
        }
        else frame!(min, max, color, border, rounding);
    }

    private void OnArrow(ImDrawList* list, Vector2 pos, uint color, int direction, float scale)
    {
        if (!Skinning || (color >> 24) == 0) { arrow!(list, pos, color, direction, scale); return; }
        var font = ImGui.GetFontSize(); var s = GameArt.Scale;
        Safe(() =>
        {
            // 与原函数的中心算法相同
            var center = pos + new Vector2(font * .5f, font * .5f * scale);
            // 标题栏的收起箭头和旁边的按钮同一套；它的点击区在这之前刚登记好，指着和按下从那里看
            if (inTitle)
            {
                var id = Context.LastItemData.ID; var half = GameArt.TitleHalf((char)FontAwesomeIcon.ChevronDown); center = Whole(center) - new Vector2(0, .5f * s);
                art.Icon(new(list), (char)((ImGuiDir)direction == ImGuiDir.Down ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight), center - half, center + half, Context.ActiveId == id, Context.HoveredId == id, false, false, null);
                return;
            }
            // 箭头按钮的底是深色的，深浅由它外面的颜色判断不出来，看最后一个控件是不是箭头按钮的方形。
            var item = Context.LastItemData.Rect; var onButton = !inTitle && !inHeader && Math.Abs(item.Max.X - item.Min.X - (item.Max.Y - item.Min.Y)) < 1 && Vector2.Distance((item.Min + item.Max) * .5f, center) < font * .4f;
            art.Arrow(new(list), Whole(center), (ImGuiDir)direction, inHeader ? GameArt.ArrowKind.Circle : onButton ? GameArt.ArrowKind.Light : GameArt.ArrowKind.Dark, s * (scale < .8f ? .85f : 1));
        });
    }

    private void OnCheckMark(ImDrawList* list, Vector2 pos, uint color, float size)
    {
        // 复选框内部也会调用，那时颜色已被藏掉，走原函数等于不画。
        if (!Active || (color >> 24) == 0) { checkMark!(list, pos, color, size); return; }
        Safe(() => art.Check(new(list), Whole(pos + new Vector2(size * .5f))));
    }

    private void OnSeparator(int flags)
    {
        if (!Active || (flags & (int)ImGuiSeparatorFlags.Horizontal) == 0 || !Untouched(ImGuiCol.Separator)) { separator!(flags); return; }
        using (new Hidden([ImGuiCol.Separator])) separator!(flags);
        var rect = Context.LastItemData.Rect;
        if (ImGui.IsItemVisible()) Safe(() => art.Line(ImGui.GetWindowDrawList(), rect.Min.X, rect.Max.X, rect.Min.Y - 1));
    }

    // 按 WCAG 的算法比较两种颜色的明暗，1 是完全分不清，21 是黑配白。
    private static float Contrast(Vector4 a, Vector4 b)
    {
        static float Light(Vector4 c) => .2126f * MathF.Pow(c.X, 2.2f) + .7152f * MathF.Pow(c.Y, 2.2f) + .0722f * MathF.Pow(c.Z, 2.2f) + .05f;
        float x = Light(a), y = Light(b); return MathF.Max(x, y) / MathF.Min(x, y);
    }

    // 插件做了深色窗口、配了浅色文字，却没指定菜单、下拉框的底色，因为它们本来就是深色的（DACT 悬浮窗的右键菜单就是这样）。
    // 浅色主题把那些底色换成浅的，浅色字就看不清了。反过来，只指定了深色底、文字沿用默认颜色的窗口，深色字也看不清。
    // 这两种窗口，凡是插件没指定的颜色都用回用户自己的样式。换回去也不会更清楚的就不换，比如深色主题上本来就是浅色字。
    private bool Unreadable(ImGuiCol back)
    {
        var ink = Color(ImGuiCol.Text); var fill = Color(back);
        if (end is null || ink.W < .1f) return false;
        bool Helps(float now, float then) => now < 2.2f && then > now;
        return Helps(Contrast(ink, Base[(int)back]), Contrast(ink, Plain[(int)back]))
            || Untouched(ImGuiCol.Text) && fill.W > .3f && Helps(Contrast(ink, fill), Contrast(Plain[(int)ImGuiCol.Text], fill));
    }

    private byte OnNight(byte* name, byte* open, int flags, bool popup)
    {
        // 菜单没指定底色时，用游戏深色主题的菜单底。子菜单打开时底色已经换过，所以两种都算没指定。
        var back = Color(ImGuiCol.PopupBg);
        var paper = popup && (Same(back, Base[(int)ImGuiCol.PopupBg]) || night.Count > 0 && Same(back, Plain[(int)ImGuiCol.PopupBg]));
        var colors = ImGui.GetStyle().Colors; var saved = new List<(int, Vector4)>();
        for (var i = 0; i < Base.Length; i++) if (Same(colors[i], Base[i])) { saved.Add((i, colors[i])); colors[i] = Plain[i]; }
        ref var next = ref Context.NextWindowData;
        var alpha = (next.Flags & ImGuiNextWindowDataFlags.HasBgAlpha) != 0 ? next.BgAlphaVal : 1;
        byte result;
        if (!paper) result = begin!(name, open, flags);
        else
        {
            next.Flags &= ~ImGuiNextWindowDataFlags.HasBgAlpha;
            using (new Hidden([ImGuiCol.PopupBg, ImGuiCol.Border])) result = begin!(name, open, flags);
        }
        var window = Current; night.Push((window.ID, paper, saved)); skinned.Remove(window.ID);
        if (paper && window.BeginCount <= 1 && alpha > 0) Safe(() => Behind(window, () => art.Sheet(new(window.DrawList), GameArt.Paper.Dark, window.Pos, window.Pos + window.Size, alpha)));
        return result;
    }

    private void OnEnd()
    {
        if (titled != null && Current.Handle == titled) { Tighten(); titled = null; }
        var mine = night.Count > 0 && Current.ID == night.Peek().Window;
        if (InNotice) { Safe(FinishNotice); notice = 0; }
        end!();
        if (mine) Dawn();
        // 指着标题栏按钮时会先弹出提示，再接着画左边的按钮
        if (titled != null && !loose && Current.Handle == titled) Loosen();
    }

    // 正在画的那条卫月通知。通知按深色底设计，文字、进度和按钮的颜色都写死在卫月里，换成纸面后要逐样换掉。
    private uint notice;
    private bool InNotice => notice != 0 && !Current.IsNull && Current.ID == notice;

    private void OnPushColor(int slot, Vector4* color)
    {
        // 安装器把弹窗底色调得更不透明一点再用，意思没变，仍按没指定过来画，弹窗才会换上纸面
        if (slot == (int)ImGuiCol.PopupBg && Enabled && Hosting is not null && color->W > .9f && Same(*color with { W = 1 }, Base[slot] with { W = 1 }))
        {
            var usual = Base[slot];
            pushColor!(slot, &usual);
            return;
        }
        if (slot != (int)ImGuiCol.Text || !Enabled || !InNotice) { pushColor!(slot, color); return; }
        var ink = *color;
        // 只换白和浅灰，插件自己加进通知里的彩色字不动。标题和正文是 0.9 以上，时间和来源是 0.8，换完仍分深浅。
        if (Math.Min(ink.X, Math.Min(ink.Y, ink.Z)) > .75f && Math.Abs(ink.X - ink.Z) < .02f) ink = (ink.X > .85f ? Base[(int)ImGuiCol.Text] : art.Theme.Palette.Muted) with { W = ink.W };
        pushColor!(slot, &ink);
    }

    // 通知右上角的关闭和收起：换成游戏窗口的叉和箭头。原来是图标字体，鼠标不在通知上时整个透明。
    private byte NoticeButton(byte* label, Vector2* size, int flags, char sign)
    {
        byte pressed;
        using (new Hidden([ImGuiCol.Text, ImGuiCol.ButtonHovered, ImGuiCol.ButtonActive, ImGuiCol.Border])) pressed = button!(label, size, flags);
        if (ImGui.IsItemVisible()) Safe(() =>
        {
            var draw = ImGui.GetWindowDrawList(); var s = GameArt.Scale; var center = Whole((ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * .5f);
            bool held = ImGui.IsItemActive(), hovered = ImGui.IsItemHovered();
            // 圆形按钮用的白色光晕是给深色底配的，在纸面上看不出来，这里用选中项的金色
            if (hovered) draw.AddCircleFilled(center, 14 * s, ImGui.GetColorU32(new Vector4(.95f, .75f, .36f, held ? .85f : .6f)), 32);
            if (sign == (char)FontAwesomeIcon.Times) art.Close(draw, center, 23 * s, held, hovered);
            else art.Arrow(draw, center, sign == (char)FontAwesomeIcon.ChevronUp ? ImGuiDir.Up : ImGuiDir.Down, GameArt.ArrowKind.Dark, s);
        });
        return pressed;
    }

    // 通知的进度底色、倒计时和焦点框是直接画的方块，没有控件可接管，只能在通知画完时把那几块找出来改掉。
    private void FinishNotice()
    {
        var window = Current; var draw = new ImDrawListPtr(window.DrawList); var s = GameArt.Scale; Vector2 min = window.Pos, max = window.Pos + window.Size;
        var all = new Span<ImDrawVert>(draw.VtxBuffer.Data, draw.VtxBuffer.Size); var plain = ImGui.GetIO().Fonts.TexUvWhitePixel;
        bool Flat(in ImDrawVert v) => Vector2.DistanceSquared(v.Uv, plain) < 1e-8f;
        // 倒计时条总是最后画的那一块，贴着底边
        var bar = all.Length >= 4 && Flat(all[^4]) && Flat(all[^2]) && Math.Abs(all[^2].Pos.Y - max.Y) < 1 && all[^4].Pos.Y > max.Y - 6 * s ? all[^4..] : default;
        var span = bar.IsEmpty ? default : new Vector2(bar[0].Pos.X - min.X, bar[2].Pos.X - min.X) / (max.X - min.X);
        foreach (ref var vertex in bar) vertex.Col = 0;
        // 有倒计时条就不需要右上角的圆饼了；指着通知时那里是按钮，不能动
        var corner = bar.IsEmpty || ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) ? 0 : ImGui.GetTextLineHeight() + ImGui.GetStyle().WindowPadding.Y * 2;
        var done = 1f;
        for (var i = 0; i < all.Length; i++)
        {
            ref var vertex = ref all[i]; uint tint = vertex.Col & 0xFFFFFF, alpha = vertex.Col >> 24;
            if (tint == 0x666666) vertex.Col = 0;
            if (!Flat(vertex) || alpha == 0) continue;
            if (vertex.Pos.X > max.X - corner && vertex.Pos.Y < min.Y + corner && tint != 0xFFFFFF) vertex.Col = 0;
            // 进度原来是一到两块 5% 到 10% 的白底，纸面上看不见；记下它到哪里，改用游戏的读条画。铺满说明没有进度或已经完成。
            // 按钮的光晕也是很淡的白，所以还要求它从顶边（卫月把第二块的起点写在屏幕最上面）一直铺到底边。
            if (tint != 0xFFFFFF || alpha > 26 || i + 3 >= all.Length) continue;
            var part = all.Slice(i, 4); if (part[0].Pos.Y > min.Y + 1 || Math.Abs(part[2].Pos.Y - max.Y) > 1) continue;
            done = Math.Clamp((part[2].Pos.X - min.X) / (max.X - min.X), 0, 1);
            foreach (ref var point in part) point.Col = 0;
            i += 3;
        }
        float left = min.X + 14 * s, right = max.X - 14 * s;
        draw.PushClipRect(min, max, false);
        if (done < .999f)
        {
            // 通知弹出时，卫月会让进度从 0 涨到当前值，没有进度的也一样。等淡入完再画读条，免得每条通知都闪一下。
            if (ImGui.GetStyle().Alpha > .999f) art.Gauge(draw, new(left, max.Y - 11 * s), new(right, max.Y - 4 * s), done);
        }
        // 倒计时几乎每条通知都有，只用细线，免得像在报警；有读条时让给读条，两条叠在一起分不清
        else if (span.Y > span.X) art.Line(draw, left + (right - left) * span.X, left + (right - left) * Math.Min(1, span.Y), max.Y - 5 * s);
        draw.PopClipRect();
    }

    // 对话框原来弹在整个屏幕的正中，离安装器可能很远。这是 ImGui 替没指定位置的对话框填的，改成放到安装器中间。
    private static void Middle(Vector2 center)
    {
        ref var next = ref Context.NextWindowData;
        var chosen = (next.Flags & ImGuiNextWindowDataFlags.HasPos) != 0 && Vector2.DistanceSquared(next.PosVal, ImGui.GetMainViewport().GetCenter()) > 1;
        if (!chosen) ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new(.5f, .5f));
    }

    private void Dawn() { var colors = ImGui.GetStyle().Colors; foreach (var (slot, color) in night.Pop().Saved) colors[slot] = color; }

    // 玩家是不是正在操作这个窗口。点在列表、侧栏这类子窗口里时，焦点记在子窗口身上，只看一层会认不出来，铜框就没了。
    internal static bool Operating(ImGuiWindowPtr window)
    {
        var focused = Context.NavWindow;
        return focused != null && Outermost(focused) == Outermost(window.Handle);
    }

    // 子窗口往上找窗口，菜单和对话框往上找打开它的窗口。两种会互相套着，要一直找到不再变为止。
    private static ImGuiWindow* Outermost(ImGuiWindow* window)
    {
        ImGuiWindow* last = null;
        while (window != last)
        {
            last = window;
            window = window->RootWindow->RootWindowPopupTree;
        }

        return window;
    }

    private byte OnBegin(byte* name, byte* open, int flags)
    {
        Tighten();
        if (!Enabled) return begin!(name, open, flags);
        var kind = (ImGuiWindowFlags)flags;
        // 弹出层、提示和模态窗口都用 PopupBg；嵌套菜单同时带有子窗口标记，要先按弹出层算。
        var popup = (kind & (ImGuiWindowFlags.Popup | ImGuiWindowFlags.Tooltip)) != 0;
        if (Hosting is { } host && (kind & ImGuiWindowFlags.Modal) != 0) Middle(host.Center);
        if (!popup && (kind & ImGuiWindowFlags.ChildWindow) != 0) return OnChild(name, open, flags);
        if (Unreadable(popup ? ImGuiCol.PopupBg : ImGuiCol.WindowBg)) return OnNight(name, open, flags, popup);
        // 卫月的通知把窗口底色乘了一层透明度，按颜色认不出来，所以看名字。
        var note = pushColor is not null && end is not null && MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name).StartsWith("##NotifyMainWindow"u8);
        var ours = note || (kind & ImGuiWindowFlags.NoBackground) == 0 && Untouched(popup ? ImGuiCol.PopupBg : ImGuiCol.WindowBg);
        // 插件用 SetNextWindowBgAlpha 指定的透明度会套在隐藏后的底色上，变成一层黑底；取出来改用在纸面上。
        ref var next = ref Context.NextWindowData;
        var alpha = (next.Flags & ImGuiNextWindowDataFlags.HasBgAlpha) != 0 ? next.BgAlphaVal : 1;
        // 停靠在一起的窗口由外层统一画底，边框贴图没有位置，保留平涂底色，只换里面的控件。
        var title = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
        var existing = ours ? ImGuiP.FindWindowByName(title) : default;
        var paper = ours && alpha > 0 && (existing.IsNull || !existing.DockIsActive);
        var sheet = !popup || (kind & ImGuiWindowFlags.Modal) != 0 ? GameArt.Paper.Window : (kind & ImGuiWindowFlags.Tooltip) != 0 ? GameArt.Paper.Tip
            : title.StartsWith("##Combo_"u8) ? GameArt.Paper.List : GameArt.Paper.Menu;
        byte result;
        if (!paper) result = begin!(name, open, flags);
        else
        {
            next.Flags &= ~ImGuiNextWindowDataFlags.HasBgAlpha;
            inTitle = true; closable = open != null;
            try { using (new Hidden([ImGuiCol.WindowBg, ImGuiCol.PopupBg, ImGuiCol.TitleBg, ImGuiCol.TitleBgActive, ImGuiCol.TitleBgCollapsed, ImGuiCol.Border])) result = begin!(name, open, flags); }
            finally { inTitle = false; }
        }
        var window = Current;
        if (window.BeginCount > 1) return result;
        if (!ours) { skinned.Remove(window.ID); return result; }
        skinned.Add(window.ID);
        if (note) notice = window.ID;
        if (!paper) return result;
        // 和游戏一样，正在操作的窗口有黄铜边。使用说明和通知是一闪而过的弹出界面，用户要极简，不加；快捷搜索自己画底，不走这里。
        if (sheet == GameArt.Paper.Window && !popup && !note && !title.EndsWith("###EorzeaUiGuide"u8) && Operating(window))
        {
            sheet = GameArt.Paper.Focused;
        }

        var bar = !popup && (kind & ImGuiWindowFlags.NoTitleBar) == 0 && !window.Collapsed;
        Safe(() => Behind(window, () =>
        {
            Vector2 min = window.Pos, max = window.Pos + window.Size;
            art.Sheet(new(window.DrawList), sheet, min, max, alpha);
            if (bar) art.Line(new(window.DrawList), min.X + 6 * GameArt.Scale, max.X - 6 * GameArt.Scale, min.Y + ImGui.GetFrameHeight() - 3 * GameArt.Scale);
        }));
        return result;
    }

    // 带边框的子窗口换成游戏窗口里的内嵌面板；没有边框的只是排版用，不画东西。
    private byte OnChild(byte* name, byte* open, int flags)
    {
        if (!Active || ImGui.GetStyle().ChildBorderSize <= 0 || (flags & (int)ImGuiWindowFlags.NoBackground) != 0 || !Untouched(ImGuiCol.Border)) return begin!(name, open, flags);
        // 多行输入框和列表框也是子窗口，ImGui 把它们的底色换成了输入框的颜色，据此认出来。
        var field = Same(Color(ImGuiCol.ChildBg), Base[(int)ImGuiCol.FrameBg]);
        if (!field && !Untouched(ImGuiCol.ChildBg)) return begin!(name, open, flags);
        byte result;
        // ImGui 为了少一次绘制，会把子窗口的滚动条画到父窗口上。底纹画在子窗口里，后画，就把滑块盖住了；先记下来，铺完底纹再画。
        var outer = thumbs; var own = thumbs = [];
        try { using (new Hidden([ImGuiCol.Border, ImGuiCol.ChildBg])) result = begin!(name, open, flags); }
        finally { thumbs = outer; }
        var window = Current;
        if (window.BeginCount <= 1 && !window.SkipItems) Safe(() => Behind(window, () =>
        {
            if (field) art.Field(new(window.DrawList), window.Pos, window.Pos + window.Size, false, Context.ActiveIdWindow == window.Handle, Off);
            else art.Sheet(new(window.DrawList), GameArt.Paper.Panel, window.Pos, window.Pos + window.Size, 1);
            foreach (var thumb in own) thumb();
        }));
        return result;
    }

    // 窗口的标题、关闭按钮和滚动条在 Begin 里已经画好，纸面必须垫在它们下面。
    // 画完后把纸面移到最前。只调换命令不够：窗口里第一样东西是表格时，ImGui 按最后一条命令推算索引从哪里接着写，
    // 所以索引数据也要跟着搬，保持和命令一样的先后。
    private static void Behind(ImGuiWindowPtr window, Action paint)
    {
        var draw = new ImDrawListPtr(window.DrawList);
        draw.AddDrawCmd();
        int first = draw.CmdBuffer.Size - 1, start = draw.IdxBuffer.Size;
        var room = new Vector2(20 * GameArt.Scale);
        draw.PushClipRect(window.Pos - room, window.Pos + window.Size + room, false);
        paint();
        draw.PopClipRect();
        draw.AddDrawCmd();
        // 最后一条是空命令，留在末尾给窗口内容继续用。
        var count = draw.CmdBuffer.Size - 1 - first;
        var all = new Span<ImDrawCmd>(draw.CmdBuffer.Data, draw.CmdBuffer.Size - 1);
        var paper = all.Slice(first, count).ToArray();
        all[..first].CopyTo(all.Slice(count, first));
        paper.CopyTo(all);
        var indices = new Span<ushort>(draw.IdxBuffer.Data, draw.IdxBuffer.Size); var before = indices[..start].ToArray();
        indices[start..].CopyTo(indices); before.CopyTo(indices[^start..]);
        var offset = 0u;
        for (var i = 0; i < draw.CmdBuffer.Size; i++) { var command = draw.CmdBuffer[i]; command.IdxOffset = offset; offset += command.ElemCount; draw.CmdBuffer[i] = command; }
    }

    // 标题栏右端从右往左是关闭、收起，再往左是卫月和插件加的按钮。原版的中心只隔 16 到 20，换成游戏图标就挤在一起，这里统一拉开到 24 左右。
    // 收起按钮的点击范围原来按本皮肤的宽内边距算，会盖住关闭按钮的左半边，所以同时收窄到正好一格。
    private bool closable;
    private byte TitleButton(uint id, Vector2* pos, int slot, int before, Func<nint, byte> call, out Vector2 center)
    {
        var s = GameArt.Scale; var font = ImGui.GetFontSize(); ref var padding = ref ImGui.GetStyle().Handle->FramePadding; var wide = padding;
        // ImGui 传来的位置是从标题栏右边往左数的，反推出右边在哪里
        var right = pos->X + wide.X * 2 + font * (before + 1);
        center = Whole(new(right - (12 + 24 * slot) * s, pos->Y + wide.Y + font * .5f));
        padding.X = 4 * s;
        var at = center - padding - new Vector2(font * .5f);
        try { return call((nint)(&at)); } finally { ImGui.GetStyle().Handle->FramePadding = wide; }
    }

    // 卫月画附加按钮前会先问标题栏的范围，只有这一处会调用这个导出函数，正好用来知道“现在开始画附加按钮了”。
    // 按钮间距取自样式，画的时候临时放宽，别的窗口开始或这个窗口结束时还原。
    private bool loose; private ImGuiWindow* titled; private Vector2 snug; private Vector4 glow, press;
    private void OnTitleRect(Vector4* rect, ImGuiWindow* window)
    {
        titleRect!(rect, window);
        var current = Current;
        if (!Enabled || loose || inTitle || current.IsNull || current.Handle != window || !skinned.Contains(new ImGuiWindowPtr(window->RootWindow).ID)) return;
        titled = window; Loosen();
    }

    private void Loosen()
    {
        var style = ImGui.GetStyle().Handle; var colors = ImGui.GetStyle().Colors;
        snug = style->ItemInnerSpacing; glow = colors[(int)ImGuiCol.ButtonHovered]; press = colors[(int)ImGuiCol.ButtonActive];
        style->ItemInnerSpacing.X = 10 * GameArt.Scale;
        // 原版指着时垫一个平涂的圆，游戏图标自己会变亮，不需要
        colors[(int)ImGuiCol.ButtonHovered] = colors[(int)ImGuiCol.ButtonActive] = Vector4.Zero;
        loose = true;
    }

    private void Tighten()
    {
        if (!loose) return;
        loose = false;
        var colors = ImGui.GetStyle().Colors; ImGui.GetStyle().Handle->ItemInnerSpacing = snug; colors[(int)ImGuiCol.ButtonHovered] = glow; colors[(int)ImGuiCol.ButtonActive] = press;
    }

    // 附加按钮的图标原来是一个图标字体的字，换成和关闭按钮同一套的游戏圆按钮。
    private bool TitleIcon(ImDrawList* list, uint color, byte* begin, byte* end)
    {
        // 图标字体的字都在私用区，UTF-8 正好三个字节
        if (end - begin != 3 || Encoding.UTF8.GetString(begin, 3) is not [>= '\ue000' and <= '\uf8ff' and var icon]) return false;
        var item = Context.LastItemData; var plain = color == ImGui.GetColorU32(ImGuiCol.Text);
        // 画圆按钮时也会写字，先放下标记，免得又绕回这里
        loose = false;
        Safe(() =>
        {
            using var font = ImRaii.PushFont(UiBuilder.IconFont);
            var center = Whole((item.Rect.Min + item.Rect.Max) * .5f); var half = GameArt.TitleHalf(icon);
            center.Y -= .5f * GameArt.Scale;
            art.Icon(new(list), icon, center - half, center + half, Context.ActiveId == item.ID, Context.HoveredId == item.ID, false, false, plain ? null : ImGui.ColorConvertU32ToFloat4(color));
        });
        loose = true;
        return true;
    }

    private byte OnClose(uint id, Vector2* pos)
    {
        if (!Skinning) return close!(id, pos);
        var bar = inTitle; var center = *pos + ImGui.GetStyle().FramePadding + new Vector2(ImGui.GetFontSize() * .5f);
        byte pressed;
        using (new Hidden([ImGuiCol.Text, ImGuiCol.ButtonHovered, ImGuiCol.ButtonActive])) pressed = bar ? TitleButton(id, pos, 0, 0, at => close!(id, (Vector2*)at), out center) : close!(id, pos);
        // 游戏原尺寸是 28（可见约 20），卫月的标题栏比游戏的矮，按比例缩小。
        var middle = Whole(center); Safe(() => art.Close(ImGui.GetWindowDrawList(), middle, (bar ? 23 : 18) * GameArt.Scale, Context.ActiveId == id, Context.HoveredId == id));
        return pressed;
    }

    private byte OnCollapse(uint id, Vector2* pos, void* node)
    {
        if (!Skinning) return collapse!(id, pos, node);
        // 没有关闭按钮的窗口，收起按钮就在最右边
        var slot = closable ? 1 : 0;
        using (new Hidden([ImGuiCol.ButtonHovered, ImGuiCol.ButtonActive])) return inTitle ? TitleButton(id, pos, slot, slot, at => collapse!(id, (Vector2*)at, node), out _) : collapse!(id, pos, node);
    }

    private List<Action>? thumbs;

    private byte OnScroll(Vector4* box, uint id, int axis, long* position, long visible, long total, int flags)
    {
        if (!Skinning || !Untouched(ImGuiCol.ScrollbarGrab)) return scroll!(box, id, axis, position, visible, total, flags);
        byte held;
        using (new Hidden([ImGuiCol.ScrollbarBg, ImGuiCol.ScrollbarGrab, ImGuiCol.ScrollbarGrabHovered, ImGuiCol.ScrollbarGrabActive])) held = scroll!(box, id, axis, position, visible, total, flags);
        Safe(() =>
        {
            // 滑块范围在原函数内部，拿不到，按同样的算法再算一遍。
            var outer = *box; Vector2 min = new(outer.X, outer.Y), max = new(outer.Z, outer.W); var size = max - min; var style = ImGui.GetStyle();
            var vertical = axis == 1;
            if (size.X <= 0 || size.Y <= 0 || vertical && size.Y < ImGui.GetFontSize() + style.FramePadding.Y) return;
            var inset = new Vector2(Math.Clamp(MathF.Floor((size.X - 2) * .5f), 0, 3), Math.Clamp(MathF.Floor((size.Y - 2) * .5f), 0, 3));
            min += inset; max -= inset;
            var length = vertical ? max.Y - min.Y : max.X - min.X;
            var thumb = Math.Clamp(length * (visible / (float)Math.Max(Math.Max(total, visible), 1)), Math.Min(style.GrabMinSize, length), length);
            var at = Math.Clamp(*position / (float)Math.Max(1, total - visible), 0, 1) * (length - thumb);
            Vector2 from = vertical ? new(min.X, min.Y + at) : new(min.X + at, min.Y), to = vertical ? new(max.X, from.Y + thumb) : new(from.X + thumb, max.Y);
            void Paint() => art.ScrollThumb(new(Current.DrawList), from, to, vertical, Context.HoveredId == id || Context.ActiveId == id);
            if (thumbs is null) Paint(); else thumbs.Add(Paint);
        });
        return held;
    }

    // 标签栏下面那条横线是 ImGui 自带的，游戏没有；去掉后再给下面的内容多留 4 像素，不贴着标签。
    private byte OnTabBar(ImGuiTabBar* bar, Vector4* box, int flags, void* node)
    {
        if (!Active) return tabBar!(bar, box, flags, node);
        ref var spacing = ref ImGui.GetStyle().Handle->ItemSpacing; var saved = spacing;
        if (node == null) spacing.Y += 4 * GameArt.Scale;
        byte result;
        using (new Hidden([ImGuiCol.TabActive, ImGuiCol.TabUnfocusedActive])) result = tabBar!(bar, box, flags, node);
        ImGui.GetStyle().Handle->ItemSpacing = saved;
        return result;
    }

    // 游戏的标签都是 84 宽，短名字也一样宽。整排放不下时不加宽，免得把长名字挤成省略号。
    private Vector2* OnTabSize(Vector2* size, byte* label, byte closable)
    {
        var result = tabSize!(size, label, closable);
        var bar = Context.CurrentTabBar;
        if (!Active || bar == null) return result;
        var s = GameArt.Scale;
        size->X += 8 * s; // 两端斜角占去的位置
        if ((bar->Tabs.Size + 1) * (84 * s + ImGui.GetStyle().ItemInnerSpacing.X) <= bar->BarRect.Max.X - bar->BarRect.Min.X) size->X = Math.Max(size->X, 84 * s);
        return result;
    }

    private void OnTabBack(ImDrawList* draw, Vector4* box, int flags, uint color)
    {
        if (!Active) { tabBack!(draw, box, flags, color); return; }
        var rect = *box; var bar = Context.CurrentTabBar;
        // 悬停时 ImGui 传来的是悬停色，看不出选没选中，所以直接问标签栏当前显示的是哪一个。
        var hovered = color == ImGui.GetColorU32(ImGuiCol.TabHovered);
        var selected = bar != null && Context.LastItemData.ID != 0 && bar->VisibleTabId == Context.LastItemData.ID || color == ImGui.GetColorU32(ImGuiCol.TabActive) || color == ImGui.GetColorU32(ImGuiCol.TabUnfocusedActive);
        Safe(() => art.Tab(new(draw), new(rect.X, rect.Y), new(rect.Z, rect.W), selected, hovered));
    }

    private void OnTabLabel(ImDrawList* draw, Vector4* box, int flags, Vector2 padding, byte* label, uint tab, uint closeId, byte visible, byte* closed, byte* clipped)
    {
        if (!Active) { tabLabel!(draw, box, flags, padding, label, tab, closeId, visible, closed, clipped); return; }
        // 标签贴图是深色的，文字跟按钮一样用白色。
        var colors = ImGui.GetStyle().Colors; var saved = colors[(int)ImGuiCol.Text]; colors[(int)ImGuiCol.Text] = OnDark(saved);
        // 游戏的标签文字居中；左侧有一块标记，至少让开 3 像素。有关闭按钮的不移，免得点击位置跟着变。
        var shifted = *box;
        if (closeId == 0) shifted.X += MathF.Round(Math.Max(3 * GameArt.Scale, (shifted.Z - shifted.X - padding.X * 2 - ImGui.CalcTextSize(Caption(label)).X) * .5f + GameArt.Scale));
        tabLabel!(draw, &shifted, flags, padding, label, tab, closeId, visible, closed, clipped);
        ImGui.GetStyle().Colors[(int)ImGuiCol.Text] = saved;
    }

    private string Format(void* value, int type, byte* format)
    {
        var buffer = stackalloc byte[64];
        // 省略格式时用 ImGui 各数据类型的默认格式
        ReadOnlySpan<byte> fallback = (ImGuiDataType)type switch { ImGuiDataType.Float => "%.3f\0"u8, ImGuiDataType.Double => "%.6f\0"u8, ImGuiDataType.U8 or ImGuiDataType.U16 or ImGuiDataType.U32 => "%u\0"u8, ImGuiDataType.S64 => "%lld\0"u8, ImGuiDataType.U64 => "%llu\0"u8, _ => "%d\0"u8 };
        fixed (byte* plain = fallback) formatValue(buffer, 64, type, value, format == null ? plain : format);
        return Marshal.PtrToStringUTF8((nint)buffer) ?? "";
    }

    // 游戏的滑条右边写数值，条上不压字。占位不变，把右侧一段让给数值。
    private byte OnSlider(byte* label, int type, void* data, void* min, void* max, byte* format, int flags)
    {
        if (!Active || formatValue == null || sliderBehavior is null) return slider!(label, type, data, min, max, format, flags);
        // 按住 Ctrl 点击滑条会变成输入框，这时按输入框画。
        var id = ImGui.GetID(Marshal.PtrToStringUTF8((nint)label)!);
        if (Context.TempInputId == id && Context.ActiveId == id) return slider!(label, type, data, min, max, format, flags);
        var width = ImGui.CalcItemWidth(); var s = GameArt.Scale;
        // 按最小值和最大值里较长的留位置，拖动时条的长度才不会跟着数值变。
        var room = Math.Max(ImGui.CalcTextSize(Format(min, type, format)).X, ImGui.CalcTextSize(Format(max, type, format)).X) + 12 * s;
        valueRoom = room <= width * .45f ? room : 0; inSlider = true;
        byte changed;
        try { using (new Hidden([ImGuiCol.SliderGrab, ImGuiCol.SliderGrabActive, ImGuiCol.Border, ImGuiCol.Text])) changed = slider!(label, type, data, min, max, format, flags); }
        finally { inSlider = false; }
        var beside = valueRoom > 0; valueRoom = 0;
        if (!ImGui.IsItemVisible()) return changed;
        string value = Format(data, type, format), caption = Caption(label);
        Safe(() =>
        {
            var draw = ImGui.GetWindowDrawList(); var from = ImGui.GetItemRectMin(); var pad = ImGui.GetStyle().FramePadding.Y; var ink = ImGui.GetColorU32(ImGuiCol.Text); var text = ImGui.CalcTextSize(value).X;
            if (beside) draw.AddText(Whole(new(from.X + width - text - 2 * s, from.Y + pad)), ink, value); else Outlined(draw, Whole(new(from.X + (width - text) * .5f, from.Y + pad)), value);
            if (caption.Length > 0) draw.AddText(Whole(new(from.X + width + ImGui.GetStyle().ItemInnerSpacing.X, from.Y + pad)), ink, caption);
        });
        return changed;
    }

    // 带加减按钮的数字框。按钮和控件一样高，本皮肤的控件比卫月原版高，写死总宽的插件里就只剩一条缝放数字，
    // 所以格子很窄时把按钮多占的宽度还给它。
    private byte OnNumber(byte* label, int type, void* data, void* step, void* fast, byte* format, int flags)
    {
        if (!Active) return number!(label, type, data, step, fast, format, flags);
        if (step != null)
        {
            var s = GameArt.Scale; var high = ImGui.GetFrameHeight(); var width = ImGui.CalcItemWidth(); var room = width - (high + ImGui.GetStyle().ItemInnerSpacing.X) * 2;
            // 卫月原版的上下内边距是 3
            var lost = Math.Max(0, high - ImGui.GetFontSize() - 6 * s) * 2;
            if (room < 48 * s) ImGui.SetNextItemWidth(width + Math.Min(lost, 48 * s - room));
        }
        inNumber = true;
        try { return number!(label, type, data, step, fast, format, flags); }
        finally { inNumber = false; }
    }

    // 输入框里的文字从左内边距开始排。数字放在格子正中，和拖动条一致；窄的文字框把左右留白收小，免得几乎没地方写字。
    // 多行框是写长文的地方，不动它
    private byte OnInput(byte* label, byte* hint, byte* text, int size, Vector2* box, int flags, void* callback, void* user)
    {
        if (!Active || (flags & (int)ImGuiInputTextFlagsPrivate.Multiline) != 0) return input!(label, hint, text, size, box, flags, callback, user);
        // 双击或按住 Ctrl 点击拖动条，会原地变成输入框
        var typing = Context.ActiveId != 0 && Context.ActiveId == Context.InputTextState.ID && Context.ActiveId == ImGui.GetID(Marshal.PtrToStringUTF8((nint)label)!);
        var s = GameArt.Scale; var width = box->X > 0 ? box->X : box->X < 0 ? ImGui.GetContentRegionAvail().X + box->X : ImGui.CalcItemWidth();
        ref var padding = ref ImGui.GetStyle().Handle->FramePadding; var usual = padding.X;
        if (inNumber || typing && Context.TempInputId == Context.ActiveId)
        {
            // 正在输入时，传进来的还是旧数值，刚打的字在 ImGui 自己的缓冲里
            ref var state = ref Context.InputTextState;
            var value = typing ? new string((char*)state.TextW.Data, 0, state.CurLenW) : Marshal.PtrToStringUTF8((nint)text) ?? "";
            padding.X = MathF.Floor(Math.Max(2 * s, (width - ImGui.CalcTextSize(value).X) * .5f));
        }
        else padding.X = Math.Min(usual, Math.Max(4 * s, width * .12f));
        try { return input!(label, hint, text, size, box, flags, callback, user); }
        finally { ImGui.GetStyle().Handle->FramePadding.X = usual; }
    }

    private byte OnTallSlider(byte* label, Vector2* size, int type, void* data, void* min, void* max, byte* format, int flags)
    {
        if (!Active) return tallSlider!(label, size, type, data, min, max, format, flags);
        inSlider = true; valueRoom = 0;
        byte changed;
        try { using (new Hidden([ImGuiCol.SliderGrab, ImGuiCol.SliderGrabActive, ImGuiCol.Border, ImGuiCol.Text])) changed = tallSlider!(label, size, type, data, min, max, format, flags); }
        finally { inSlider = false; }
        if (formatValue == null || !ImGui.IsItemVisible()) return changed;
        string value = Format(data, type, format), caption = Caption(label); var box = *size;
        Safe(() =>
        {
            var draw = ImGui.GetWindowDrawList(); var from = ImGui.GetItemRectMin(); var pad = ImGui.GetStyle().FramePadding.Y;
            Outlined(draw, Whole(new(from.X + (box.X - ImGui.CalcTextSize(value).X) * .5f, from.Y + pad)), value);
            if (caption.Length > 0) draw.AddText(Whole(new(from.X + box.X + ImGui.GetStyle().ItemInnerSpacing.X, from.Y + pad)), ImGui.GetColorU32(ImGuiCol.Text), caption);
        });
        return changed;
    }

    private byte OnSliderBehavior(Vector4* box, uint id, int type, void* v, void* min, void* max, byte* format, int flags, Vector4* grab)
    {
        if (!inSlider) return sliderBehavior!(box, id, type, v, min, max, format, flags, grab);
        var track = *box; track.Z -= valueRoom; var inner = track;
        // 数值区仍属于滑条的点击范围。在那里按下不能当成拖到最右端，否则点一下数字就变成最大值。
        var stray = valueRoom > 0 && Context.ActiveId == id && ImGui.GetIO().MouseDown[0] && ImGui.GetIO().MouseClickedPos[0].X > track.Z + 4 * GameArt.Scale;
        var changed = sliderBehavior!(&inner, stray ? 0 : id, type, v, min, max, format, flags, grab);
        var vertical = (flags & 1 << 20) != 0 /* ImGui 内部的竖向标记，绑定库没有公开 */; var rect = *grab;
        // 原函数在控件太小时会给出空的滑块范围
        if (rect.Z > rect.X) Safe(() => art.Slider(ImGui.GetWindowDrawList(), new(track.X, track.Y), new(track.Z, track.W), vertical ? (rect.Y + rect.W) * .5f : (rect.X + rect.Z) * .5f, vertical, Context.HoveredId == id || Context.ActiveId == id, Off));
        return changed;
    }
}
