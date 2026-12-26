using System.Reflection;

namespace EorzeaUi;

// 快捷搜索的匹配：给一个条目和输入的文字打分，越像分越高，0 是没匹配上。
// 名称认原文、拼音全拼、拼音首字母和英文单词开头，可以混着打：gengxin、gx、gengx、wc 都行。
internal sealed class Matcher
{
    // 从这个分数起算“就是在找它”，低于它的只是说明里碰巧提到，单独放到最后
    public const int Strong = 40;
    // 常用汉字的读音，每行一个音节和读这个音的字，多音字出现在几行里。随插件带着，不依赖系统。
    private static readonly Lazy<Dictionary<char, List<string>>> Sounds = new(Load);

    // 名称拆成一个个能单独起头的单位：一个汉字，或者一个英文单词
    private readonly record struct Part(string Text, List<string>? Sounds);

    private readonly string title, notes;
    private readonly string[] keywords;
    private readonly Part[] parts;
    private readonly Part[][] words;

    public Matcher(string title, string keywords, string notes)
    {
        this.title = title; this.notes = notes; parts = Split(title);
        this.keywords = keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries); words = [.. this.keywords.Select(Split)];
    }

    public float Score(string text)
    {
        var pieces = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length == 0) return 0;
        // 整句先当一个名称比：输入法会把拼音隔开，英文插件名本来就带空格
        var whole = Math.Max(Title(string.Join(' ', pieces)), pieces.Length > 1 ? Title(string.Concat(pieces)) : 0);
        var sum = 0f;
        foreach (var piece in pieces)
        {
            var best = Math.Max(Title(piece), Math.Max(Keyword(piece), Thin(piece) || !Has(notes, piece) ? 0 : 20));
            // 每个词都要有着落
            if (best == 0) return whole;
            sum += best;
        }
        return Math.Max(whole, sum / pieces.Length);
    }

    private float Title(string word)
    {
        // 不打斜杠也能找命令，但让位给同名的插件
        if (title.StartsWith('/') && !word.StartsWith('/')) { var bare = Literal(title[1..], word); return Math.Max(0, Math.Max(bare, Sound(word)) - 20); }
        var score = Math.Max(Literal(title, word), Sound(word));
        // 同样像的，名称短的更可能是要找的
        return score == 0 ? 0 : score - Math.Min(title.Length, 20) * .02f;
    }

    private static float Literal(string name, string word)
    {
        if (name.Equals(word, StringComparison.OrdinalIgnoreCase)) return 100;
        if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase)) return 90;
        var best = 0;
        for (var at = name.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = name.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            // 汉字不分词，前面有没有空格都一样；英文从单词开头匹配上的更可信
            best = Math.Max(best, name[at] > 127 ? 70 : !char.IsLetterOrDigit(name[at - 1]) ? 78 : char.IsUpper(name[at]) && char.IsLower(name[at - 1]) ? 70 : Thin(word) ? 0 : 60);
        // 名称里有空格，输入时常常省掉
        return best > 0 || !name.Contains(' ') ? best : name.Replace(" ", "").Contains(word, StringComparison.OrdinalIgnoreCase) ? 60 : 0;
    }

    private float Sound(string word)
    {
        if (!word.All(char.IsAsciiLetterOrDigit)) return 0;
        for (var at = 0; at < parts.Length; at++)
        {
            var end = Walk(parts, at, word, 0);
            if (end < 0) continue;
            if (at == 0) return end == parts.Length ? 88 : 72;
            // 只打了一个字母时，名称中间的字不算，不然几乎什么都能匹配
            return Thin(word) ? 0 : end > at + 1 ? 55 : 48;
        }
        return 0;
    }

    private float Keyword(string word)
    {
        if (Thin(word)) return 0;
        var best = 0;
        for (var i = 0; i < keywords.Length; i++)
        {
            var keyword = keywords[i];
            best = Math.Max(best, keyword.Equals(word, StringComparison.OrdinalIgnoreCase) ? 50 : keyword.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? 45 :
                word.All(char.IsAsciiLetterOrDigit) && words[i].Length > 0 && Walk(words[i], 0, word, 0) == words[i].Length ? 42 : Has(keyword, word) ? 25 : 0);
        }
        return best;
    }

    private static bool Thin(string word) => word.Length == 1 && word[0] < 128;
    private static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

    // 从第 at 个单位起，每个单位至少用掉一个字母，把 word 全部用完。返回用到哪个单位为止，用不完返回 -1。
    private static int Walk(Part[] parts, int at, string word, int from)
    {
        if (from == word.Length) return at;
        if (at == parts.Length) return -1;
        var part = parts[at];
        for (var i = 0; i < (part.Sounds?.Count ?? 1); i++)
        {
            var sound = part.Sounds?[i] ?? part.Text; var same = 0;
            while (same < sound.Length && from + same < word.Length && char.ToLowerInvariant(word[from + same]) == sound[same]) same++;
            for (; same > 0; same--) if (Walk(parts, at + 1, word, from + same) is >= 0 and var end) return end;
        }
        return -1;
    }

    private static Part[] Split(string text)
    {
        var parts = new List<Part>();
        for (var i = 0; i < text.Length;)
        {
            if (Sounds.Value.TryGetValue(text[i], out var sounds)) { parts.Add(new(text[i].ToString(), sounds)); i++; continue; }
            if (!char.IsAsciiLetterOrDigit(text[i])) { i++; continue; }
            var start = i++;
            // AutoDuty 是两个词，DACT 是一个，数字自成一段
            while (i < text.Length && char.IsAsciiLetterOrDigit(text[i]) && char.IsDigit(text[i]) == char.IsDigit(text[i - 1]) && !(char.IsUpper(text[i]) && !char.IsUpper(text[i - 1]))) i++;
            parts.Add(new(text[start..i].ToLowerInvariant(), null));
        }
        return [.. parts];
    }

    private static Dictionary<char, List<string>> Load()
    {
        var sounds = new Dictionary<char, List<string>>();
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("pinyin.txt")!);
        while (reader.ReadLine() is { } line)
        {
            var gap = line.IndexOf(' '); if (gap < 0) continue;
            foreach (var letter in line.AsSpan(gap + 1)) { if (!sounds.TryGetValue(letter, out var list)) sounds[letter] = list = []; list.Add(line[..gap]); }
        }
        return sounds;
    }
}
