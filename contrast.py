# 量每张渲染图里每段文字和底色的明暗差距（1 是完全看不见）。用法：contrast.py 新图目录 [旧图目录]
# 给了旧图目录就只列出变化大的，用来确认没有把本来清楚的字改坏。
import sys, os, glob
import numpy as np
from PIL import Image
new, old = sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else None
W = np.array([.2126, .7152, .0722])
def light(a): return ((a / 255.) ** 2.2) @ W + .05
def ratio(im, x, y, w, h):
    part = im[max(0, int(y - h / 2)):int(y + h / 2) + 1, max(0, int(x - w / 2)):int(x + w / 2) + 1].reshape(-1, 3)
    if len(part) < 20: return None
    back = light(np.median(part, axis=0)); ink = light(part.astype(float))
    # 取最亮和最暗各 2% 处，避开零星像素
    lo, hi = np.percentile(ink, 2), np.percentile(ink, 98)
    return max(hi / back, back / lo)
total = 0; worst = []; moved = []
for path in sorted(glob.glob(os.path.join(new, '*.txt'))):
    name = os.path.basename(path)[:-4]; png = path[:-4] + '.png'
    if not os.path.exists(png) or name in ('nav', 'rest'): continue
    im = np.asarray(Image.open(png).convert('RGB')); before = None
    if old and os.path.exists(os.path.join(old, name + '.png')): before = np.asarray(Image.open(os.path.join(old, name + '.png')).convert('RGB'))
    for row in set(open(path, encoding='utf-8').read().splitlines()):
        parts = row.split(' ', 4)
        if len(parts) < 5: continue
        x, y, w, h = map(float, parts[:4])
        if w < 6 or x + w / 2 > im.shape[1] or y + h / 2 > im.shape[0]: continue
        r = ratio(im, x, y, w, h)
        if r is None: continue
        total += 1
        if r < 2.2: worst.append((r, name, parts[4]))
        if before is not None and before.shape == im.shape:
            q = ratio(before, x, y, w, h)
            if q and abs(np.log(r / q)) > .25: moved.append((r / q, q, r, name, parts[4]))
print(f'量了 {total} 段文字，看不清的 {len(worst)} 段，变化大的 {len(moved)} 段')
for r, n, t in sorted(worst)[:25]: print(f'  看不清 {r:.1f}  {n}: {t[:40]}')
for d, q, r, n, t in sorted(moved)[:40]: print(f'  {"变差" if d < 1 else "变好"} {q:.1f} → {r:.1f}  {n}: {t[:40]}')
