"""Teaches the small network in HandSense.cs on hands from the simulator (handsim.exe export=...), on the graphics card.
python teach.py out.json seconds hidden test.bin lesson0.bin lesson1.bin ...   Each lesson file holds other people; test.bin holds people it never learns from."""
import copy, json, os, sys, time
import numpy as np, torch, torch.nn as nn

out, seconds, hidden, test, lessons = sys.argv[1], float(sys.argv[2]), int(sys.argv[3]), sys.argv[4], sys.argv[5:]
dev = 'cuda' if torch.cuda.is_available() else 'cpu'; torch.manual_seed(int(os.environ.get('SEED', 1))); torch.backends.cudnn.benchmark = True; LONG, SKIP, BATCH = 640, 24, 448; LOOSE = float(os.environ.get('LOOSE', 5))

def read(path):
    with open(path, 'rb') as f:
        people, count = np.fromfile(f, np.int32, 2); n = np.fromfile(f, np.int32, people); see = np.fromfile(f, np.float16, int(n.sum()) * count).reshape(-1, count); does = np.fromfile(f, np.uint8, int(n.sum()))
    return torch.from_numpy(see), torch.from_numpy(does), torch.from_numpy(np.concatenate([[0], np.cumsum(n)[:-1]])), torch.from_numpy(n.astype(np.int64)), int(count)

class Net(nn.Module):
    def __init__(s, inputs):
        super().__init__(); s.a = nn.Linear(inputs, hidden); s.g = nn.GRU(hidden, hidden, batch_first=True); s.o = nn.Linear(hidden, 3)
    def forward(s, x): return s.o(s.g(torch.tanh(s.a(x)))[0])

t0 = time.time(); files = [read(p) for p in lessons]; exam = read(test); inputs = exam[4]
some = files[0][0][::97].float(); mean, scale = some.mean(0), some.std(0).clamp(min=1e-3); # Only what every hand shows alike: the gap, the folds of the other fingers, the palm's proportions, movement and time. Where the joints lie is this
# simulator's drawing of a hand, and a network that sees it learns the drawing: perfect here, useless on another hand.
keep = [24, 27, 28, 29, 31, 32, 33, 34]; scale[[i for i in range(inputs) if i not in keep]] = 1e9
mean_, scale_ = mean.to(dev), scale.to(dev)
net = Net(inputs).to(dev); calm = copy.deepcopy(net).eval(); opt = torch.optim.AdamW(net.parameters(), lr=4e-3, weight_decay=1e-4); print(f'{dev}, {sum(len(f[1]) for f in files):,} pictures to learn from, {sum(p.numel() for p in net.parameters()):,} numbers in the network, loaded in {time.time() - t0:.0f} s', flush=True)

def batch(d, size, gen=None):
    see, does, start, n = d[:4]; who = torch.randint(len(n), (size,), device=see.device, generator=gen); at = start[who] + (torch.rand(size, device=see.device, generator=gen) * (n[who] - LONG)).long(); idx = at[:, None] + torch.arange(LONG, device=see.device)
    y = does[idx].long(); y[:, :SKIP] = 255; return (see[idx].float() - mean_) / scale_, y

def check():
    gen = torch.Generator(device=dev).manual_seed(5); hit = np.zeros((3, 40)); every = np.zeros((3, 40))
    with torch.no_grad(), torch.autocast(dev, enabled=False):
        p_all, y_all, loose_all = [], [], []
        for _ in range(12): x, y = batch(examd, 512, gen); p = calm(x).softmax(-1)[..., 1]; m = y != 255; loose_all.append(p[y == 3]); p_all.append(p[m]); y_all.append(y[m])
    p, y, soft = torch.cat(p_all), torch.cat(y_all), torch.cat(loose_all); pos, neg = p[y == 1], p[(y != 1) & (y != 3)]; q = torch.sort(neg, descending=True).values
    # At limits where 1 and 0.2 percent of all other pictures would pass for a pinch: how many pinched pictures pass too?
    return [f'{100 * (pos > q[int(len(q) * k)]).float().mean():.1f}%' for k in (0.01, 0.002)] + [f'{100 * (soft > q[int(len(q) * 0.002)]).float().mean():.1f}%']

examd = tuple(z.to(dev) for z in exam[:4]); weight = torch.tensor([1.0, 1.0, 1.0], device=dev); step, turn, shown = 0, 0, time.time(); began = time.time()
while time.time() - began < seconds:
    d = tuple(z.to(dev) for z in files[turn % len(files)][:4]); turn += 1
    for _ in range(150):
        part = min(1, (time.time() - began) / seconds); lr = 4e-3 * min(1, (step + 1) / 100) * (0.5 * (1 + np.cos(np.pi * part)) * 0.98 + 0.02)
        for g in opt.param_groups: g['lr'] = lr
        x, y = batch(d, BATCH); # Loose pinches are rare and easily given up for a better score elsewhere, but the owner makes them: each counts five times.
        loose = y == 3; w = torch.where(loose, LOOSE, 1.0) * (y != 255); y = torch.where(loose, 1, y); each = nn.functional.cross_entropy(net(x).flatten(0, 1), y.flatten(), ignore_index=255, label_smoothing=0.01, reduction='none'); loss = (each * w.flatten()).sum() / w.sum(); opt.zero_grad(); loss.backward(); nn.utils.clip_grad_norm_(net.parameters(), 1); opt.step(); step += 1
        # The network that is kept is the average of the last thousand steps: it does not jump about from one moment to the next.
        with torch.no_grad():
            for p, q in zip(calm.parameters(), net.parameters()): p.lerp_(q, max(0.001, 1 / (step + 1)))
    del d
    if time.time() - shown > 60 or time.time() - began >= seconds:
        shown = time.time(); a, b, l = check(); print(f'{time.time() - began:5.0f} s, {step} steps, {step * BATCH * LONG / 1e9:.2f} billion pictures, loss {loss.item():.4f}, finds {a} of pinched pictures at 1% false, {b} at 0.2%, loose ones {l}', flush=True)
        w = {k: [round(q, 6) for q in v.detach().cpu().float().flatten().tolist()] for k, v in calm.state_dict().items()}; f = open(out + '.part', 'w'); json.dump(dict(inputs=inputs, hidden=hidden, mean=mean.tolist(), scale=scale.tolist(), w=w), f); f.close(); os.replace(out + '.part', out)
print('TAUGHT', flush=True)
