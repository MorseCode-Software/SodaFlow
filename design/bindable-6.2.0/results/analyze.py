import sys, csv, random, statistics as st
from collections import defaultdict
rows = [l.rstrip('\n').split('\t') for l in open(sys.argv[1]) if l.strip()]
data = defaultdict(dict)   # (ctx, path) -> build -> {round: (ns, bytes)}
for r, ctx, b, path, ns, by in rows:
    data[(ctx, path)].setdefault(b, {})[int(r)] = (float(ns), int(by))
random.seed(1)
def ci(ratios):
    meds = []
    for _ in range(4000):
        s = [random.choice(ratios) for _ in ratios]
        meds.append(st.median(s))
    meds.sort()
    return meds[int(0.025*len(meds))], meds[int(0.975*len(meds))]
builds = sys.argv[2].split(',')
for ctx in ['nocopies', 'copies']:
    print(f'\n## context: {ctx}')
    print('| Path | 6.1.1 ns | B (base) | proto (design) | #615 c2138f0c | bytes 6.1.1 / base / design / #615 |')
    print('|---|---|---|---|---|---|')
    for (c, path), per in data.items():
        if c != ctx: continue
        v = per.get('v611', {})
        cells = []
        for b in builds:
            x = per.get(b, {})
            rs = sorted(set(v) & set(x))
            ratios = [x[k][0] / v[k][0] for k in rs]
            if not ratios: cells.append('-'); continue
            lo, hi = ci(ratios)
            m = st.median(ratios)
            mark = '**' if lo > 1 else ''
            cells.append(f'{mark}{m:.3f} ({lo:.3f} to {hi:.3f}){mark}')
        byts = ' / '.join(str(st.median([p[1] for p in per.get(b, {}).values()])) if per.get(b) else '-' for b in ['v611'] + builds)
        ns611 = st.median([p[0] for p in v.values()]) if v else 0
        print(f'| {path} | {ns611:.0f} | ' + ' | '.join(cells) + f' | {byts} |')
