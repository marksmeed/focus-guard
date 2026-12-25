import json,sys,collections
d=json.load(open(sys.argv[1])); F=[f['name'] for f in d['shared']['frames']]
inc=collections.Counter(); tot=0; 
for p in d['profiles']:
    st=[];last=0;on=None
    for e in p['events']:
        t=e['at']
        if st:
            names=[F[x] for x in st]
            i=next((k for k,n in enumerate(names) if 'ProcessEnforcer.Scan' in n),None)
            if i is not None:
                dt=t-last; tot+=dt
                for n in set(names[i:]): inc[n]+=dt
        last=t
        if e['type']=='O': st.append(e['frame'])
        else: st.pop()
print('scan total ms',tot)
for n,v in inc.most_common(60): print(f"{100*v/tot:5.1f}% {n.replace('class ','')[:110]}")
