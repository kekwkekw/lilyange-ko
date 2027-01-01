"""Connect approved translations through reviewed, source-bound display routes.

This creates bindings only. It never changes a translation or a review decision.
"""
import argparse
from collections import defaultdict,Counter
from pathlib import Path
import json
import lily_cdn as c
from crawler import home_routes as home

def connect(root,out,apply=False,extra_observations=None):
    root=Path(root);out=Path(out);config,entries=c.load_authoring(root)
    policy=c.read(root/'policy/display_routes.json');observations=list(c.rows(root/'catalog/observations.jsonl'))
    known={o['record_id'] for o in observations}
    for o in extra_observations or []:
        if o['category']!='scenarios' and o['record_id'] not in known:
            observations.append(c.recover_record(o,None,{},{}));known.add(o['record_id'])
    review=c.ReviewIndex(root);by_source=defaultdict(list)
    eligible=c.ko_terms.allowed_ids(entries,review.excluded)
    for rel,e in entries.values():
        if e['publication']=='publish' and e['review_status'] in ('accepted','project_provisional','published_baseline'):
            by_source[e['source_sha256']].append((rel,e))
    doc=c.read(root/'bindings/runtime.json');present=set()
    for b in doc['bindings']:
        if b['kind']=='api':present.add((b['endpoint'],c.norm(b['path']),c.digest(c.binding_source(root,b,entries[b['entry_id']][1]).encode())))
    codes=home.codes_for(root)
    roster=root/home.ROSTER
    slots=c.read(roster)['slots'] if roster.exists() else home.roster(observations,codes)
    if extra_observations:
        slots=home.roster(extra_observations,codes,slots)
    additions,pending=home.plan(root,entries,doc['bindings'],observations,slots,review.excluded,codes)
    seen=set();counts=Counter(b['route_id'] for b in additions)
    for rule in policy['routes']:
        if rule['id'] in ('home_voice_by_info_type','home_character_names'):continue
        s=rule['source']
        for o in observations:
            if o['category'] not in s['categories']:continue
            if 'endpoint' in s and o.get('endpoint')!=s['endpoint']:continue
            if 'path' in s and c.norm(o.get('path_pattern',''))!=s['path']:continue
            if 'info_types' in s and o.get('info_type') not in s['info_types']:continue
            jp=o['source_jp'];sid=c.digest(jp.encode())
            if sid in review.excluded:options=[];reason=review.reason(sid)
            else:
                all_options=by_source[sid]
                options=[(rel,e) for rel,e in all_options if e['entry_id'] in eligible and rel.split('/')[3] in s['domains'] and e['field_role'] in s['roles']]
                reason='no_approved_translation'
                if len({e['translation_ko'] for _,e in all_options})>1:options=[];reason='context_conflict'
            for target in rule['targets']:
                path=target['path'].replace('{info_type}',str(o.get('info_type','')));key=(target['endpoint'],path,sid)
                if key in present or key in seen:continue
                seen.add(key)
                if not options:
                    pending.append({'route':rule['id'],'endpoint':key[0],'path':path,'source_sha256':sid,'record_id':o['record_id'],'reason':reason});continue
                rel,e=sorted(options,key=lambda pair:(pair[0],pair[1]['entry_id']))[0]
                additions.append({'kind':'api','endpoint':key[0],'path':path,'authoring_file':rel,'entry_id':e['entry_id'],
                    'evidence_level':'reviewed_display_route','route_id':rule['id'],'observation_ref':o['record_id']})
                counts[rule['id']]+=1
    out.mkdir(parents=True,exist_ok=True);c.write(out/'bindings.json',additions);c.jsonlines(out/'pending.jsonl',pending)
    if apply:
        if slots and codes:
            if extra_observations:
                persisted={o['record_id'] for o in c.rows(root/'catalog/observations.jsonl')}
                if any(s['record_id'] not in persisted for s in slots):
                    raise ValueError('Import book evidence before applying home links')
            c.write(roster,dict(schema=1,slots=slots))
            config['home_roster_sha256']=c.digest(roster.read_bytes())
        doc['bindings'].extend(additions);c.write(root/'bindings/runtime.json',doc)
        config['binding_count']=len(doc['bindings']);c.write(root/'authoring/manifest.json',config)
    report={'applied':apply,'new_bindings':len(additions),'by_route':dict(counts),'pending':len(pending),'pending_reasons':dict(Counter(x['reason'] for x in pending)),'translations_modified':0}
    c.write(out/'report.json',report);return report

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--root',type=Path,required=True);p.add_argument('--out',type=Path,required=True);p.add_argument('--apply',action='store_true');a=p.parse_args()
    print(json.dumps(connect(a.root,a.out,a.apply),ensure_ascii=False,indent=2))
