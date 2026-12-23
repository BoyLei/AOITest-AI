#!/usr/bin/env python3
"""Independent narrow-phase fixtures, not the product or an implementation benchmark."""
import argparse,itertools,json,sys
R=(-8.,0.,-8.,8.,4.,8.)
def box(x,y,z,dx=.25,dy=.25,dz=.25):
    return [x-dx,y-dy,z-dz,x+dx,y+dy,z+dz]
def intersects(b,r):
    return all(not (b[i+3]<r[i] or r[i+3]<b[i]) for i in range(3))
def circle(b): # sphere vs axis-aligned body, radius 2 in units
    return sum((max(b[i]-c,0,c-b[i+3]))**2 for i,c in enumerate([0,2,0]))<=4
def add(rows,name,b,keys,r=R,shape='rect',proof=True,layer='fine',frame=0,obs=0):
    # 'candidate' means preselected by the unchanged legacy history; not an active-region prediction.
    rows.append(dict(case=name,frame=frame,observer=obs,actual=list(b),cells=keys,view=list(r),shape=shape,proof=proof,layer=layer))
def fixtures():
    v=[]
    for s,x,z in [('neg',-4,-4),('pos',4,4)]:
        add(v,'full-'+s,box(x,2,z),[[-1,-1]] if x<0 else [[0,0]])
    add(v,'out',box(20,2,4),[[2,0]])
    add(v,'one-full-but-body-in-other',box(12,2,4),[[0,0],[1,0]])
    add(v,'one-full-body-in-view',box(7.6,2,4),[[0,0],[1,0]])
    add(v,'center-out-front-touches',box(8.25,2,4),[[0,0],[1,0]])
    add(v,'center-out-front-crosses',box(8.1,2,4),[[0,0],[1,0]])
    add(v,'touching-outside-cell-contact-only',box(8,2,4,0,.2,.2),[[1,0]])
    add(v,'all-full-y-out',box(4,6,4),[[0,0]])
    add(v,'all-full-y-touches',box(4,4.25,4),[[0,0]])
    add(v,'same-slot-resize',box(4,5.5,4,.25,1.5,.25),[[0,0]],frame=1)
    add(v,'empty-members',box(4,2,4),[],proof=False)
    add(v,'unverified-partial-members',box(12,2,4),[[0,0]],proof=False)
    add(v,'sparse-diagonal-missing-corner',box(12,2,12),[[0,0],[1,1]],proof=False)
    add(v,'large-proxy',box(9,2,4,16,1,16),[],proof=False,layer='large')
    add(v,'coarse-v-fine',box(20,2,20),[[0,0]],layer='coarse')
    add(v,'transparent-unknown-predicate',box(4,2,4),[[0,0]],shape='always-false')
    add(v,'arbitrary-predicate-not-rect',box(12,8,12),[[1,1]],shape='always-true')
    add(v,'custom-sphere-corner',box(1.85,2,1.85),[[0,0]],shape='sphere')
    add(v,'custom-sphere-true',box(.75,2,.75),[[0,0]],shape='sphere')
    for obs,shift in [(0,0),(1,.5)]:
        add(v,'two-observers',box(-7.875,2,4,.125,.1,.25),[[-1,0]],r=(-8+shift,0,-8,8+shift,4,8),obs=obs)
    for fr,edge in [(0,7.75),(1,7.875)]:
        add(v,'same-quantized-view-moved',box(7.9375,2,4,.0625,.125,.25),[[0,0]],r=(0,0,0,edge,4,8),frame=fr)
    for i,x in enumerate([-8.125,-8.,-7.875,7.875,8.,8.125]):
        add(v,'neg-and-pos-closed-planes',box(x,2,4,0,0,.125),[[-2,0],[-1,0],[0,0],[1,0]],frame=i)
    return v
def geometry(row):  # 3D body exact, never samples just the center; independent of grid shortcut
    return {'rect':lambda:intersects(row['actual'],row['view']), 'always-false':lambda:False,
            'always-true':lambda:True,'sphere':lambda:circle(row['actual'])}[row['shape']]()
def classifier(d):
    if d['shape']!='rect' or not d['proof'] or not d['cells'] or d['layer']=='large': return 'fallback'
    lo,_,z,hi,__,w=d['view']; size={'fine':8,'coarse':32}[d['layer']]
    boxset=[(a*size,b*size,(a+1)*size,(b+1)*size) for a,b in d['cells']]
    if all(lo<=a and hi>=c and z<=b and w>=e for a,b,c,e in boxset): return 'full'
    if all(c<lo or a>hi or e<z or b>w for a,b,c,e in boxset): return 'out'
    return 'mixed'
def key(r):return (r['case'],r['frame'],r['observer'])
def check_trace(rows,src):
    # Input: product adapter reports classification route and visible for an admitted candidate.
    actual={}
    for line in src:
        q=json.loads(line); k=key(q)
        if k in actual: raise ValueError(('duplicate-row', k))
        actual[k]=q
    if set(actual)!=set(map(key,rows)):raise ValueError(('missing-or-extra',set(map(key,rows))^set(actual)))
    for row in rows:
        a=actual[key(row)]; want=geometry(row); cl=classifier(row)
        if type(a['visible']) is not bool or a['visible']!=want:raise ValueError(('visibility',key(row),want,a))
        if a['route'] not in ('exact','full','out') or (a['route']!='exact' and a['route']!=cl):raise ValueError(('invalid-fastpath',key(row),cl,a))
def selfcheck():
    x=fixtures(); assert len({key(r) for r in x})==len(x)
    expected=[True,True,False,False,True,True,True,True,False,True,True,True,False,False,True,False,False,True,False,True,True,False,False,True,False,True,True,True,True,False]
    assert [geometry(r) for r in x]==expected
    # Self-detection of real observable failure classes, not a product test.
    fake=[dict(case=r['case'],frame=r['frame'],observer=r['observer'],visible=geometry(r),route='exact') for r in x]
    check_trace(x,map(json.dumps,fake))
    for i,bad in [(3,{'visible':True}), (7,{'visible':False}),(8,{'visible':True}),(12,{'route':'full'}),(16,{'route':'full'}),(21,{'visible':True}),(23,{'visible':False})]:
        clone=fake.copy();clone[i]=dict(fake[i],**bad)
        try:check_trace(x,map(json.dumps,clone))
        except ValueError:pass
        else:raise AssertionError(('mutant-escaped',i))
    return len(x)
if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('--emit',action='store_true');p.add_argument('--check');a=p.parse_args()
    count=selfcheck()
    if a.emit:
        for row in fixtures(): print(json.dumps(row,separators=(',',':')))
    elif a.check:
        with open(a.check) as f:check_trace(fixtures(),f)
        print('trace PASS',count)
    else:print('Independent oracle self-check:',count,'fixed rows; 7 deliberate wrong results rejected; product NOT run')
