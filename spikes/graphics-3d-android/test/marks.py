# marks.py clip.mp4 log.txt: does every recorded frame show the same tick in 2D and in 3D?
import subprocess, sys, re
clip, log = sys.argv[1:3]
m = re.findall(r'MARK 3D (\S+) (\S+) 2D (\S+) (\S+) aspect (\S+)', open(log).read())[-8:]
w, h = map(int, subprocess.check_output(['ffprobe','-v','error','-select_streams','v','-show_entries','stream=width,height','-of','csv=p=0',clip], text=True).strip().split(',')[:2])
asp = float(m[0][4]); shape = 1280/720
def to(x, y): return (0.5+(x-0.5)*shape/asp, y) if asp > shape else (x, 0.5+(y-0.5)*asp/shape)
three = [(round(float(a)*w), round(float(b)*h)) for a, b, *_ in m]
two = [tuple(round(v*s) for v, s in zip(to(float(c), float(d)), (w, h))) for _, _, c, d, _ in m]
over = [(x, round(to(0.5, 18/720)[1]*h)) for x, _ in two]
top = 0; high = h
top -= top % 2; high += high % 2
pipe = subprocess.Popen(['ffmpeg','-v','error','-i',clip,'-vf',f'crop={w}:{high}:0:{top},format=gray','-fps_mode','passthrough','-f','rawvideo','-'], stdout=subprocess.PIPE)
def read(buf, spots):
    n = 0
    for i, (x, y) in enumerate(spots):
        v = sum(buf[(y-top+dy)*w+x+dx] for dy in (-3,0,3) for dx in (-3,0,3))/9
        if v > 165: n |= 1 << i
        elif v > 90: return None
    return n
same = differ = unread = 0; seen = []; bad = []
while True:
    buf = pipe.stdout.read(w*high)
    if len(buf) < w*high: break
    a, b, c = read(buf, three), read(buf, two), read(buf, over)
    if None in (a, b, c): unread += 1; print('unreadable frame', same+differ+unread-1, a, b, c)
    elif a == b == c: same += 1; seen.append(a)
    else: differ += 1; bad.append((same+differ+unread-1, a, b, c))
steps = [(q-p) % 256 for p, q in zip(seen, seen[1:])]
print(f'{same} frames with the same tick in both layers, {differ} different {bad[:8]}, {unread} unreadable; ticks advance by', {s: steps.count(s) for s in sorted(set(steps))})
