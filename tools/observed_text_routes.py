"""Reuse approved text on observed fields and compile source-bound common forms.

No device requests or model API calls. Unseen/private fields remain local inputs.
"""
from collections import Counter, defaultdict
import re

JP = re.compile(r'[\u3041-\u309f\u30a1-\u30ff\u3400-\u9fff]')
NUM = re.compile(r'^(.*?)([0-9０-９]+)$')
HALF_DIGITS = str.maketrans('０１２３４５６７８９','0123456789')
TITLE_LEAVES = {'story_name','stage_name','conditions_name','chapter_name'}

def private_record(r):
    from crawler.field_policy import private_path, SENSITIVE
    return private_path(r.get("endpoint",""),r.get("path_pattern","")) or bool(
        r.get("endpoint") and SENSITIVE.search(r.get("source_jp","")))

def eligible_records(root,records):
    import lily_cdn as c
    policy=root/'policy/observed_text_fields.json'
    allowed={(x['endpoint'],c.norm(x['path'])) for x in c.read(policy)['fields']} if policy.exists() else set()
    allowed.update((ep,c.norm(path)) for ep,path,_ in c.read(root/'policy/field_roles.json'))
    return [r for r in records if not private_record(r) and
        (r.get('category')=='scenarios' or not r.get('endpoint') or
         (r['endpoint'],c.norm(r.get('path_pattern',''))) in allowed)]

def approved_index(root,entries):
    import lily_cdn as c
    review=c.ReviewIndex(root);index=defaultdict(list)
    eligible=c.ko_terms.allowed_ids(entries,review.excluded)
    for key,(rel,e) in entries.items():
        if key in eligible:
            index[e['source_jp']].append((rel,e))
    def choose(source):
        options=index.get(source,[])
        if not options or len({e['translation_ko'] for _,e in options})!=1:return None
        return min(options,key=lambda x:(x[0],x[1]['entry_id']))
    return index,choose,review

def numeric_bases(index,choose):
    """Learn a title stem from an approved stem or agreeing numbered translations."""
    inferred=defaultdict(list)
    for jp,options in index.items():
        m=NUM.fullmatch(jp)
        if not m or not JP.search(m[1]) or re.search(r'[0-9０-９]',m[1]):continue
        for rel,e in options:
            ko=NUM.fullmatch(e['translation_ko'])
            if ko and ko[2].translate(str.maketrans('０１２３４５６７８９','0123456789'))==m[2].translate(str.maketrans('０１２３４５６７８９','0123456789')):
                inferred[m[1]].append((rel,e,ko[1]))
    def find(stem):
        direct=choose(stem)
        if direct:return (*direct,False)
        opts=inferred.get(stem,[])
        if opts and len({x[2] for x in opts})==1:
            rel,e,_=min(opts,key=lambda x:(x[0],x[1]['entry_id']))
            return rel,e,True
        return None
    return find

def expand(root,out,records,apply=False):
    import lily_cdn as c
    config,entries=c.load_authoring(root);index,choose,review=approved_index(root,entries)
    all_records=records;records=eligible_records(root,records)
    policy_path=root/'policy/observed_text_fields.json'
    if not policy_path.exists():return {'new_bindings':0,'new_patterns':0}
    observed={(x['endpoint'],c.norm(x['path'])) for x in c.read(policy_path)['fields']}
    doc=c.read(root/'bindings/runtime.json');present=set()
    compositions=c.read(root/'authoring/ko/ui/compositions.json')
    for b in doc['bindings']:
        if b['kind']!='api':continue
        _,e=entries[b['entry_id']];jp=e['source_jp']
        if b.get('composition'):
            spec=b['composition'];jp+=spec['separator']+compositions[spec['rule']]['source_suffix']
        present.add((b['endpoint'],c.norm(b['path']),jp))
    additions=[];seen=set();pending=[];references=[];counts=Counter()
    patterns=c.read(root/'authoring/ko/ui/patterns.json');pids={p['id'] for p in patterns}
    new_patterns=[];find_base=numeric_bases(index,choose)
    generic=c.read(root/'policy/common_text_patterns.json')['patterns']
    for r in records:
        ep=r.get('endpoint','');path=c.norm(r.get('path_pattern',''));jp=r['source_jp'];key=(ep,path,jp)
        if (ep,path) not in observed or key in seen:continue
        seen.add(key)
        reason=review.reason(c.digest(jp.encode()))
        if reason:
            target=references if reason=='reference_only' else pending
            target.append({'record_id':r['record_id'],'reason':reason})
            continue
        # Exact reuse requires agreement across all publishable authoring contexts.
        option=choose(jp);composition=None;mode='exact_reuse'
        if not option and path.endswith('.description') and 'equipment' in path:
            for rule,note in compositions.items():
                suffix=note['source_suffix']
                if not jp.endswith(suffix):continue
                body=jp[:-len(suffix)];base=body.rstrip('\r\n');separator=body[len(base):]
                if separator and choose(base):
                    option=choose(base);composition={'rule':rule,'separator':separator};mode='composed_reuse';break
        if key not in present and option:
            rel,e=option;b={'kind':'api','endpoint':ep,'path':path,'authoring_file':rel,'entry_id':e['entry_id'],
                'evidence_level':'observed_raw','observation_ref':r['record_id'],'reuse_rule':mode}
            if composition:b['composition']=composition
            additions.append(b);present.add(key);counts[mode]+=1
        if path.rsplit('.',1)[-1] not in TITLE_LEAVES:continue
        half=jp.translate(HALF_DIGITS)
        candidates=[]
        for rule in generic:
            if re.fullmatch(rule['source_regex'],half):candidates.append(dict(rule))
        if not candidates:
            m=NUM.fullmatch(jp)
            base=find_base(m[1]) if m else None
            if base:
                rel,e,strip=base
                candidates.append({'id':'title_stem_'+c.digest(m[1].encode())[:16],
                    'base_entry_id':e['entry_id'],'strip_number':strip})
        for rule in candidates:
            ident=rule['id']+'_'+c.digest([ep,path])[:12]
            if ident in pids:continue
            new_patterns.append({**rule,'id':ident,'endpoint':ep,'paths':[path],'observation_ref':r['record_id']});pids.add(ident)
    if apply:
        doc['bindings'].extend(additions);c.write(root/'bindings/runtime.json',doc)
        config['binding_count']=len(doc['bindings']);c.write(root/'authoring/manifest.json',config)
        c.write(root/'authoring/ko/ui/patterns.json',patterns+new_patterns)
    c.write(out/'observed_bindings.json',additions);c.write(out/'common_patterns.json',new_patterns)
    c.jsonlines(out/'withheld_observations.jsonl',pending)
    c.jsonlines(out/'reference_observations.jsonl',references)
    report={'applied':apply,'new_bindings':len(additions),'binding_kinds':dict(counts),'new_patterns':len(new_patterns),
        'excluded_observation_rows':len(all_records)-len(records),'withheld_observations':len(pending),
        'reference_observations':len(references)}
    c.write(out/'observed_report.json',report);return report

def compile_patterns(root,entries):
    import lily_cdn as c
    held=c.ReviewIndex(root).excluded
    blocked={e['source_jp'] for _,e in entries.values() if e['source_sha256'] in held}
    catalog=root/'catalog/observations.jsonl'
    if catalog.exists():blocked.update(r['source_jp'] for r in c.rows(catalog) if c.digest(r['source_jp'].encode()) in held)
    blocked={s.translate(HALF_DIGITS) for s in blocked}
    title_formats={}
    result=[]
    for rule in c.read(root/'authoring/ko/ui/patterns.json'):
        rule=dict(rule)
        if rule.get('base_entry_id'):
            _,e=entries[rule['base_entry_id']]
            if e['publication']!='publish' or e['review_status'] not in ('accepted','project_provisional','published_baseline') or e['source_sha256'] in held:continue
            jp=e['source_jp'];ko=e['translation_ko']
            if rule.get('strip_number'):
                a=NUM.fullmatch(jp);b=NUM.fullmatch(ko)
                if not a or not b or a[2]!=b[2]:raise ValueError('Numbered title base no longer agrees')
                jp=a[1];ko=b[1]
            else:ko+=' '
            if '{' in ko or '}' in ko:raise ValueError('Title base contains format placeholders')
            # Runtime normalizes digits before matching both UI and API titles.
            stem=jp.translate(HALF_DIGITS)
            for path in rule['paths']:
                key=(rule['endpoint'],rule.get('method'),c.norm(path),stem)
                if title_formats.setdefault(key,ko)!=ko:
                    raise ValueError(f"Conflicting normalized title: {rule['id']}")
            rule.update(source_regex='^'+re.escape(stem)+'([0-9]+)$',ko_format=ko+'{0}')
        matches=sorted(s for s in blocked if re.fullmatch(rule['source_regex'],s))
        if matches:
            original=rule['source_regex'].removeprefix('^')
            rule['source_regex']='^(?!(?:'+'|'.join(re.escape(s) for s in matches)+')$)'+original
        compiled=re.compile(rule['source_regex'])
        captures=rule.get('translate_captures',[])
        if 'translate_captures' in rule and (rule.get('method')!='UI' or not isinstance(captures,list) or
                                            any(type(i) is not int or i<0 or i>=compiled.groups for i in captures)):
            raise ValueError('Invalid translated UI capture indexes')
        # The optional capture indexes are understood by the updated runtime; older clients ignore them.
        result.append({k:v for k,v in rule.items() if k in ('id','endpoint','method','paths','source_regex','ko_format','translate_captures')})
    return result
