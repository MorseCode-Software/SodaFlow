# For each control: where its answer to a new list and to a new selection comes. "in I(" is in the raise of the list.
import sys,re,collections
r=collections.OrderedDict(); skip=('user','C1','C2','C3','C4','C5','C6','C7','C8','C9','late','14','BeginInvoke','text box','editable box','a refusing')
L=open(sys.argv[1],encoding='utf8').read().split('\n'); k=s=None
for x in L:
    q=x.split('|')
    if len(q)==8 and not x.startswith(' '): k,s=q[1].strip(),q[2].strip()
    elif x.startswith('      6.1.1:') and s and 'user' not in s and not s.startswith(skip) and 'code clears' not in s:
        stack=[]; c=r.setdefault(k,collections.Counter())
        for t in x.split():
            if t in('I(','S(',"S'("): stack.append(t)
            elif t==')' and stack: stack.pop()
            elif t.startswith('w:'): c['in '+(stack[-1] if stack else 'no raise')]+=1
for k,c in r.items(): print('  ',k,dict(c))
