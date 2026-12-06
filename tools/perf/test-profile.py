"""Where a test run's time went (WOR-0356): reads the .trx files tools/test.ps1 leaves in .shots/test-results
(unit.trx, integration.trx or integration-<n>.trx) and prints, for each, its wall time and the time in its tests,
then the slowest tests and classes.

  python tools/perf/test-profile.py [results folder ...] [--top 25]

With no folder, reads this repo's .shots/test-results. Several folders (other worktrees' runs) are summed by test.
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


def main(argv):
    top = 25
    if '--top' in argv:
        i = argv.index('--top'); top = int(argv[i + 1]); del argv[i:i + 2]
    folders = argv or [os.path.join(os.path.dirname(__file__), '..', '..', '.shots', 'test-results')]
    tests = defaultdict(list)    # (suite, name) -> durations
    classes = defaultdict(float)
    outcomes = defaultdict(int)
    for folder in folders:
        for trx in sorted(glob.glob(os.path.join(folder, '*.trx'))):
            suite = 'unit' if os.path.basename(trx).startswith('unit') else 'integration'
            root = ET.parse(trx).getroot()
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
