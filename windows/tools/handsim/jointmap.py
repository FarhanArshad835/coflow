"""Draws the hand of Hand.cs from above with every joint numbered, and how far each one goes. python jointmap.py out.html"""
import math, re, sys
src = open('Hand.cs', encoding='utf8').read(); every = [(n, int(a), int(b)) for n, a, b in re.findall(r'\("([a-z ]+)", (-?\d+), (-?\d+)\)', src[src.index('Every ='):src.index('];', src.index('Every ='))])]; assert len(every) == 21
Hs = 172.7 * .108 / 19.5; K = [None, (-2.5, 9.2), (-.4, 9.5), (1.5, 8.9), (3.2, 8.0)]; BONE = [(4.5, 3.3, 2.7), (4.3, 2.5, 2.2), (4.8, 2.9, 2.3), (4.5, 2.8, 2.3), (3.6, 2.1, 2.1)]; FAN = [0, 5, 0, -5, -11]
P = lambda x, y: (300 + x * 31, 560 - y * 31)
def chain(x, y, turn, bones):
    pts = [(x, y)]
    for b in bones: x -= math.sin(math.radians(turn)) * b; y += math.cos(math.radians(turn)) * b; pts.append((x, y))
    return pts
lines, dots = [], []
def bone(a, b, w): (x1, y1), (x2, y2) = P(*a), P(*b); lines.append(f'<line x1="{x1:.0f}" y1="{y1:.0f}" x2="{x2:.0f}" y2="{y2:.0f}" stroke-width="{w}"/>')
def dot(p, text, dx=0, dy=0, cls=''): x, y = P(*p); dots.append(f'<g class="{cls}"><circle cx="{x + dx:.0f}" cy="{y + dy:.0f}" r="{15 if len(text) > 2 else 13}"/><text x="{x + dx:.0f}" y="{y + dy + 4:.0f}">{text}</text></g>')
bone((0, 0), (0, -6), 58); fingers = {}
for f in range(1, 5):
    x, y = K[f][0] * Hs, K[f][1] * Hs; bone((x * .45, .9), (x, y), 58); pts = chain(x, y, FAN[f], [b * Hs for b in BONE[f]]); fingers[f] = pts
    for i in range(3): bone(pts[i], pts[i + 1], (30, 27, 24)[i])
thumb = chain(-1.9 * Hs, 2.2 * Hs, 48, [b * Hs * .92 for b in BONE[0]]); bone((-.6, .8), thumb[0], 52)
for i in range(3): bone(thumb[i], thumb[i + 1], (34, 30, 27)[i])
n = 5
for f in range(1, 5):
    p = fingers[f]; dot(p[0], str(n + 1), 0, 9); dot(p[0], str(n + 3), 0, -19, 'side'); dot(p[1], str(n + 2)); dot(p[2], '+', cls='tied'); n += 3
dot(thumb[0], '18', -9, 9, 'side'); dot(thumb[0], '19', 10, -14); dot(thumb[1], '20'); dot(thumb[2], '21'); dot((0, 0), '3', -17, 0, 'side'); dot((0, 0), '4', 17, 0); dot((0, -3.2), '5', 0, 0, 'turn'); dot((0, -5.3), '1', -17, 0, 'side'); dot((0, -5.3), '2', 17, 0)
WAY = {0: ('left', 'right'), 1: ('low', 'high'), 2: ('little finger side', 'thumb side'), 3: ('down', 'up'), 4: ('palm down', 'hand on its edge'), 17: ('away from the palm', 'across the palm')}
NAMES = ['Whole forearm, sideways', 'Whole forearm, up', 'Wrist, sideways', 'Wrist, up and down', 'Forearm, rolling'] + [f'{g}, {w}' for g in ('Index finger', 'Middle finger', 'Ring finger', 'Little finger') for w in ('knuckle', 'joint in the middle', 'spreading')] + ['Thumb, across the palm', 'Thumb, joint at the wrist', 'Thumb, joint in the middle', 'Thumb, last joint']
GROUPS = {0: 'Arm and wrist', 5: 'Index finger', 8: 'Middle finger', 11: 'Ring finger', 14: 'Little finger', 17: 'Thumb'}; rows = []; total = 0
for i, (_, a, b) in enumerate(every):
    if i in GROUPS: rows.append(f'<tr class="g"><th colspan="4">{GROUPS[i]}</th></tr>')
    if i < 5: lo, hi = WAY[i]
    elif i == 17: lo, hi = WAY[17]
    elif i > 17: lo, hi = 'stretched back' if a < 0 else 'straight', 'bent'
    else: lo, hi = [('stretched back', 'bent into a fist'), ('straight', 'bent'), ('little finger side', 'thumb side')][(i - 5) % 3]
    left, wide = (a + 80) / 180 * 100, (b - a) / 180 * 100; zero = 80 / 180 * 100
    rows.append(f'<tr><td class="no">{i + 1}</td><td>{NAMES[i]}<small>{lo} &harr; {hi}</small></td><td class="bar"><i style="left:{left:.1f}%;width:{wide:.1f}%"></i><b style="left:{zero:.1f}%"></b></td><td class="n">{a}&deg; to {b}&deg;<small>{b - a}&deg; in all</small></td></tr>')
open(sys.argv[1], 'w', encoding='utf8').write(f'''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Every joint and how far it goes</title><style>
:root{{color-scheme:light dark;--bg:light-dark(#fbf9f6,#191715);--ink:light-dark(#23201d,#ece7e1);--soft:light-dark(#6b645d,#a8a098);--line:light-dark(#e2dcd4,#38332f);--mark:light-dark(#b3491f,#e98a5c);--hand:light-dark(#ecdccd,#3b322b);--two:light-dark(#2f5f8a,#86b6df)}}
body{{margin:0;background:var(--bg);color:var(--ink);font:16px/1.45 "Segoe UI",system-ui,sans-serif}}main{{max-width:1240px;margin:auto;padding:28px 16px 60px}}h1{{font-size:28px;margin:0 0 6px}}p{{margin:0 0 10px;max-width:75ch;color:var(--soft)}}
.two{{display:grid;grid-template-columns:minmax(300px,5fr) minmax(340px,6fr);gap:28px;align-items:start}}@media(max-width:820px){{.two{{grid-template-columns:1fr}}}}svg{{width:100%;height:auto;position:sticky;top:12px}}svg line{{stroke:var(--hand);stroke-linecap:round}}
circle{{fill:var(--mark)}}svg text{{fill:var(--bg);font-size:13px;font-weight:700;text-anchor:middle}}.side circle{{fill:var(--two)}}.turn circle{{fill:var(--ink)}}.tied circle{{fill:none;stroke:var(--soft);stroke-width:1.5}}.tied text{{fill:var(--soft)}}
table{{border-collapse:collapse;width:100%;font-size:14.5px}}td,th{{text-align:left;padding:5px 10px 5px 0;border-bottom:1px solid var(--line)}}.g th{{padding-top:16px;font-size:15px}}small{{display:block;color:var(--soft);font-size:12.5px}}.no{{font-weight:700;width:26px}}.n{{white-space:nowrap;text-align:right;font-variant-numeric:tabular-nums}}
.bar{{position:relative;width:34%;min-width:110px}}.bar i{{position:absolute;top:50%;height:8px;margin-top:-4px;border-radius:4px;background:var(--mark)}}.bar b{{position:absolute;top:6px;bottom:6px;width:1px;background:var(--soft)}}.key{{display:flex;flex-wrap:wrap;gap:6px 18px;font-size:14px;color:var(--soft);margin:0 0 14px}}.key span::before{{content:"";display:inline-block;width:11px;height:11px;border-radius:50%;margin-right:6px;background:var(--c)}}
@page{{size:A4 portrait;margin:11mm 11mm 9mm}}@media print{{:root{{color-scheme:light;--bg:#fff}}*{{-webkit-print-color-adjust:exact;print-color-adjust:exact}}body{{font-size:11px}}main{{padding:0;max-width:none}}h1{{font-size:21px}}p{{max-width:none;margin-bottom:6px}}.key{{font-size:11px;margin-bottom:8px}}.two{{grid-template-columns:43% 1fr;gap:16px}}svg{{position:static}}table{{font-size:10.6px}}td,th{{padding:2.6px 6px 2.6px 0}}.g th{{font-size:11.5px;padding-top:8px}}small{{font-size:9px;line-height:1.25}}.bar{{min-width:80px;width:32%}}.bar i{{height:6px;margin-top:-3px}}.no{{width:18px}}tr{{break-inside:avoid}}}}
</style><main><h1>Every joint and how far it goes</h1><p>A right hand from above, palm down, as the simulator has it. 21 movements that each have a will of their own. The four marked + do not: the last joint of a finger follows the one before it, by about two thirds, because the same tendon pulls both.</p>
<div class="key"><span style="--c:var(--mark)">bends</span><span style="--c:var(--two)">moves sideways</span><span style="--c:var(--ink)">rolls</span></div><div class="two"><svg viewBox="-35 -95 560 860" role="img" aria-label="A right hand from above with its joints numbered 1 to 21">{"".join(lines)}{"".join(dots)}</svg>
<div><table><tbody>{"".join(rows)}</tbody></table><p style="margin-top:14px">The thin line in each bar is 0 degrees: straight. The wrist's limits are averages of 120 healthy adults. The others are usual values for an adult, not measured on you. A forearm can roll further, until the palm faces up; the simulator stops with the hand on its edge.</p></div></div></main></html>'''); print(len(rows) - 6, 'joints')
