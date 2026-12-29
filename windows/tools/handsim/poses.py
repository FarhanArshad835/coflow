"""Draws the hands of handsim.exe poses=... as the camera sees them. python poses.py poses.json out.html"""
import json, math, sys
d = json.load(open(sys.argv[1])); cells = []; W, H = 300, 330
CH = [[0, 1, 2, 3, 4], [5, 6, 7, 8], [9, 10, 11, 12], [13, 14, 15, 16], [17, 18, 19, 20]]; FILL = ['var(--thumb)', 'var(--index)', 'var(--hand)', 'var(--hand)', 'var(--hand)']; WIDE = [2.0, 1.75, 1.8, 1.7, 1.45]
for k, h in enumerate(d):
    p, z = h['points'], h['away']; near = lambda i: 914 / max(5, z[i])
    xs, ys = [q[0] for q in p], [q[1] for q in p]; cx, cy = (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2; s = min(1.15, 205 / max(1, max(xs) - min(xs), (max(ys) - min(ys)) * .92))
    X = lambda q: (W / 2 + (q[0] - cx) * s, 148 + (q[1] - cy) * s); parts = []
    e = X(h['elbow']); w = X(p[0]); l = math.hypot(e[0] - w[0], e[1] - w[1]) or 1; f = (w[0] + (e[0] - w[0]) / l * 75, w[1] + (e[1] - w[1]) / l * 75)
    def bar(a, b, wide, fill, away): parts.append((away, f'<path d="M{a[0]:.1f} {a[1]:.1f}L{b[0]:.1f} {b[1]:.1f}" stroke="var(--edge)" stroke-width="{wide + 3.4:.1f}"/><path d="M{a[0]:.1f} {a[1]:.1f}L{b[0]:.1f} {b[1]:.1f}" stroke="{fill}" stroke-width="{wide:.1f}"/>'))
    bar(w, f, 4.6 * near(0) * s, 'var(--hand)', max(z) + 9)
    poly = ' '.join(f'{X(p[i])[0]:.1f},{X(p[i])[1]:.1f}' for i in (0, 1, 5, 9, 13, 17)); r = 1.9 * near(0) * s
    parts.append((sum(z[i] for i in (0, 5, 9, 13, 17)) / 5 + .4, f'<polygon points="{poly}" fill="var(--edge)" stroke="var(--edge)" stroke-width="{r + 3.4:.1f}"/><polygon points="{poly}" fill="var(--hand)" stroke="var(--hand)" stroke-width="{r:.1f}"/>'))
    for c, chain in enumerate(CH):
        for a, b in zip(chain, chain[1:]):
            if a == 0: continue
            bar(X(p[a]), X(p[b]), WIDE[c] * (near(a) + near(b)) / 2 * s, FILL[c], (z[a] + z[b]) / 2)
    body = ''.join(x for _, x in sorted(parts, key=lambda q: -q[0])); clicked = [x for x in h['did'] if x != 'Wheel']; fair = h['least'] <= 0
    state = ('touches: a click is right' if fair else '<tspan class="bad">clicked, but should not</tspan>') if clicked else ('scrolled' if h['did'] else 'no click, right')
    cells.append(f'<svg viewBox="0 0 {W} {H}"><defs><clipPath id="c{k}"><rect width="{W}" height="282"/></clipPath></defs><g clip-path="url(#c{k})" fill="none" stroke-linecap="round" stroke-linejoin="round">{body}</g><text x="{W / 2}" y="302" class="no">Position {h["number"]:,}</text><text x="{W / 2}" y="321">{"thumb and finger touch" if h["gap"] <= 0 else f"{h["gap"]:.1f} cm apart"} &#183; {state}</text></svg>')
open(sys.argv[2], 'w', encoding='utf8').write(f'''<!doctype html><meta charset="utf-8"><title>Hand positions</title><style>:root{{--hand:#e6cdb8;--thumb:#d9793f;--index:#3f7fb5;--edge:#6b4f3d}}body{{margin:0;background:#fbf9f6;color:#23201d;font:15px/1.4 "Segoe UI",sans-serif;padding:26px 24px;width:1552px;box-sizing:border-box}}h1{{font-size:27px;margin:0 0 4px}}p{{margin:0 0 16px;color:#6b645d;font-size:16px}}main{{display:grid;grid-template-columns:repeat(5,1fr);gap:12px}}svg{{background:#fff;border:1px solid #e2dcd4;border-radius:8px;width:100%}}text{{text-anchor:middle;font-size:13px;fill:#6b645d}}.no{{font-size:14.5px;font-weight:700;fill:#23201d}}.bad{{fill:#b3261e;font-weight:700}}b.t{{color:#c0622b}}b.i{{color:#2f6ea3}}</style><h1>{len(d)} of the 268 million hand positions</h1><p>Evenly picked from the sequence, as the camera sees a hand that is held up. All 21 joints have moved. <b class="t">Thumb</b> and <b class="i">index finger</b> are coloured: only when those two touch may Coflow click.</p><main>{"".join(cells)}</main>''')
