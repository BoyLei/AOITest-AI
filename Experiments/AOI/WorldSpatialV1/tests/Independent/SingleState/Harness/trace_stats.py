"""Summarize actual T367 and T400 behavior without treating a common miss as a pass.

Usage: python trace_stats.py RUN_DIR OUTPUT.csv
RUN_DIR contains the trace driver's raw.jsonl and frames.jsonl. Frame hooks end at
dispatch.before. Callback counts are taken from raw events, never from the hook segment.
Exit codes: 1 = semantic mismatch, 2 = incomplete evidence, 0 = no mismatch.
"""
from collections import Counter
import csv
import hashlib
import json
from pathlib import Path
import struct
import sys

def rows(path):
    return [json.loads(line) for line in path.read_text('utf8').splitlines()]

def number(bits):
    return struct.unpack('>d', bytes.fromhex(bits[2:]))[0]

def membership(cells):
    return sorted(cell['X'] for cell in cells if cell['Layer']=='Coarse' and cell['Z']==0)

def main(run, output):
    hooks={(r['Id'],r['Tick']):r['Hooks'] for r in rows(run/'frames.jsonl')}
    events={}
    previous={}
    all_rows=[]
    for record in rows(run/'raw.jsonl'):
        if record['Phase']!='After':
            continue
        name,tick=record['Id'],record['Tick']
        key=name,tick
        body=record['Value']
        if isinstance(body,list):
            events[key]=body
            continue
        if 'Snapshot' not in body:
            continue
        if key not in hooks or key not in events or body['Tick']!=tick:
            raise ValueError('missing frame or event list')
        if any(n['Tick']!=tick for n in events[key]):
            raise ValueError('callback reported under wrong frame')
        spans=Counter(hooks[key])
        old=previous.get(name,{})
        previous[name]=body
        if tick not in [200,367,400]:
            continue
        state=body['Snapshot']
        shape=state['Shape']
        x=number(state['X'])
        local=number(shape['LocalCenter']['X'])
        width=number(shape['Size']['X'])
        true_right=(x+local)+width/2
        members=next(item['Members'] for item in body['Cells'] if item['Cell']['X']==1 and item['Cell']['Z']==0)
        live=state['Entity'] in members['Handles']
        observers=body['Observers']
        lease=body['Receipt']
        cert=body['Certificate']
        sweep=number(cert['Sweep']['MaxX']) if body['Certified'] else None
        def verdict(o):
            return o['Proved']['Result']['Verdict'] if o['Proved'] else ''
        all_rows.append(dict(track=name,tick=tick,version=body['Version'],session=body['ById']['Owner']['SessionId'],
            sampleX=x,xBits=state['X'],trueMax=true_right,sweepMax=sweep,oldOrCurrentAMax=number(state['FatBounds']['MaxX']),
            registered='|'.join(map(str,membership(state['RegisteredCells']))),publishedCell1=live,
            cell1Count=members['Count']['Written'],zones='|'.join(o['State'] for o in observers),
            proved='|'.join(verdict(o) for o in observers),noticeCount=len(events[key]),
            poses=body['Poses']-old.get('Poses',0),rechecks=body['Rechecks']-old.get('Rechecks',0),
            consumed=body['ProcessedDue']-old.get('ProcessedDue',0),active=lease['Live'],
            due=lease['Appointment']['DueTick'] if lease['Present'] else None,
            exact=spans['safety.exact'],fatApply=spans['fat.apply'],routeSync=spans['route.sync'],
            auth=spans['store.authority'],mirror=spans['store.mirror'],direct=spans['position.ready'],compat=spans['tick.entry']))
    if len(hooks)!=60 or len(all_rows)!=48 or len(previous)!=16 or len(events)!=60:
        raise ValueError('incomplete evidence')
    with output.open('x',encoding='utf8',newline='') as stream:
        writer=csv.DictWriter(stream,fieldnames=list(all_rows[0]))
        writer.writeheader()
        writer.writerows(all_rows)
    impact=[x for x in all_rows if x['tick']==367]
    delayed=[x for x in all_rows if x['tick']==400]
    missing=[x['track'] for x in impact if x['trueMax']>=8 and not x['publishedCell1']]
    summary=rows(run/'summary.jsonl')
    if len(summary)!=16 or any(x['Result']=='INVALID' for x in summary):
        raise ValueError('invalid driver result')
    print(json.dumps(dict(frames=len(hooks),late=sum(x['noticeCount'] for x in delayed),missing=missing,
        direct=sum(x['direct'] for x in impact),exact=sum(x['exact'] for x in impact),
        coverageErrors=sum(x['proved'].split('|').count('Outside') for x in impact),
        sha256=hashlib.sha256(output.read_bytes()).hexdigest()),sort_keys=True))
    return int(bool(missing) or any(x['Result']!='PASS' for x in summary))

if __name__=='__main__':
    try:
        status=main(Path(sys.argv[1]),Path(sys.argv[2]))
    except (KeyError,ValueError,IndexError,StopIteration,OSError) as exc:
        print(repr(exc),file=sys.stderr)
        status=2
    sys.exit(status)
