// 从游戏的界面布局文件（uld）读出标准控件的尺寸、九宫格切片和状态颜色，皮肤按这些数值画，不靠目测。
// 用法：uldprobe <sqpack> dump <uld 名,…> [只看的贴图名,…] ；uldprobe <sqpack> tex <输出目录> <贴图路径…>
using System.Reflection; using System.Text; using System.Text.RegularExpressions;
using Lumina.Data.Files; using Lumina.Data.Parsing.Uld;
Console.OutputEncoding = Encoding.UTF8;
var game = new Lumina.GameData(args[0]);
if (args[1] == "tex")
{
    foreach (var path in args[3..])
    {
        var tex = game.GetFile<TexFile>(path); if (tex is null) { Console.WriteLine("无 " + path); continue; }
        File.WriteAllBytes(Path.Combine(args[2], Regex.Replace(path[7..^4], "/", "_") + $".{tex.Header.Width}x{tex.Header.Height}.bgra"), tex.ImageData);
    }
    return;
}
if (args[1] == "color")
{
    // 文字颜色表：每行四套主题颜色，依次是 深色、浅色、经典、透明蓝
    var sheet = game.Excel.GetSheet<Lumina.Excel.RawRow>(name: "UIColor");
    foreach (var id in args[2].Split(',').Select(uint.Parse)) if (sheet.GetRowOrDefault(id) is { } row) Console.WriteLine($"{id}: " + string.Join(" ", Enumerable.Range(0, sheet.Columns.Count).Select(i => row.ReadColumn(i) is uint v ? v.ToString("X8") : row.ReadColumn(i)?.ToString())));
    return;
}
if (args[1] == "state")
{
    // 每种状态下各节点的透明度、颜色、位移。状态编号：1 普通 2 悬停 3 按下 4 松开 6 悬停保持 7 禁用，8 起为选中时的同一组。
    var file = game.GetFile<UldFile>($"ui/uld/{args[2]}.uld")!; var lines = file.Timelines.ToDictionary(x => x.Id);
    IEnumerable<UldRoot.FrameData> All(uint id) => lines.TryGetValue(id, out var t) ? typeof(UldRoot.Timeline).GetFields().Select(f => f.GetValue(t)).OfType<UldRoot.FrameData[]>().SelectMany(x => x) : [];
    object? Get(object o, string f) => o.GetType().GetField(f)?.GetValue(o);
    uint Time(object k) => Convert.ToUInt32(Get(Get(k, "Keyframe")!, "Time"));
    foreach (var want in args[3].Split(',').Select(uint.Parse))
    {
        var c = file.Components.First(x => x.Id == want); Console.WriteLine($"== {args[2]} 控件{c.Id} {c.Type}");
        var labels = All(c.Nodes[0].TimelineId).SelectMany(f => f.KeyGroups).SelectMany(g => g.Frames).Where(k => k is Keyframes.LabelKeyframe && Convert.ToInt32(Get(k, "LabelId")) > 0).Select(k => (Id: Convert.ToInt32(Get(k, "LabelId")), T: Time(k))).ToList();
        foreach (var (label, at) in labels) Console.WriteLine($"  状态{label}: " + string.Join("  ", c.Nodes.Skip(1).Where(n => n.TimelineId != 0).Select(n =>
        {
            var f = All(n.TimelineId).FirstOrDefault(x => x.StartFrame <= at && at <= x.EndFrame); if (f.KeyGroups is null) return $"[{n.NodeId}]无";
            var show = new List<string>();
            foreach (var g in f.KeyGroups)
            {
                var k = g.Frames.Last(); // 过渡结束后的最终值
                if (g.Usage == UldRoot.KeyUsage.Alpha) show.Add("透明" + (byte)Convert.ToInt32(Get(k, "Value")));
                else if (g.Usage == UldRoot.KeyUsage.NodeColor) { var v = new[] { "MultiplyRed", "MultiplyGreen", "MultiplyBlue", "AddRed", "AddGreen", "AddBlue" }.Select(x => Convert.ToInt32(Get(k, x))).ToArray(); if (!v.SequenceEqual([100, 100, 100, 0, 0, 0])) show.Add("色" + string.Join(",", v)); }
                else show.Add(g.Usage + "=" + (Get(k, "Value") is Array a ? string.Join(",", a.Cast<object>()) : Get(k, "Value") ?? Fields2(k)));
            }
            return $"[{n.NodeId}]" + string.Join("/", show);
        })));
    }
    return;
    string Fields2(object o) => string.Join(",", o.GetType().GetFields().Where(f => f.Name != "Keyframe").Select(f => f.Name + f.GetValue(o)));
}
string Fields(object? o) => o is null ? "" : string.Join(" ", o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => (f.Name, V: f.GetValue(o))).Where(x => x.V is not null && x.V.ToString() is not ("0" or "False" or "")).Select(x => x.Name + "=" + (x.V is Array a ? "[" + string.Join(",", a.Cast<object>()) + "]" : x.V)));
var filter = args.Length > 3 ? args[3].Split(',') : [];
foreach (var name in args[2].Split(','))
{
    var uld = game.GetFile<UldFile>($"ui/uld/{name}.uld"); if (uld is null) { Console.WriteLine("无 " + name); continue; }
    Console.WriteLine($"######## {name}");
    var textures = uld.AssetData.ToDictionary(x => x.Id, x => new string(x.Path).TrimEnd('\0').Split('/')[^1].Replace(".tex", ""));
    var parts = uld.Parts.ToDictionary(x => x.Id);
    string Part(uint list, int only = -1) => parts.TryGetValue(list, out var p) ? string.Join(" ", p.Parts.Select((x, i) => (x, i)).Where(x => only < 0 || x.i == only).Take(12).Select(x => $"#{x.i}:{textures.GetValueOrDefault(x.x.TextureId, "?")}({x.x.U},{x.x.V},{x.x.W}x{x.x.H})")) : "?";
    string Node(UldRoot.NodeData n)
    {
        var kind = n.NodeType switch { 1 => "容器", 2 => "图", 3 => "文字", 4 => "九宫", 5 => "数字", 8 => "碰撞", _ => "控件" + n.NodeType };
        var extra = Fields(n.Node);
        if (n.Node is Lumina.Data.Parsing.Uld.NodeData.ImageNode image) extra = Part(image.PartListId, (int)image.PartId) + " 平铺=" + image.Wrap;
        if (n.Node is Lumina.Data.Parsing.Uld.NodeData.NineGridNode grid) extra = Part(grid.PartListId, (int)grid.PartId) + $" 上{grid.TopOffset} 下{grid.BottomOffset} 左{grid.LeftOffset} 右{grid.RightOffset} 类型={grid.GridPartsType}/{grid.GridRenderType}";
        var tint = (n.MultiplyRed, n.MultiplyGreen, n.MultiplyBlue, n.AddRed, n.AddGreen, n.AddBlue) is (100, 100, 100, 0, 0, 0) ? "" : $" 乘{n.MultiplyRed},{n.MultiplyGreen},{n.MultiplyBlue} 加{n.AddRed},{n.AddGreen},{n.AddBlue}";
        return $"    [{n.NodeId}<{n.ParentId}] {kind} ({n.X},{n.Y}) {n.W}x{n.H} 锚{(n.AnchorTop ? "上" : "")}{(n.AnchorBottom ? "下" : "")}{(n.AnchorLeft ? "左" : "")}{(n.AnchorRight ? "右" : "")}{(n.Visible ? "" : " 隐藏")}{(n.Alpha == 255 ? "" : " 透明" + n.Alpha)}{tint}{(n.ScaleX == 1 && n.ScaleY == 1 ? "" : $" 缩放{n.ScaleX},{n.ScaleY}")} 动画{n.TimelineId} {extra}";
    }
    var used = new HashSet<uint>();
    foreach (var c in uld.Components)
    {
        var lines = c.Nodes.Select(Node).ToList();
        if (filter.Length > 0 && !lines.Any(l => filter.Any(f => l.Contains(":" + f + "(")))) continue;
        Console.WriteLine($"  == 控件{c.Id} {c.Type} {Fields(c.Component)}"); lines.ForEach(Console.WriteLine);
        foreach (var n in c.Nodes) if (n.TimelineId != 0) used.Add(n.TimelineId);
    }
    if (filter.Length == 0) continue;
    foreach (var t in uld.Timelines.Where(x => used.Contains(x.Id)))
    {
        Console.WriteLine("  -- 动画" + t.Id);
        foreach (var field in typeof(UldRoot.Timeline).GetFields()) if (field.GetValue(t) is UldRoot.FrameData[] frames) foreach (var f in frames)
            Console.WriteLine($"     {field.Name} {f.StartFrame}-{f.EndFrame}: " + string.Join(" | ", (f.KeyGroups ?? []).Select(k => k.Usage + ":" + string.Join(";", (k.Frames ?? []).Where(x => x is not null).Select(x => Fields(x) + (x.GetType().GetField("Keyframe")?.GetValue(x) is { } key ? "@" + Fields(key) : ""))))));
    }
}
