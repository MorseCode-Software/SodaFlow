import sys,collections
# Rows where the pair differs, compact: one line for each scenario, with the kinds.
def rows(p):
    L=open(p,encoding='utf8').read().split('\n'); r=[]
    for i,x in enumerate(L):
        q=x.split('|')
        if len(q)==8 and not x.startswith(' '): r.append((q[1].strip(),q[2].strip(),q[3].strip(),q[4].strip()[6:],(q[5].strip()[5:],q[6].strip()[7:],q[7].strip()[9:]),L[i+1][13:] if i+1<len(L) else '',L[i+2][13:] if i+2<len(L) else ''))
    return r
d=collections.OrderedDict()
for k,s,_,a,b,l1,l2 in rows(sys.argv[1]): d.setdefault(s,collections.OrderedDict()).setdefault((a,b),[]).append(k)
full=len(sys.argv)>2
for s,g in d.items():
    if not full and all(a==b[0]==b[1]==b[2] for a,b in g): continue
    print('*',s)
    for (a,(b,c,e)),k in g.items():
        if a==b==c==e: print('     all:',a,'  ['+', '.join(k)+']')
        else: print('     6.1.1:',a,'| pair:','same' if b==a else b,'| narrow:','same' if c==a else c,'| all in raise:','same' if e==a else e,'  ['+', '.join(k)+']')
