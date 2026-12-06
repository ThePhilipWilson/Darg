"""Where a test run's time went (WOR-0356): reads the .trx files tools/test.ps1 leaves in .shots/test-results
(unit.trx, integration.trx or integration-<n>.trx) and prints, for each, its wall time and the time in its tests,
then the slowest tests and classes.

  python tools/perf/test-profile.py [results folder ...] [--top 25]

With no folder, reads this repo's .shots/test-results. Several folders (other worktrees' runs) are summed by test.

  python tools/perf/test-profile.py --waits [.shots/integration ...] [--top 25]

Where each integration test's time went (WOR-0360): reads the profile.json every DargApp writes into its test's folder
(.shots/integration/<test>/) and splits each test into Start, waits on a condition (Until / Wait, by what was waited
for), Settles outside them and the rest (the test's own work and fixtures); with the run made under
DARG_TEST_PROFILE=1, also the git processes every test, fixture and the app started, by command.
"""
import sys, os, re, glob, xml.etree.ElementTree as ET
from collections import defaultdict
from datetime import datetime

NS = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}


def seconds(d):
    h, m, s = d.split(':')
    return int(h) * 3600 + int(m) * 60 + float(s)


def when(s):
    # 2026-12-06T12:44:01.1234567+00:00: cut the fraction to 6 digits for fromisoformat
    s = re.sub(r'(\.\d{6})\d+', r'\1', s)
    return datetime.fromisoformat(s)


def waits(argv, top):
    import json
    folders = argv or [os.path.join(os.path.dirname(__file__), '..', '..', '.shots', 'integration')]
    profs = []
    for folder in folders:
        for f in glob.glob(os.path.join(folder, '*', 'profile.json')):
            try:
                with open(f, encoding='utf-8') as fh:
                    profs.append(json.load(fh))
            except (OSError, ValueError):
                pass
    if not profs:
        print('No profile.json found (run the integration tests from this commit on).')
        return
    total = sum(p['ms'] for p in profs) / 1000
    start = sum(p['startMs'] for p in profs) / 1000
    wait = sum(p['waitMs'] for p in profs) / 1000
    settle = sum(p['settleMs'] for p in profs) / 1000
    print(f'{len(profs)} tests, {total:.1f} s from Make to Dispose')
    print(f'  Start            {start:8.1f} s  {100 * start / total:4.1f}%')
    print(f'  waits (Until)    {wait:8.1f} s  {100 * wait / total:4.1f}%')
    print(f'  Settle           {settle:8.1f} s  {100 * settle / total:4.1f}%')
    rest = total - start - wait - settle
    print(f'  the rest         {rest:8.1f} s  {100 * rest / total:4.1f}%  (the steps of the test itself and its fixtures)')
    gits = [p['git'] for p in profs if 'git' in p]
    if gits:
        ms = sum(g['ms'] for g in gits) / 1000
        n = sum(g['processes'] for g in gits)
        print(f'  git (overlaps all of the above) {n} processes, {ms:.1f} s of their own run time, over {len(gits)} traced tests')
        by = defaultdict(lambda: [0, 0.0])
        for g in gits:
            for k, v in g['commands'].items():
                by[k][0] += v['n']; by[k][1] += v['ms'] / 1000
        for k, (c, t) in sorted(by.items(), key=lambda kv: -kv[1][1])[:12]:
            print(f'      {k:16} {c:6} x {t:8.1f} s')
    claude = sum(max(0, p.get('claudeStarts', 0)) for p in profs)
    print(f'  fake claude: {claude} starts, {sum(max(0, p.get("claudeMessages", 0)) for p in profs)} messages')
    whats = defaultdict(lambda: [0, 0.0])
    for p in profs:
        for w in p['waits']:
            whats[w['what']][0] += w['n']; whats[w['what']][1] += w['ms'] / 1000
    print('\nlongest waits by what was waited for (summed):')
    for k, (c, t) in sorted(whats.items(), key=lambda kv: -kv[1][1])[:top]:
        print(f'  {t:7.1f} s  x{c:<3} {k[:110]}')
    print(f'\nslowest {top} tests: total = start + waits + settle + rest; git where traced')
    for p in sorted(profs, key=lambda p: -p['ms'])[:top]:
        rest = p['ms'] - p['startMs'] - p['waitMs'] - p['settleMs']
        g = p.get('git')
        gtxt = f'  git {g["processes"]:4}/{g["ms"] / 1000:5.1f} s' if g else ''
        print(f'  {p["ms"] / 1000:6.1f} = {p["startMs"] / 1000:5.1f} + {p["waitMs"] / 1000:5.1f} + {p["settleMs"] / 1000:4.1f} + {rest / 1000:5.1f}{gtxt}  {p["test"][:80]}')


def main(argv):
    top = 25
    if '--top' in argv:
        i = argv.index('--top'); top = int(argv[i + 1]); del argv[i:i + 2]
    if '--waits' in argv:
        argv.remove('--waits')
        return waits(argv, top)
    folders = argv or [os.path.join(os.path.dirname(__file__), '..', '..', '.shots', 'test-results')]
    tests = defaultdict(list)    # (suite, name) -> durations
    classes = defaultdict(float)
    outcomes = defaultdict(int)
    for folder in folders:
        for trx in sorted(glob.glob(os.path.join(folder, '*.trx'))):
            suite = 'unit' if os.path.basename(trx).startswith('unit') else 'integration'
            try:
                root = ET.parse(trx).getroot()
            except ET.ParseError:
                print(f'{trx}: unreadable (a run still writing it, or one that died)')
                continue
            times = root.find('t:Times', NS)
            wall = (when(times.get('finish')) - when(times.get('start'))).total_seconds()
            in_tests = 0.0
            n = 0
            for r in root.iter('{%s}UnitTestResult' % NS['t']):
                d = seconds(r.get('duration', '0:0:0'))
                name = r.get('testName')
                tests[(suite, name)].append(d)
                cls = re.sub(r'\(.*$', '', name).rsplit('.', 1)[0].rsplit('.', 1)[-1]
                classes[(suite, cls)] += d
                outcomes[(suite, r.get('outcome'))] += 1
                in_tests += d
                n += 1
            print(f'{trx}: {n} tests, wall {wall:7.1f} s, in tests {in_tests:7.1f} s')
    print()
    for (suite, outcome), c in sorted(outcomes.items()):
        print(f'{suite:12} {outcome:12} {c}')
    for suite in ('unit', 'integration'):
        rows = sorted(((sum(v) / len(v), k[1]) for k, v in tests.items() if k[0] == suite), reverse=True)
        if not rows:
            continue
        total = sum(r[0] for r in rows)
        print(f'\n== {suite}: {len(rows)} tests, {total:.1f} s in tests (mean per run) ==')
        print(f'slowest {top} tests:')
        for d, name in rows[:top]:
            print(f'  {d:7.2f} s  {name}')
        cl = sorted(((v, k[1]) for k, v in classes.items() if k[0] == suite), reverse=True)
        print(f'slowest {top} classes (summed over runs read):')
        for d, name in cl[:top]:
            print(f'  {d:7.1f} s  {name}')


if __name__ == '__main__':
    main(sys.argv[1:])
