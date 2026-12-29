"""Trains several small networks one after the other and examines each in the same way, on hands none of them learned from.
python study.py <folder for lessons, networks and results>      needs: handsim built (Release), Python with torch, a graphics card

A network may only refuse clicks. "moving" and "rest" are how sure it has to be to refuse one while the hand moves and while it rests.
The exam here uses simulated hands. Before a network is used, also run the hand tests in Coflow.Core.Tests with it (HandPointer.Second and
SecondSure) and replay real recordings: networks that looked best here refused the loose pinches people really make."""
import json, os, subprocess, sys, threading, time

here = os.path.dirname(os.path.abspath(__file__)); sim = os.path.join(here, 'bin', 'Release', 'net10.0', 'handsim.exe'); folder = os.path.abspath(sys.argv[1]); os.makedirs(folder, exist_ok=True)
PEOPLE, SECONDS = int(os.environ.get('PEOPLE', 2800)), os.environ.get('SECONDS', '900')
SURE = [(0.05, 0), (0.2, 0), (0.05, 0.005), (0.1, 0.01), (0.2, 0.02)]   # moving, rest
NETS = [('a', 40, 21, 5), ('b', 64, 22, 5), ('c', 40, 23, 10), ('d', 64, 24, 10), ('e', 40, 25, 5), ('f', 64, 26, 3)][:int(os.environ.get('NETS', 6))]   # name, cells, start, how many times a loose pinch counts

def say(x):
    print(x, flush=True)
    with open(os.path.join(folder, 'study.log'), 'a', encoding='utf8') as f: f.write(x + '\n')

def run(a, **more):
    o = subprocess.run(a, cwd=folder, stdin=subprocess.DEVNULL, capture_output=True, text=True, env=dict(os.environ, **more))
    if o.returncode: say('FAILED ' + ' '.join(map(str, a))[:200] + '\n' + o.stderr[-500:]); sys.exit(1)
    return o.stdout

lessons = [f'lesson{i}.bin' for i in range(5)]
for i, f in enumerate(lessons): run([sim, f'export={f}', f'people={PEOPLE}', f'first={14000000 + i * 10000}', 'hands=mix'])
run([sim, 'export=exam.bin', f'people={max(20, PEOPLE // 6)}', 'first=14900000', 'hands=mix'])

def exam(net):
    json.dump({'rules': {}, **{f'moving {a} rest {c}': dict(Agree=a, Alone=2, Clear=c) for a, c in SURE}}, open(os.path.join(folder, f'sets-{net}'), 'w'))
    # "flat" is a hand drawn in another way than the lessons: what only works on the lessons' drawing fails there.
    out = [f'== {hands}\n' + run([sim, f'sets=sets-{net}', f'people={max(40, PEOPLE * 2 // 7)}', 'first=7000000', f'hands={hands}', f'net={net}']) for hands in ('bones', 'flat', 'bent')]
    say(f'exam of {net}\n' + '\n'.join(out))

last = None
for name, cells, seed, loose in NETS:
    net = f'net-{name}.json'; say(f'=== {name}: {cells} cells, start {seed}, loose pinches count {loose} times, {time.strftime("%H:%M")}')
    say('  ' + ' | '.join(run([sys.executable, os.path.join(here, 'teach.py'), net, SECONDS, str(cells), 'exam.bin', *lessons], SEED=str(seed), LOOSE=str(loose)).strip().splitlines()[-2:])[:300])
    # The exam needs the processor, the next training the graphics card: both at once.
    if last: last.join()
    last = threading.Thread(target=exam, args=(net,)); last.start()
if last: last.join()
say('DONE')
