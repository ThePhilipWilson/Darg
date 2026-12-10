# What Darg's own process costs as more agents work (WOR-0314): reads an instance's perf.log (a line a minute:
# CPU, GC, UI held, every counted section) and agents.log (a line per step of every agent session), counts the
# agents that did anything in each perf minute, and sums the minutes by that count (0, 1, 2-3, 4-6, 7-10, 11+):
# Darg's CPU, GC pause, UI held, and each section's time and calls per minute. So it answers "what does Darg do
# more of with 10 agents than with 1", from real use rather than a test.
#   python tools/perf/by-agents.py                                  # %APPDATA%/Darg/home
#   python tools/perf/by-agents.py --home .shots/perf-home --top 25 --since "2026-12-04 00:00"
# perf.log keeps only each minute's 15 busiest sections ("+n more"), so a rare small section is undercounted.
import argparse, collections, datetime as dt, os, re, sys

ap = argparse.ArgumentParser()
ap.add_argument('--home', default=os.path.join(os.environ.get('APPDATA', ''), 'Darg', 'home'))
ap.add_argument('--top', type=int, default=20)
ap.add_argument('--since')
a = ap.parse_args()
since = dt.datetime.strptime(a.since, '%Y-%m-%d %H:%M') if a.since else None

def lines(name):
    import glob; stem = name[:-4]
    for n in [os.path.basename(x) for x in sorted(glob.glob(os.path.join(a.home, stem + '.old.log')) + glob.glob(os.path.join(a.home, stem + '.*.old.log')))] + [name]:
        p = os.path.join(a.home, n)
        if os.path.exists(p):
            with open(p, encoding='utf-8', errors='replace') as f:
                yield from f

# agent activity: id -> sorted times
act = collections.defaultdict(list)
# steps worth counting per minute: (time, kind, seconds); a Haiku pick is a whole claude -p process of its own
steps = []
pick = re.compile(r'model pick end \(([\d.]+) s\) · [^:]+: Haiku')
for l in lines('agents.log'):
    m = re.match(r'(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\.\d+ (\S+) ', l)
    if m:
        t0 = dt.datetime.strptime(m.group(1), '%Y-%m-%d %H:%M:%S')
        act[m.group(2)].append(t0)
        p = pick.search(l)
        if p:
            steps.append((t0, 'haiku', float(p.group(1))))
        elif '· turn end (' in l:
            steps.append((t0, 'turn', 0.0))
        elif '· process start (' in l:
            steps.append((t0, 'start', 0.0))
steps.sort()
stimes = [s[0] for s in steps]
events = sorted((t, i) for i, ts in act.items() for t in ts)

sec = re.compile(r'^(.*?)(?: (\d+) ms)? \(x(\d+)\)$')
perf = re.compile(r'^(\S+ \S+) perf (\d+) s · CPU ([\d.]+) cores · (\d+) MB working set, (\d+) MB GC heap, (\d+) gen2 · GC paused (\d+) ms · pool (\d+) threads, (\d+) queued · (.*)$')
buckets = [(0, 0, '0'), (1, 1, '1'), (2, 3, '2-3'), (4, 6, '4-6'), (7, 10, '7-10'), (11, 999, '11+')]
B = {b[2]: dict(min=0, cpu=0.0, ws=0, gc=0, held=0.0, haiku=0, haikus=0.0, turn=0, start=0, sec=collections.Counter(), calls=collections.Counter()) for b in buckets}
import bisect
times = [e[0] for e in events]
for l in lines('perf.log'):
    m = perf.match(l.strip())
    if not m:
        continue
    end = dt.datetime.strptime(m.group(1), '%Y-%m-%d %H:%M:%S')
    if since and end < since:
        continue
    span = int(m.group(2))
    start = end - dt.timedelta(seconds=span)
    lo, hi = bisect.bisect_left(times, start), bisect.bisect_right(times, end)
    n = len({events[k][1] for k in range(lo, hi)})
    name = next(b[2] for b in buckets if b[0] <= n <= b[1])
    b = B[name]
    mins = span / 60
    b['min'] += mins
    b['cpu'] += float(m.group(3)) * mins
    b['ws'] += int(m.group(4)) * mins
    b['gc'] += int(m.group(7))
    for k in range(bisect.bisect_left(stimes, start), bisect.bisect_right(stimes, end)):
        _, kind, s = steps[k]
        b[kind] += 1
        if kind == 'haiku':
            b['haikus'] += s
    rest = m.group(10)
    h = re.match(r'UI held ([\d.]+) s', rest)
    if h:
        b['held'] += float(h.group(1))
    body = rest.split(' · ', 1)[1] if ' · ' in rest else ''
    for part in body.split(', '):
        s = sec.match(part.strip())
        if s:
            b['sec'][s.group(1)] += int(s.group(2) or 0)
            b['calls'][s.group(1)] += int(s.group(3))

print(f"{'agents':>7} {'minutes':>8} {'CPU cores':>9} {'WS MB':>6} {'GC ms/min':>9} {'UI held s/min':>13} {'starts/min':>10} {'turn ends/min':>13} {'Haiku picks/min':>15} {'Haiku s/min':>11}")
for _, _, k in buckets:
    b = B[k]
    if b['min'] == 0:
        continue
    m = b['min']
    print(f"{k:>7} {m:8.0f} {b['cpu']/m:9.2f} {b['ws']/m:6.0f} {b['gc']/m:9.0f} {b['held']/m:13.2f} {b['start']/m:10.2f} {b['turn']/m:13.2f} {b['haiku']/m:15.2f} {b['haikus']/m:11.1f}")
print()
names = collections.Counter()
for k in B:
    for s, v in B[k]['sec'].items():
        names[s] += v
    for s, v in B[k]['calls'].items():
        names[s] += 0
top = [s for s, _ in names.most_common(a.top)]
for s, _ in sorted(((s, sum(B[k]['calls'][s] for k in B)) for s in names), key=lambda x: -x[1])[:a.top]:
    if s not in top:
        top.append(s)
show = [k for _, _, k in buckets if B[k]['min'] > 0]
print('per minute: ms of UI/section time / calls')
print(f"{'section':<34}" + ''.join(f'{k:>16}' for k in show))
for s in top:
    print(f'{s[:34]:<34}' + ''.join(f"{B[k]['sec'][s]/B[k]['min']:8.0f}/{B[k]['calls'][s]/B[k]['min']:<7.1f}" for k in show))
