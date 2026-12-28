import sys, statistics as st
from collections import defaultdict
# Per process (round, ctx, build): drop a process whose one-way update is more than 15% above the best of all.
files=sys.argv[1].split(','); builds=sys.argv[2].split(',')
for f in files:
    rows=[l.rstrip('\n').split('\t') for l in open(f) if l.strip()]
    proc=defaultdict(dict)
    for r,c,b,p,ns,by in rows: proc[(r,c,b)][p]=float(ns)
    best=defaultdict(lambda: 1e9)
    for (r,c,b),d in proc.items():
        best[c]=min(best[c], d.get('one-way update',1e9))
    keep={k for k,d in proc.items() if d.get('one-way update',1e9) <= best[k[1]]*1.15}
    print(f'### {f.split("/")[-1]}: kept {len(keep)} of {len(proc)} processes')
    for c in ['nocopies','copies']:
        paths=[p for p in next(iter(proc.values())).keys()]
        for p in paths:
            vals={b:[proc[k][p] for k in keep if k[1]==c and k[2]==b and p in proc[k]] for b in ['v611']+builds}
            if not vals['v611']: continue
            base=st.median(vals['v611'])
            out=' | '.join(f"{b} {st.median(vals[b])/base:.3f} (n={len(vals[b])})" for b in builds if vals[b])
            print(f'{c:8s} {p:40s} 6.1.1 {base:.0f} ns (n={len(vals["v611"])}) | {out}')
