"""Report terminology regressions by ID for Stage A, Stage B or compiled authoring."""
import argparse
from collections import defaultdict
from pathlib import Path
import lily_cdn as c
from ko_terms import Terms

def from_cdn(root, units):
    positions=c.read(root/'bindings/scenarios.json')
    lookup=defaultdict(set)
    for _,e in c.load_authoring(root)[1].values():
        if e['publication']=='publish':
            lookup[e['source_jp']].add(e['translation_ko'])
    cache={}
    for uid,row in units.items():
        sc=row.get('script')
        if sc:
            if sc not in cache:
                cache[sc]=c.read(root/positions[sc]['authoring_file'])['fragments']
            f=cache[sc][row['position']]
            loc=row['contexts'][0]
            if f['g'] not in {loc.get('guard'),loc.get('player_guard'),row['source_sha256']}:
                raise ValueError(f'Source guard mismatch: {uid}')
            values=[f['t']]
        else:
            values=sorted(lookup[row['source_jp']])
        if not values:
            raise ValueError(f'Missing translation: {uid}')
        for text in values:
            yield uid,text

def run(root, text, results, out, field):
    terms=Terms(root)
    if not terms.rules:
        raise ValueError('Missing Korean terminology policy')
    units={}
    held=c.ReviewIndex(root).excluded
    for path in sorted((text/'01_translate').glob('*.jsonl')):
        for row in c.rows(path):
            uid=row['unit_id']
            if uid in units or c.digest(row['source_jp'].encode())!=row['source_sha256']:
                raise ValueError(f'Invalid source identity: {uid}')
            units[uid]=row
    if not units:
        raise ValueError('Expected Text/01_translate/*.jsonl')
    skip=set()
    if results:
        pairs={}
        for r in c.rows(results):
            uid=r.get('unit_id') or r['id']
            if uid not in units or uid in pairs:
                raise ValueError(f'Unexpected ID: {uid}')
            if field=='translation_ko' and r.get('stage_b_status','accepted')!='accepted':
                skip.add(uid)
            pairs[uid]=r.get(field)
        if pairs.keys()!=units.keys():
            raise ValueError('Input/result ID mismatch')
        translations=pairs.items()
    else:
        translations=from_cdn(root,units)
    issues=[];seen=set()
    for uid,ko in translations:
        row=units[uid]
        if uid in skip or row['source_sha256'] in held:
            skip.add(uid)
            continue
        seen.add(uid)
        src=row['source_jp']
        flags=terms.issues(src,ko) if ko else ['번역 없음']
        if flags:
            issues.append(dict(unit_id=uid,category=row['category'],findings=flags))
    c.jsonlines(out,issues)
    return dict(checked=len(seen),excluded=len(skip),flagged_ids=len({x['unit_id'] for x in issues}))

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--root',type=Path,default=Path(__file__).resolve().parents[1])
    p.add_argument('--text',type=Path,required=True)
    p.add_argument('--results',type=Path,help='Stage JSONL. Omit to inspect current authoring.')
    p.add_argument('--field',choices=('stage_a_ko','translation_ko'),default='translation_ko')
    p.add_argument('--out',type=Path,required=True)
    args=p.parse_args()
    print(run(args.root,args.text,args.results,args.out,args.field))
