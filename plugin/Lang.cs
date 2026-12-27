using System.Reflection;
using System.Text.Json;

namespace EorzeaUi;

// 界面文字。源码里直接写中文，其他语言按中文原文去 lang/<代号>.json 里查，所以不用另起一套代号，读代码时也看得到写的是什么。
// 语言跟着卫月的界面语言走，用户不用单独设置。
internal static class Lang
{
    // 卫月支持的语言里，除了中文和英文以外的
    public static readonly string[] Others = ["ja", "ko", "tw", "de", "fr", "es", "it", "no", "ru"];

    // 空表示直接用中文原文。整份换掉而不是逐条改，绘制到一半时换语言也不会出错
    private static volatile Dictionary<string, string>? words;

    public static string Code { get; private set; } = "zh";

    public static void Use(string? code)
    {
        Code = code == "zh" || Array.IndexOf(Others, code) >= 0 ? code! : "en";
        if (Code == "zh") { words = null; return; }
        // 某种语言漏了哪一条，就用英文顶上
        var all = Read("en");
        if (Code != "en") foreach (var (text, other) in Read(Code)) all[text] = other;
        words = all;
    }

    internal static Dictionary<string, string> Read(string code)
    {
        using var file = Assembly.GetExecutingAssembly().GetManifestResourceStream($"lang.{code}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(file)!;
    }

    public static string T(string text) => words is { } all && all.TryGetValue(text, out var other) ? other : text;

    // 带数字、名称的句子。按整句查，各语言可以自己安排先后顺序
    public static string F(FormattableString text) => string.Format(T(text.Format), text.GetArguments());

    // 同样的意思，西文比中文长不少，日文里的片假名也不短。按中文定的宽度在这里放宽
    public static float Room(float width) => Code == "zh" ? width : MathF.Round(width * (Code switch { "tw" or "ko" => 1.06f, "ja" => 1.21f, _ => 1.28f }));
}
