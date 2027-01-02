# 列出“浅色主题里看得清、换成别的主题就看不清”的文字。用法：themes.py 浅色图目录 主题图目录 [标准，默认 2.4]
# 滚到窗口外、被盖住的字在浅色里也量不出差距，不会被误报。
import glob, os, sys
import numpy as np
from PIL import Image

light, themed = sys.argv[1:3]
floor = float(sys.argv[3]) if len(sys.argv) > 3 else 2.4
LUMA = np.array([.2126, .7152, .0722])


def shade(a):
    return ((a / 255.) ** 2.2) @ LUMA + .05


def ratio(image, x, y, w, h):
    """一小块里，字和底的明暗差距。底取中位数，字取最亮最暗各 2% 处，避开零星像素。"""
    part = image[max(0, int(y - h / 2)):int(y + h / 2) + 1, max(0, int(x - w / 2)):int(x + w / 2) + 1]
    if part.shape[0] * part.shape[1] < 20: return None
    back = float(np.median(part))
    return max(np.percentile(part, 98) / back, back / np.percentile(part, 2))


count, worst = 0, {}
for path in sorted(glob.glob(os.path.join(themed, '*.txt'))):
    name = os.path.basename(path)[:-4]
    pair = [os.path.join(folder, name + '.png') for folder in (light, themed)]
    if not all(map(os.path.exists, pair)): continue
    before, after = (shade(np.asarray(Image.open(p).convert('RGB')).astype(float)) for p in pair)
    if before.shape != after.shape: continue
    for row in set(open(path, encoding='utf-8').read().splitlines()):
        parts = row.split(' ', 4)
        if len(parts) < 5: continue
        x, y, w, h = map(float, parts[:4])
        if w < 6 or x + w / 2 > after.shape[1] or y + h / 2 > after.shape[0]: continue
        old, new = ratio(before, x, y, w, h), ratio(after, x, y, w, h)
        if old is None or new is None: continue
        count += 1
        if old >= floor and new < floor:
            key = parts[4][:24]
            if key not in worst or new < worst[key][0]: worst[key] = (new, old, name, (int(x), int(y)))
print(f'{themed}: 量了 {count} 段，比浅色差到看不清的有 {len(worst)} 种')
for text, (new, old, name, at) in sorted(worst.items(), key=lambda x: x[1][0])[:40]:
    print(f'  {old:.1f} → {new:.1f}  {name} {at}: {text}')
