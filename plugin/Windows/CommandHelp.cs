using System.Text.RegularExpressions;

namespace EorzeaUi.Windows;

// 把插件写的命令说明拆成一条条：能复制的命令，和它对应的说明。
// 卫月只登记主命令，带后缀的用法都写在说明文字里，写法由各插件自己定。常见的是每行一条：
//   /wrath auto → 说明　　/at mtq - 说明　　/vnav moveto <X> <Y> <Z>：说明
internal static class CommandHelp
{
    // Own 表示这一行本身就是一条命令的说明，要单独成行；否则命令是从一段话里找出来的。
    internal sealed record Line(IReadOnlyList<string> Copies, string Text, bool Own);

    // 参数只认英文单词、选项和 <占位>、[可选] 这类写法。含有第二个 /命令 的（“/a 或 /b：”）不认，那不是参数。
    private const string Word = @"-{0,2}[A-Za-z0-9_][A-Za-z0-9_.|,+*'-]*", Slot = @"<[^>\n]*>|\[[^\]\n]*\]|\{[^}\n]*\}|""[^""\n]*""";
    // 命令和说明之间的分隔。减号两边要有空格、冒号后面不能紧跟英文，否则可能是参数的一部分。
    private const string Gap = @"→|=>|->|–|—|：|:(?=\s|$|[^\x00-\x7f])|(?<=\s)-(?=\s)|\t|\s{2,}|(?<=\s)(?=[(（])";

    private static readonly Regex Row = new($@"^\s*(?:[-•*·]\s+)?(?<name>/[A-Za-z][A-Za-z0-9_]*)(?<args>(?:[ \t]+(?:(?:{Slot}),?|{Word}))*?)\s*(?:(?<gap>{Gap})\s*(?<text>.*)|$)");
    private static readonly Regex Token = new($"(?:{Slot}),?|{Word}");
    private static readonly Regex Quoted = new($@"[""“「`](?<use>/[A-Za-z][A-Za-z0-9_]*(?: (?:<[^>\n]*>|{Word})){{1,3}})[""”」`]");

    // seen 是已经有按钮的命令，同一条不重复出现
    public static List<Line> Read(string name, string? help, ISet<string> seen)
    {
        var lines = new List<Line>(); var plain = new List<string>();
        void Flush() { var text = string.Join('\n', plain).Trim('\n', ' '); plain.Clear(); if (text.Length > 0) lines.Add(new([], text, false)); }
        // 有的插件把换行写成了反斜杠加 n 两个字符，显示出来会乱成一团
        foreach (var line in (help ?? "").Replace("\\r", "").Replace("\\n", "\n").ReplaceLineEndings("\n").Split('\n'))
        {
            if (Own(name, line, seen, lines.Count == 0 && plain.All(string.IsNullOrWhiteSpace)) is { } own) { Flush(); lines.Add(own); continue; }
            var found = Inside(name, line).Where(seen.Add).ToList();
            if (found.Count == 0) { plain.Add(line); continue; }
            Flush(); lines.Add(new(found, line.Trim(), false));
        }
        Flush(); return lines;
    }

    private static Line? Own(string name, string line, ISet<string> seen, bool first)
    {
        var match = Row.Match(line);
        if (!match.Success) return null;
        var tokens = Token.Matches(match.Groups["args"].Value).Select(x => x.Value).ToList(); var words = tokens.Count(x => x[0] is not ('<' or '[' or '{' or '"'));
        // 单词太多的多半是一句话。没有分隔符时更难分清，要求更严。
        if (words > (match.Groups["gap"].Success ? 3 : 2)) return null;
        // “y|yes|enable”是几个同义词，照抄进聊天框没有用，复制第一个；整行原样留着，其他写法仍然看得到
        var usage = string.Join(' ', tokens.Prepend(match.Groups["name"].Value).Select(x => x[0] is '<' or '[' or '{' or '"' ? x : x.Split('|')[0]));
        var text = match.Groups["text"].Value.Trim(); var whole = tokens.Any(x => x[0] is not ('<' or '[' or '{' or '"') && x.Contains('|')) ? line.Trim() : text;
        // 主命令的按钮就在上面，开头这行不用再写一遍；夹在中间时要写全，否则看不出说的是哪条命令
        if (usage == name) return new([], first ? whole : line.Trim(), true);
        return seen.Add(usage) ? new([usage], whole, true) : new([], line.Trim(), true);
    }

    // 夹在一段话里的：引号括起来的，或者后面紧跟中文的，例如“/eorzeaui search 打开快捷搜索”。
    // 英文句子里参数和后文分不开，不猜，免得给出一条不存在的命令。
    private static IEnumerable<string> Inside(string name, string line)
        => Quoted.Matches(line).Select(x => (x.Index, Use: x.Groups["use"].Value))
            .Concat(Regex.Matches(line, Regex.Escape(name) + @"(?: [A-Za-z0-9_-]+){1,3}(?= *[\u4e00-\u9fff，。：；、（])").Select(x => (x.Index, Use: x.Value)))
            .OrderBy(x => x.Index).Select(x => x.Use).Distinct();
}
