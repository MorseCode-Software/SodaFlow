import sys, statistics as st
from collections import defaultdict
data=defaultdict(dict)
for l in open(sys.argv[1]):
    r,c,b,p,ns,by=l.rstrip('\n').split('\t')
    data[(c,p)].setdefault(b,{})[int(r)]=(float(ns),int(by))
builds=sys.argv[2].split(',')
for c in ['nocopies','copies']:
    print('##',c)
    for (cc,p),per in data.items():
        if cc!=c: continue
        v=per['v611']; out=[]
        for b in builds:
            x=per.get(b,{}); rs=sorted(set(v)&set(x))
            rat=[x[k][0]/v[k][0] for k in rs]
            q=st.quantiles(rat,n=4)
            out.append(f"{b}: {st.median(rat):.3f} [IQR {q[0]:.3f}-{q[2]:.3f}] faster in {sum(1 for t in rat if t<1)}/{len(rat)}")
        print(f"{p:40s} 6.1.1 {st.median([t[0] for t in v.values()]):.0f}ns | "+' | '.join(out))
