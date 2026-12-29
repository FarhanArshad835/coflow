"""Makes one page of everything that went wrong: python page.py out.html part0.json part1.json ... (what handsim.exe map=... wrote)."""
import html, json, sys

DID = {'Click': 'Click on a button', 'Unknown': 'Click where the app does not say what is there', 'Tap': 'Very quick tap', 'Double': 'Double click', 'Right': 'Hold for a right-click', 'Drag': 'Drag and drop', 'Scroll': 'Scroll with two fingers',
       'Relax': 'The hand relaxes', 'Hover': 'Fingers rest nearly closed', 'Fist': 'Fist to re-centre the hand', 'Wave': 'The hand waves', 'Leave': 'The hand leaves the picture and comes back', 'Tilt': 'The hand tilts', 'Talk': 'Talking with the hands', 'Steer': 'Moving the pointer'}
WHY = {'gap': 'the pinch looked too weak', 'never near enough': 'the fingers never measured as touching', 'edge': 'a fingertip was outside the picture', 'other fingers': 'the other fingers curled, taken for a fist', 'folding': 'the other fingers were folding, taken for a fist',
       'wobble': 'too soon after the click before', 'no pointer': 'the hand had lost the pointer'}
WHAT = {'missed': 'Nothing happened', 'heard, then nothing': 'It sounded, then nothing happened', 'heard, not clicked': 'It sounded, but did not click', 'clicked twice': 'It clicked twice', 'menu instead': 'A right-click menu opened instead', 'wrong button': 'It clicked the button beside it', 'beside': 'It clicked just beside it',
        'dragged': 'It dragged instead', 'only one': 'Only one click arrived', 'two single clicks, apart': 'Two clicks, but not on the same spot', 'two single clicks, too slow': 'Two clicks, too far apart in time', 'three': 'Three clicks', 'menu and click': 'The menu opened and it clicked too', 'click instead': 'It clicked instead of opening the menu', 'two menus': 'The menu opened twice',
        'dropped on the way': 'It was dropped on the way', 'dropped beside': 'It was dropped beside the target', 'clicked instead': 'It clicked instead of dragging', 'clicked after': 'It dragged, and then clicked once more', 'took nothing': 'It took hold of nothing', 'never let go': 'It never let go', 'did not scroll': 'It did not scroll', 'scrolled the other way': 'It scrolled the other way',
        'clicked': 'It clicked by itself', 'opened a menu': 'It opened a right-click menu by itself', 'scrolled': 'It scrolled by itself', 'clicked while steering': 'It clicked by itself', 'did not get there': 'The pointer did not get to the target', 'no pointer': 'The hand did not get the pointer', 'pointer lost': 'The hand lost the pointer at the target'}
KIND = {1: ('You did something, and it did not come out right', 'Share of every time somebody did this.'), 2: ('Something happened that you did not do', 'Share of every time a hand did this and meant nothing by it. For moving the pointer: share of all things done.'), 3: ('The pointer did not go where you wanted', 'Share of all things done.')}

def words(what):
    head, _, tail = what.partition(': '); return WHAT.get(what) or WHAT.get(head, head) + (': ' + WHY.get(tail, tail) if tail else '')

def merge(files):
    a = None
    for f in files:
        d = json.load(open(f, encoding='utf8'))
        if a is None: a = d; a['fail'] = {(x['did'], x['what']): x for x in d['failures']}; continue
        for k in ('things', 'pictures', 'people', 'seconds'): a[k] += d[k]
        for k, v in d['did'].items(): a['did'][k] += v
        for x in d['failures']:
            y = a['fail'].get((x['did'], x['what']))
            if y: y['n'] += x['n']; y['cost'] += x['cost']
            else: a['fail'][(x['did'], x['what'])] = x
        for c, e in zip(a['conditions'], d['conditions']):
            c['counts'] = [[p + q for p, q in zip(r, s)] for r, s in zip(c['counts'], e['counts'])]
    return a

def share(v): return f'{v:.1f}%' if v >= 1 else f'{v:.2f}%' if v >= 0.01 else f'{v:.4f}%'
def big(n): return f'{n / 1e9:.2f} billion' if n >= 1e9 else f'{n / 1e6:.0f} million' if n >= 1e7 else f'{n / 1e6:.1f} million'

def main(out, files):
    d = merge(files); things = d['things']; fails = sorted(d['fail'].values(), key=lambda x: -x['cost']); cost = sum(x['cost'] for x in fails); e = html.escape; body = []
    wrong = sum(x['n'] for x in fails)
    for kind, (title, note) in KIND.items():
        rows = [x for x in fails if x['kind'] == kind]; top = max((x['cost'] for x in rows), default=1); body.append(f'<h2>{title}</h2><p>{note}</p><div class="scroll"><table><thead><tr><th>What the hand did</th><th>What went wrong</th><th class="n">How often</th><th class="n">Times</th><th>Weight</th></tr></thead><tbody>')
        for x in rows:
            base = things if x['did'] == 'Steer' else d['did'][x['did']]
            body.append(f'<tr><td>{e(DID[x["did"]])}</td><td>{e(words(x["what"]))}</td><td class="n">{share(100 * x["n"] / max(1, base))}</td><td class="n">{x["n"]:,}</td><td><i style="width:{max(1, 100 * x["cost"] / top):.0f}%" title="{100 * x["cost"] / cost:.1f}% of all the trouble"></i></td></tr>')
        body.append('</tbody></table></div>')
    body.append('<h2>Where it goes wrong</h2><p>The darker, the more often. For each: things that did not come out right, things that happened by themselves, and a pointer that did not arrive, all in percent.</p>')
    for c in d['conditions']:
        ed = c['edges']; labels = ['below ' + f'{ed[0]:g}'] + [f'{a:g} to {b:g}' for a, b in zip(ed, ed[1:])] + ['above ' + f'{ed[-1]:g}']; name = c['name']
        if ': 0 ' in name: name, _, two = name.partition(': '); labels = [q.strip()[2:] for q in two.split(',')]
        cells = [(l, [100 * r[1] / max(1, r[4]), 100 * r[2] / max(1, r[4] + r[5]), 100 * r[3] / max(1, r[4])], r[4] + r[5]) for l, r in zip(labels, c['counts'])]; cells = [q for q in cells if q[2] > things / 5000]
        body.append(f'<h3>{e(name[0].upper() + name[1:])}</h3><div class="scroll"><table class="map"><thead><tr><th></th>' + ''.join(f'<th>{e(l)}</th>' for l, _, _ in cells) + '</tr></thead><tbody>')
        for k, what in enumerate(('Not done right', 'By itself', 'Pointer')):
            most = max(max(q[1][k] for q in cells), 0.01); body.append(f'<tr><th>{what}</th>' + ''.join(f'<td style="--k:{q[1][k] / most * 62:.0f}%">{q[1][k]:.1f}</td>' for q in cells) + '</tr>')
        body.append('</tbody></table></div>')
    open(out, 'w', encoding='utf8').write(f'''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Coflow hand mouse: every way it goes wrong</title><style>
:root{{color-scheme:light dark;--bg:light-dark(#fbf9f6,#191715);--ink:light-dark(#23201d,#ece7e1);--soft:light-dark(#6b645d,#a8a098);--line:light-dark(#e2dcd4,#38332f);--mark:light-dark(#b3491f,#e98a5c)}}
body{{margin:0;background:var(--bg);color:var(--ink);font:16px/1.5 "Segoe UI",system-ui,sans-serif}}main{{max-width:1080px;margin:auto;padding:32px 16px 80px}}h1{{font-size:30px;line-height:1.15;margin:0 0 8px}}h2{{font-size:21px;margin:44px 0 4px}}h3{{font-size:16px;margin:24px 0 6px}}p{{margin:0 0 12px;max-width:70ch;color:var(--soft)}}
.scroll{{overflow-x:auto}}table{{border-collapse:collapse;width:100%;font-size:14.5px}}th,td{{text-align:left;padding:6px 14px 6px 0;border-bottom:1px solid var(--line);vertical-align:middle}}th{{font-weight:600}}.n{{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}}td:last-child{{min-width:120px}}i{{display:block;height:8px;border-radius:0 4px 4px 0;background:var(--mark)}}
.map td,.map thead th{{text-align:center;padding:6px 8px;min-width:58px;font-variant-numeric:tabular-nums}}.map td{{background:color-mix(in oklab,var(--mark) var(--k),var(--bg));border:2px solid var(--bg)}}.map tbody th{{white-space:nowrap;font-weight:400}}
</style><main><h1>Coflow hand mouse: every way it goes wrong</h1><p>{big(things)} things done by {d["people"]:,} simulated people, seen in {big(d["pictures"])} camera pictures, from every angle. {100 - 100 * wrong / things:.2f}% came out right, {len(fails)} different things went wrong. Simulated hands, not a real one: the order and the causes say more than the exact shares.</p>{"".join(body)}</main></html>'''); print(f'{out}: {things:,} things, {len(fails)} kinds')

if __name__ == '__main__': main(sys.argv[1], sys.argv[2:])
