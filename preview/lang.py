# 核对界面文字的翻译：源码里每一句要显示的中文，各语言都要有译文，占位符要对得上，也不留用不到的旧译文。
# 用法：python preview/lang.py，有问题时逐条列出并以 1 退出；加 keys 只列出全部原文。
import glob, json, os, re, sys

os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'plugin'))
HAN = re.compile(r'[\u3400-\u9fff]')
CODES = ['en', 'ja', 'ko', 'tw', 'de', 'fr', 'es', 'it', 'no', 'ru']
# 这些中文不用翻译：皮肤和窗口的内部名称、只拿来匹配的关键词、只在中文界面里用的设置页短名
# 这几个文件里有固定的名称表，画出来时才翻译；别处的中文都必须直接写在 T(…) 或 F(…) 里
TABLES = {'Compat.cs', 'DataView.cs', 'StyleEditorView.cs', 'SearchBox.cs', 'SearchCatalog.cs', 'SettingsSource.cs'}
QUIET = {'艾欧泽亚 Eorzea', '艾欧泽亚', '键位', '按键', 'Dalamud 样式编辑器', '快捷搜索###EorzeaUiSearch', '常规', '外观', '信息栏', '徽章', '实验', '关于'}


def literals(line):
    """逐字找出一行里的字符串，返回 (开始, 结束, 是否插值)。插值的洞里可以再套字符串，正则认不全。"""
    found, i = [], 0

    def text(i, holes):
        while line[i] != '"':
            if line[i] == '\\': i += 2
            elif holes and line[i] == '{' and line[i + 1] != '{': i = hole(i + 1)
            elif holes and line[i] == '{': i += 2
            else: i += 1
        return i + 1

    def hole(i):
        deep = 1
        while deep:
            mark = re.match(r'\$?"', line[i:])
            if mark: i = text(i + mark.end(), mark.group()[0] == '$')
            else: deep += (line[i] == '{') - (line[i] == '}'); i += 1
        return i

    while i < len(line) and not line.startswith('//', i):
        char = re.match(r"'(\\.|[^\\'])'", line[i:]); mark = re.match(r'\$?"', line[i:])
        if char: i += char.end()
        elif mark:
            end = text(i + mark.end(), mark.group()[0] == '$'); found.append((i, end, mark.group()[0] == '$')); i = end
        else: i += 1
    return found


def key(text, holes):
    """源码里的写法换成运行时查的那句话：插值的洞依次变成 {0}、{1:F4}。"""
    if holes:
        text = text[2:-1]; out, i, n = '', 0, 0
        while i < len(text):
            if text[i] != '{': out += text[i]; i += 1; continue
            deep, j = 1, i + 1
            while deep: deep += (text[j] == '{') - (text[j] == '}'); j += 1
            inner = text[i + 1:j - 1]; form = re.search(r'(?<![:?\w)\s])?:([A-Z]\d*)$', inner)
            out += '{%d%s}' % (n, ':' + form.group(1) if form else ''); n += 1; i = j
        text = out
    else: text = text[1:-1]
    return text.replace('\\n', '\n').replace('\\"', '"')


def silent(text):
    # 搜索关键词写成“性能 卡顿 stats”这样，每一段要么全是汉字，要么全是小写英文
    parts = text.split(' ')
    return text in QUIET or len(parts) > 1 and all(re.fullmatch(r'[\u4e00-\u9fff]+|[a-z]+', part) for part in parts)


def wanted():
    keys = {}
    for path in sorted(glob.glob('*.cs') + glob.glob('Windows/**/*.cs', recursive=True) + glob.glob('Hosted/*.cs')):
        if path == 'Lang.cs': continue
        for number, line in enumerate(open(path, encoding='utf-8'), 1):
            if line.lstrip().startswith('//') or not HAN.search(line): continue
            for start, end, holes in literals(line):
                text = key(line[start:end], holes)
                if not HAN.search(text) and HAN.search(line[start:end]): sys.exit('%s:%d 插值的洞里有中文，换语言时换不掉' % (path, number))
                if not HAN.search(text) or silent(text): continue
                # 写成 ["标题"] = 值 的是拿来对应卫月窗口里的标题的，不显示
                if line[:start].strip() == '[' and re.match(r'\]\s*=', line[end:]): continue
                shown = re.search(r'\b[TF]\($', line[:start]) is not None
                keys.setdefault(text, []).append((path, number, shown))
    return keys


def main():
    keys = wanted()
    if sys.argv[1:] == ['keys']:
        for text, places in keys.items(): print(json.dumps(text, ensure_ascii=False), ''.join('    <- %s:%d' % p[:2] for p in places if not p[2]))
        print(len(keys)); return 0
    bad = 0
    for text, places in keys.items():
        for path, number, shown in places:
            if not shown and os.path.basename(path) not in TABLES: bad += 1; print('没有跟着语言换 %s:%d %s' % (path, number, text))
    for code in CODES:
        words = json.load(open('lang/%s.json' % code, encoding='utf-8'))
        for text, places in keys.items():
            if text not in words: bad += 1; print('%s 缺 %s:%d %r' % ((code,) + places[0][:2] + (text,)))
            elif sorted(re.findall(r'\{\d[^}]*\}', text)) != sorted(re.findall(r'\{\d[^}]*\}', words[text])) or sorted(re.findall(r'\{[A-Za-z]+\}', text)) != sorted(re.findall(r'\{[A-Za-z]+\}', words[text])):
                bad += 1; print('%s 占位符不同 %r -> %r' % (code, text, words[text]))
        for text in words.keys() - keys.keys(): bad += 1; print('%s 用不到 %r' % (code, text))
    print('翻译核对: %d 句 × %d 种语言，问题 %d 处（应为 0）' % (len(keys), len(CODES), bad))
    return bad > 0


sys.exit(main())
