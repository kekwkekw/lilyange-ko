"""Domain authoring, source-bound crawler import, and deterministic CDN compilation."""
from __future__ import annotations
import argparse
from collections import Counter, defaultdict
import copy, hashlib, json, re, shutil
from pathlib import Path
import ko_terms

def digest(value):
    if not isinstance(value,bytes):value=json.dumps(value,ensure_ascii=False,sort_keys=True,separators=(',',':')).encode()
    return hashlib.sha256(value).hexdigest()
def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))
def rows(path):
    with Path(path).open(encoding='utf-8-sig') as stream:
        for line in stream:
            if line.strip():yield json.loads(line)
def write(path,value,compact=False,newline=True):
    path=Path(path);path.parent.mkdir(parents=True,exist_ok=True)
    path.write_bytes((json.dumps(value,ensure_ascii=False,**({'separators':(',',':')} if compact else {'indent':2}))+('\n' if newline else '')).encode())
def jsonlines(path,values):
    path=Path(path);path.parent.mkdir(parents=True,exist_ok=True)
    with path.open('w',encoding='utf8',newline='\n') as f:
        for v in values:f.write(json.dumps(v,ensure_ascii=False,separators=(',',':'))+'\n')
def safe(root,rel):
    p=(Path(root)/rel).resolve()
    if not p.is_relative_to(Path(root).resolve()):raise ValueError('Path outside root')
    return p
def norm(path):return path.removeprefix('$.').replace('[]','[*]')
def file_ref(root,rel):
    p=safe(root,rel);return {'path':rel,'sha256':digest(p.read_bytes()),'bytes':p.stat().st_size}

def fingerprint_inputs(root,paths):
    # Path ordering itself is case-insensitive on Windows, unlike POSIX.
    pairs=[[p.relative_to(root).as_posix(),digest(p.read_bytes())] for p in paths]
    return digest(sorted(pairs,key=lambda pair:pair[0]))

def protected(text):
    return {'variables':re.findall(r'\{[^{}]*\}|__[A-Z]\d+__|%(?:\d+\$)?[sdif]',text),
            'tags':re.findall(r'</?[A-Za-z][^>]*>',text),
            'numbers':re.findall(r'[0-9０-９]+(?:[.,．][0-9０-９]+)*',text),
            'newlines':re.findall(r'\r\n|\n|\r',text)}

def verified_master(root):
    root=Path(root);m=read(root/'manifest.json')
    if m.get('stage')!='unified-master' or m.get('status')!='COMPLETE':raise ValueError('Expected completed unified master')
    for rel,ref in m['files'].items():
        p=safe(root,rel)
        if digest(p.read_bytes())!=ref['sha256'] or p.stat().st_size!=ref['bytes']:raise ValueError('Master input hash mismatch')
    return list(rows(root/'records.jsonl'))

def field_role(path):
    p=norm(path)
    if re.search(r'ability_set\d+\.description$',p):return 'effect_description'
    if re.search(r'ability_set\d+\.name$',p):return 'effect_name'
    if p.endswith('ability_name'):return 'ability_name'
    return p.rsplit('.',1)[-1]

def domain_for(endpoint,path,records):
    p=norm(path)
    if re.search(r'ability_set\d+\.(name|description)$|ability_name$',p):return 'abilities'
    if p.startswith('characters_book'):
        if p.endswith('chara_name'):return 'characters'
        if '.character_info' in p:return 'character_info'
    if 'equipment' in p:return 'equipment'
    if endpoint=='/random_box_content' or 'item' in p or 'piece_list' in p:return 'items'
    epdomains={'/mission_index':'missions','/gacha_index':'gacha','/shop_index':'shop','/loginpass_index':'loginpass','/guide_index':'guide','/home_index':'home'}
    if endpoint in epdomains:return epdomains[endpoint]
    if 'quest' in endpoint or 'quest' in p:return 'quests'
    if p.endswith(('chara_name','character_name')):return 'characters'
    cats={r['category'] for r in records}
    for c,d in [('character_names','characters'),('skills','abilities'),('equipment','equipment'),('items','items'),('static_ui','static_ui'),('character_profiles','characters'),('character_voice_lines','character_info')]:
        if c in cats:return d
    return 'legacy'

def recover_record(r,export,cache,payloads):
    """Recover identifiers lost by the old normalized export, never by guessing names."""
    out={k:r[k] for k in ('record_id','category','entity_id','field','source_tier','endpoint','path_pattern','source_jp','character_id','equipment_id','ability_id','ability_level','effect_id','effect_slot','info_type','achievement_id','badge_id','input_sha256','source_sha256','raw_response_sha256') if k in r}
    if r.get('input_file') and r.get('input_line') and export:
        name=r['input_file'];p=safe(export,name)
        if p.is_file():
            if name not in cache:cache[name]=list(rows(p))
            original=cache[name][r['input_line']-1]
            if original.get('text')!=r['source_jp']:raise ValueError('Original export/source mismatch')
            for k in ('reward_item_type','reward_item_id','reward_row_id','ability_id','ability_level','equipment_id','character_id','game_object_name','object_type'):
                if k in original:out[k]=original[k]
            if original.get('origin'):
                out['asset_origin']={k:v for k,v in original['origin'].items() if k in ('source_channel','bundle_raw_sha256','bundle_internal_id','object_key','container')}
    if r.get('endpoint')=='/character_book_index' and r.get('character_id') in payloads:
        char=payloads[r['character_id']];out['unit_base_id']=char.get('unit_base_id')
        for group in ('ult_group','passive_group'):
            if group in r['field'] and char.get(group):
                g=char[group];out['ability_id']=g['id'];out['ability_level']=g['ability_level']
                match=re.search('ability_set[123]',r['field'])
                if match and g.get(match[0]):out['effect_id']=g[match[0]]['id'];out['effect_slot']=match[0]
    return out

def owner_refs(records):
    found=set()
    for r in records:
        if r.get('ability_id') is not None:
            key=f"ability:{r['ability_id']}/level:{r.get('ability_level','unknown')}/{field_role(r.get('field',''))}"
        elif r.get('equipment_id') is not None:key=f"equipment:{r['equipment_id']}/{field_role(r.get('field',''))}"
        elif r.get('reward_item_id') is not None:key=f"item:{r.get('reward_item_type','unknown')}:{r['reward_item_id']}/{r.get('field','')}"
        elif r.get('character_id') is not None:key=r.get('entity_id') if 'character_info:' in r.get('entity_id','') else f"character:{r['character_id']}/{r.get('field','')}"
        elif r.get('asset_origin'):key='asset:'+digest(r['asset_origin'])
        else:key='legacy-observation:'+r['record_id']
        found.add(key)
    return sorted(found)

def migrate(args):
    root=args.root.resolve()
    if (root/'authoring/manifest.json').exists():raise ValueError('Already migrated')
    base=read(root/'manifest.json');idx=read(root/base['core']['scenario_index']['path'])
    source=verified_master(args.master);payloads={}
    for r in read(args.master/'characters_master.json'):
        if len(r['variants'])==1:payloads[r['id']]=r['variants'][0]['data']
    cache={};observations=[];by_source=defaultdict(list);observed_pairs=set()
    for r in source:
        if r['category']=='scenarios':continue
        v=recover_record(r,args.export,cache,payloads);observations.append(v);by_source[r['source_jp']].append(v)
        if r.get('endpoint'):observed_pairs.add((r['endpoint'],norm(r.get('path_pattern','')),r['source_jp']))
    jsonlines(root/'catalog/observations.jsonl',observations)
    adoption=list(rows(args.adoption/'qa/stage_b_reconstructed_sources.jsonl'))
    decisions={r['source_id']:{'status':r['status'],'unit_ids':r['unit_ids'],'translation_sha256':digest(r['translation_ko'].encode()) if isinstance(r.get('translation_ko'),str) else None} for r in adoption}
    provisional=list(rows(args.adoption/'provisional_decisions.jsonl'));provisional_ids={r['id'] for r in provisional}
    jsonlines(root/'review/source_decisions.jsonl',({'source_sha256':k,**v} for k,v in decisions.items()))
    for name in ('provisional_decisions.jsonl','withheld_units.jsonl'):
        rr=[]
        for r in rows(args.adoption/name):
            rr.append({k:v for k,v in r.items() if k not in ('source_jp','context_hints')})
        jsonlines(root/'review'/name,rr)
    shutil.copyfile(root/'docs/translation-review/20261130/HOLD_POLICY_FROZEN.md',_parent(root/'policy/HOLD_POLICY_FROZEN.md'))
    files=defaultdict(dict);bindings=[];registry={};next_variant=Counter()
    def register(jp,ko,domain,role,contexts,kind,ep=None,path=None):
        # Sharing is restricted to semantic domain/field and equal approved text.
        key=(domain,role,jp,ko)
        if key not in registry:
            sid=digest(jp.encode());family=(domain,role,sid);variant=next_variant[family];next_variant[family]+=1
            ident=digest([domain,role,sid,variant]);d=decisions.get(sid)
            approval='published_baseline';refs=[]
            if d and d['translation_sha256']==digest(ko.encode()) and d['status']=='accepted':
                approval='project_provisional' if provisional_ids.intersection(d['unit_ids']) else 'accepted';refs=d['unit_ids']
            category='ui' if domain=='static_ui' else 'compatibility' if domain=='legacy' else 'master'
            owners=owner_refs(contexts)
            family_ids=sorted({r.get('ability_id') if domain=='abilities' else r.get('equipment_id') if domain=='equipment' else r.get('character_id') for r in contexts}-{None})
            filename=str(family_ids[0]) if len(family_ids)==1 and domain in ('abilities','equipment','characters','character_info') else 'shared'
            rel=f'authoring/ko/{category}/{domain}/{filename}.json'
            entry={'entry_id':ident,'source_jp':jp,'source_sha256':sid,'field_role':role,'entity_refs':owners,'translation_ko':ko,'protected_format':protected(ko),'publication':'publish','review_status':approval,'decision_refs':refs,'observation_refs':sorted({r['record_id'] for r in contexts})}
            files[rel][ident]=entry;registry[key]=(rel,ident)
        rel,ident=registry[key]
        target={'kind':kind,'entry_id':ident,'authoring_file':rel}
        if ep is not None:target.update(endpoint=ep,path=norm(path),evidence_level='observed_raw' if (ep,norm(path),jp) in observed_pairs else 'legacy_published')
        bindings.append(target)
    api=read(root/'translations/ko/api_dict.json')
    for ep,paths in api.items():
        for path,pairs in paths.items():
            for jp,ko in pairs.items():
                options=by_source[jp];direct=[r for r in options if r.get('endpoint')==ep and norm(r.get('path_pattern',''))==norm(path)]
                contexts=direct or options;domain=domain_for(ep,path,contexts)
                register(jp,ko,domain,field_role(path),contexts,'api',ep,path)
    # Reuse an unambiguous existing authoring entry for global fallback.
    def global_binding(kind,jp,ko):
        candidates=[v for k,v in registry.items() if k[2:]==(jp,ko)]
        if candidates:
            rel,ident=sorted(candidates)[0];bindings.append({'kind':kind,'entry_id':ident,'authoring_file':rel})
        else:
            contexts=by_source[jp];register(jp,ko,domain_for('','',contexts),'display_text',contexts,kind)
    for jp,ko in read(root/'translations/ko/ui.json').items():global_binding('ui',jp,ko)
    name_class={r['source_jp']:r['classification'] for r in rows(args.names_audit)};names_removed=[]
    for jp,ko in read(root/'translations/ko/names.json').items():
        if name_class[jp] in ('non_character_master_text','legacy_or_unmatched'):names_removed.append({'source_sha256':digest(jp.encode()),'translation_sha256':digest(ko.encode())})
        else:global_binding('name',jp,ko)
    for rel,entries in files.items():write(root/rel,{'schema':1,'entries':list(entries.values())})
    write(root/'bindings/runtime.json',{'schema':1,'bindings':bindings})
    write(root/'review/names_reclassified.json',names_removed)
    write(root/'review/ui_variants.json',read(root/'translations/ko/ui_scoped.json'))
    write(root/'authoring/ko/ui/patterns.json',read(root/'translations/ko/api_templates.json'))
    for sc,ref in idx.items():
        doc=read(root/ref['path']);write(root/f'authoring/ko/scenarios/{sc}.json',doc)
    scenario_layout={sc:{'path':ref['path'],'authoring_file':f'authoring/ko/scenarios/{sc}.json',
        'source_contract_sha256':digest({k:{a:v for a,v in f.items() if a!='t'} for k,f in read(root/ref['path'])['fragments'].items()}),
        'translation_format_sha256':digest({k:protected(f['t']) for k,f in read(root/ref['path'])['fragments'].items()}),
        'trailing_newline':(root/ref['path']).read_bytes().endswith(b'\n')} for sc,ref in idx.items()}
    write(root/'bindings/scenarios.json',scenario_layout)
    for name,ref in base.get('reference_texts',{}).items():
        shutil.copyfile(root/ref['path'],_parent(root/f'authoring/ko/reference/{name}.jsonl'))
    write(root/'bindings/runtime_layout.json',{'schema':1,'base_manifest':base,'assets':[base['font']['path'],base['images']['path']]})
    write(root/'authoring/manifest.json',{'schema':'lilyange-authoring-v1','base_manifest_sha256':digest((root/'manifest.json').read_bytes()),'hold_policy_sha256':digest((root/'policy/HOLD_POLICY_FROZEN.md').read_bytes()),'files':sorted(files),'scenario_count':len(idx),'binding_count':len(bindings),'source_decisions':len(decisions),'provisional_units':len(provisional),'withheld_units':sum(1 for _ in rows(root/'review/withheld_units.jsonl'))})
    write(root/'policy/field_roles.json',sorted({(r['endpoint'],norm(r.get('path_pattern','')),r['category']) for r in observations if r.get('endpoint')}))
    print(json.dumps({'authoring_entries':sum(len(v) for v in files.values()),'authoring_files':len(files),'bindings':len(bindings),'observations':len(observations),'names_removed':len(names_removed)}))

def _parent(path):path.parent.mkdir(parents=True,exist_ok=True);return path

def load_authoring(root):
    config=read(root/'authoring/manifest.json');entries={}
    if digest((root/'policy/HOLD_POLICY_FROZEN.md').read_bytes())!=config['hold_policy_sha256']:raise ValueError('Frozen HOLD policy changed')
    for rel in config['files']:
        for e in read(safe(root,rel))['entries']:
            if e['entry_id'] in entries:raise ValueError('Duplicate authoring entry')
            if digest(e['source_jp'].encode())!=e['source_sha256']:raise ValueError('Source revision changed without migration')
            if e.get('protected_format') is not None and protected(e['translation_ko'])!=e['protected_format']:raise ValueError('Protected translation format changed')
            entries[e['entry_id']]=(rel,e)
    return config,entries

class ReviewIndex:
    """Count review units once. A reconstructed source can contain several units."""
    def __init__(self,root):
        directory=Path(root)/'review'
        def unit_ids(name):
            path=directory/name
            ids=[r['id'] for r in rows(path)] if path.exists() else []
            if len(ids)!=len(set(ids)):raise ValueError('Duplicate unit in '+name)
            return set(ids)
        held=unit_ids('withheld_units.jsonl')
        refs=unit_ids('reference_units.jsonl')
        if held & refs:raise ValueError('A unit cannot be both withheld and reference-only')
        self.counts={'withheld_units':len(held),'reference_units':len(refs)}
        self.withheld=set()
        self.references=set()
        decisions=directory/'source_decisions.jsonl'
        linked=set()
        for row in rows(decisions) if decisions.exists() else ():
            units=set(row.get('unit_ids',[]))
            sid=row['source_sha256']
            if units & held:self.withheld.add(sid)
            if units & refs:self.references.add(sid)
            linked.update(units & held)
            linked.update(units & refs)
            if row.get('status')=='reference_only' and not (units & refs):
                raise ValueError('Reference decision missing its review unit')
        if (held | refs) - linked:raise ValueError('Review unit missing its source decision')
        # An active hold has priority when a source also contains a reference unit.
        self.references.difference_update(self.withheld)
        self.excluded=self.withheld | self.references

    def reason(self,sid):
        if sid in self.withheld:return 'withheld_source'
        if sid in self.references:return 'reference_only'
        return None

def withheld_sources(root):
    """Active holds only. For publication and reuse use ReviewIndex(root).excluded."""
    return ReviewIndex(root).withheld

def binding_source(root,b,e):
    source=e['source_jp']
    if b.get('composition'):
        spec=b['composition'];rules=read(Path(root)/'authoring/ko/ui/compositions.json')
        source+=spec['separator']+rules[spec['rule']]['source_suffix']
    return source

def compile_cdn(root,out,*,allow_pending_home=False):
    root=Path(root).resolve();out=Path(out).resolve()
    if out.exists():raise ValueError('Output must be a new directory')
    config,entries=load_authoring(root);layout=read(root/'bindings/runtime_layout.json');manifest=copy.deepcopy(layout['base_manifest'])
    review=ReviewIndex(root)
    for field,count in review.counts.items():
        if config.get(field,count)!=count:raise ValueError('Stale authoring count: '+field)
    manifest['review']=review.counts
    ui={};names={};api={};used=set();held=review.excluded
    def insert(mapping,jp,ko):
        if jp in mapping and mapping[jp]!=ko:raise ValueError('Unrepresentable context collision: '+jp[:70])
        mapping[jp]=ko
    from crawler import home_routes as home
    roster=root/home.ROSTER
    runtime=read(root/'bindings/runtime.json')['bindings']
    extra=[];gaps=[]
    if config.get('home_roster_sha256') and (not roster.exists() or digest(roster.read_bytes())!=config['home_roster_sha256']):
        raise ValueError('Missing or changed home roster')
    if roster.exists():
        roster_data=read(roster)
        slots=roster_data['slots']
        codes=home.codes_for(root)
        if roster_data['schema']!=1 or not slots or not codes:raise ValueError('Invalid home contract')
        evidence=list(rows(root/'catalog/observations.jsonl'))
        selected=home.sources(evidence,slots,codes)
        extra,_=home.plan(root,entries,runtime,evidence,slots,held,codes)
    for b in runtime+extra:
        rel,e=entries[b['entry_id']]
        if rel!=b['authoring_file']:raise ValueError('Binding owner mismatch')
        if e['publication']!='publish':continue
        ko=e['translation_ko'];jp=binding_source(root,b,e)
        if b.get('composition'):
            if e['source_sha256'] in held or digest(jp.encode()) in held:continue
            spec=b['composition'];note=read(root/'authoring/ko/ui/compositions.json')[spec['rule']]
            ko+=spec['separator']+note['translation_suffix']
        if not isinstance(ko,str) or not ko.strip():raise ValueError('Empty published translation')
        if e['review_status'] not in ('published_baseline','accepted','project_provisional'):raise ValueError('Unreviewed entry cannot publish')
        target=api.setdefault(b['endpoint'],{}).setdefault(norm(b['path']),{}) if b['kind']=='api' else ui if b['kind']=='ui' else names if b['kind']=='name' else None
        if target is None:raise ValueError('Unknown binding kind')
        insert(target,jp,ko);used.add(e['entry_id'])
    if roster.exists():
        gaps=home.validate(selected,codes,names,api,held)
        if gaps and not allow_pending_home:
            raise ValueError(f'Incomplete home routes ({len(gaps)}): {gaps[:8]}')
    # Validate every scenario before creating output.
    scenarios={};index={}
    for sc,b in read(root/'bindings/scenarios.json').items():
        doc=read(safe(root,b['authoring_file']))
        if digest({k:{a:v for a,v in f.items() if a!='t'} for k,f in doc['fragments'].items()})!=b['source_contract_sha256']:raise ValueError('Scenario position/guard contract changed')
        for f in doc['fragments'].values():
            if 'source_jp' in f or not re.fullmatch('[a-f0-9]{64}',f['g']) or f['m'] not in (0,1):raise ValueError('Invalid scenario source contract')
            if not isinstance(f['t'],str):raise ValueError('Invalid scenario translation')
        formats=b.get('translation_format_sha256')
        if formats and digest({k:protected(f['t']) for k,f in doc['fragments'].items()})!=formats:raise ValueError('Scenario protected translation format changed')
        scenarios[sc]=(b,doc)
    from observed_text_routes import compile_patterns
    patterns=compile_patterns(root,entries)
    from crawler.reuse_routes import require
    require(config.get('required_text_routes', []), api, patterns, ui=ui)
    ko_terms.check(root,entries,scenarios,patterns)
    # Preserve intentional dictionary order: current client cross fallback has order semantics.
    out.mkdir(parents=True)
    for rel in layout['assets']:shutil.copyfile(safe(root,rel),_parent(safe(out,rel)))
    from lily_images import compile_images
    image_ref,image_inputs,image_count=compile_images(root,out)
    if image_ref:
        manifest['images']=image_ref
        manifest['stats']['image_bindings']=image_count
    for sc,(b,doc) in scenarios.items():
        write(out/b['path'],doc,True,b.get('trailing_newline',True));index[sc]={**file_ref(out,b['path']),'count':len(doc['fragments'])}
    core={'ui':ui,'names':names,'api_dict':api,'api_templates':patterns,'scenario_index':index,'ui_scoped':{}}
    for k,doc in core.items():
        rel=manifest['core'][k]['path'];write(out/rel,doc,k=='scenario_index');manifest['core'][k]=file_ref(out,rel)
    for name,ref in manifest.get('reference_texts',{}).items():
        shutil.copyfile(root/f'authoring/ko/reference/{name}.jsonl',_parent(out/ref['path']));manifest['reference_texts'][name]=file_ref(out,ref['path'])
    manifest['stats'].update(ui_entries=len(ui),names_entries=len(names),ui_scoped_entries=0,api_dict_endpoints=len(api),api_dict_entries=sum(len(d) for p in api.values() for d in p.values()),api_templates_entries=len(core['api_templates']),scenario_scripts=len(index),scenario_fragments=sum(r['count'] for r in index.values()))
    inputs=[root/'authoring/manifest.json',root/'bindings/runtime.json',root/'bindings/scenarios.json',root/'bindings/runtime_layout.json',root/'authoring/ko/ui/patterns.json',root/'policy/HOLD_POLICY_FROZEN.md']+[root/p for p in config['files']]+[root/b['authoring_file'] for b in read(root/'bindings/scenarios.json').values()]
    inputs.extend(root/f'authoring/ko/reference/{name}.jsonl' for name in manifest.get('reference_texts',{}))
    inputs.extend(image_inputs)
    from lily_display import compile_display
    inputs.extend(compile_display(root,out,manifest,held))
    inputs.extend(p for p in (root/'policy').rglob('*') if p.is_file() and p not in inputs)
    inputs.extend(root/p for p in ('authoring/ko/ui/compositions.json','catalog/observations.jsonl','review/source_decisions.jsonl','review/withheld_units.jsonl','review/reference_units.jsonl') if (root/p).exists())
    if roster.exists():inputs.append(roster)
    manifest['authoring']={'schema':1,'input_digest':fingerprint_inputs(root,inputs),'entries':len(entries),'bindings':len(runtime)+len(extra),'runtime_contract':1}
    write(out/'manifest.json',manifest)
    return {'ok':True,'entries':len(entries),'used_entries':len(used),'scenario_scripts':len(index),'review':review.counts,'manifest_sha256':digest((out/'manifest.json').read_bytes()),'derived_home_bindings':len(extra),'home_gaps':gaps}

def ingest(root,master,out,apply_reuse=False):
    """Crawler adapter. Stage new/revised sources; attach exact reuse only to known schemas."""
    root=Path(root);out=Path(out);config,entries=load_authoring(root);records=verified_master(master)
    from observed_text_routes import private_record,eligible_records
    private_count=sum(private_record(r) for r in records)
    records=[r for r in records if not private_record(r)]
    schema=defaultdict(set)
    for ep,p,cat in read(root/'policy/field_roles.json'):schema[(ep,norm(p))].add(cat)
    bindings=read(root/'bindings/runtime.json');present=set();lookup=defaultdict(list);review=ReviewIndex(root)
    eligible=ko_terms.allowed_ids(entries,review.excluded)
    for key,(rel,e) in entries.items():
        if key in eligible:lookup[e['source_sha256']].append((rel,e))
    for b in bindings['bindings']:
        rel,e=entries[b['entry_id']]
        if b['kind']=='api':
            present.add((b['endpoint'],b['path'],digest(binding_source(root,b,e).encode())))
    pending=[];additions=[];seen=set()
    for r in records:
        if r['category']=='scenarios':continue
        ep=r.get('endpoint','');path=norm(r.get('path_pattern',''));sid=digest(r['source_jp'].encode());key=(ep,path,sid)
        if not ep or not path or key in present or key in seen:continue
        seen.add(key);domain=domain_for(ep,path,[r]);role=field_role(path)
        options=[(rel,e) for rel,e in lookup[sid] if e['field_role']==role and f'/{domain}/' in rel]
        if (ep,path) in schema and r['category'] in schema[(ep,path)] and options and len({e['translation_ko'] for _,e in options})==1:
            rel,e=sorted(options,key=lambda x:x[1]['entry_id'])[0];additions.append({'kind':'api','endpoint':ep,'path':path,'entry_id':e['entry_id'],'authoring_file':rel,'evidence_level':'observed_raw','observation_ref':r['record_id']})
        else:pending.append({'record_id':r['record_id'],'entity_id':r['entity_id'],'category':r['category'],'endpoint':ep,'path':path,'source_jp':r['source_jp'],'source_sha256':sid,'reason':review.reason(sid) or ('new_schema' if (ep,path) not in schema else 'translation_or_context_review')})
    out.mkdir(parents=True,exist_ok=True);jsonlines(out/'pending.jsonl',pending);write(out/'reusable_bindings.json',additions)
    # Scenarios require raw command/guard identity. Never substitute by source string.
    scenario_layout=read(root/'bindings/scenarios.json');scenario_pending=[];docs={}
    for r in records:
        if r['category']!='scenarios':continue
        sc=r['script'];key=f"{r['line_index']}:{r['inline_index']}";b=scenario_layout.get(sc)
        if b and sc not in docs:docs[sc]=read(root/b['authoring_file'])['fragments']
        f=docs.get(sc,{}).get(key);text=r['source_jp'].replace('{G_PlayerName}','{PLAYER_NAME}') if f and f['m']==1 else r['source_jp']
        if not f or digest(text.encode())!=f['g']:scenario_pending.append({'script':sc,'key':key,'record_id':r['record_id'],'source_sha256':digest(r['source_jp'].encode()),'reason':'scenario_position_or_guard_review'})
    jsonlines(out/'scenario_pending.jsonl',scenario_pending)
    if apply_reuse:
        catalog=root/'catalog/observations.jsonl'
        observations=list(rows(catalog)) if catalog.exists() else []
        known={r['record_id'] for r in observations}
        incoming=eligible_records(root,records)
        from crawler import home_routes
        home_routes.remember(root,incoming)
        if (root/home_routes.ROSTER).exists():
            config['home_roster_sha256']=digest((root/home_routes.ROSTER).read_bytes())
        for r in incoming:
            if r['category']!='scenarios' and r['record_id'] not in known:
                observations.append(recover_record(r,None,{},{}));known.add(r['record_id'])
        jsonlines(catalog,observations)
        bindings['bindings'].extend(additions);write(root/'bindings/runtime.json',bindings)
        config['binding_count']=len(bindings['bindings']);write(root/'authoring/manifest.json',config)
    report={'review':review.counts,'reusable_bindings':len(additions),'pending_sources':len(pending),'scenario_pending':len(scenario_pending),'excluded_private_rows':private_count,'applied':apply_reuse,'master_manifest_sha256':digest((Path(master)/'manifest.json').read_bytes())};write(out/'report.json',report);return report

def build_with_gacha(root,out,captures,*,allow_pending_home=False):
    """Resolve matching A90 receipts once and keep the reviewed tree independently rebuildable."""
    from lily_display import bind_gacha
    path=Path(root)/'authoring/ko/display/gacha.json'
    original=path.read_bytes()
    data=json.loads(original)
    n=bind_gacha(data,captures)
    if not n:
        return {**compile_cdn(root,out,allow_pending_home=allow_pending_home),'gpu_bound':0}
    temp=path.with_suffix('.gpu.tmp')
    write(temp,data)
    prepared=temp.read_bytes()
    if original!=path.read_bytes():raise ValueError('Gacha authoring changed during import')
    temp.replace(path)
    try:
        return {**compile_cdn(root,out,allow_pending_home=allow_pending_home),'gpu_bound':n}
    except BaseException:
        if path.read_bytes()==prepared:
            temp.write_bytes(original)
            temp.replace(path)
        raise

def main():
    p=argparse.ArgumentParser(description=__doc__);sub=p.add_subparsers(dest='command',required=True)
    m=sub.add_parser('migrate');m.add_argument('--root',type=Path,required=True);m.add_argument('--master',type=Path,required=True);m.add_argument('--export',type=Path);m.add_argument('--adoption',type=Path,required=True);m.add_argument('--names-audit',type=Path,required=True)
    b=sub.add_parser('build');b.add_argument('--root',type=Path,required=True);b.add_argument('--out',type=Path,required=True)
    b.add_argument('--gacha-captures',type=Path,action='append',help='Auto-bind measured GPU fingerprints from capture or ready/Images directory and persist matches in authoring')
    i=sub.add_parser('ingest');i.add_argument('--root',type=Path,required=True);i.add_argument('--master',type=Path,required=True);i.add_argument('--out',type=Path,required=True);i.add_argument('--apply-reuse',action='store_true')
    args=p.parse_args()
    if args.command=='migrate':migrate(args)
    elif args.command=='build' and args.gacha_captures:
        print(json.dumps(build_with_gacha(args.root,args.out,args.gacha_captures),indent=2))
    else:print(json.dumps(compile_cdn(args.root,args.out) if args.command=='build' else ingest(args.root,args.master,args.out,args.apply_reuse),ensure_ascii=False,indent=2))
if __name__=='__main__':main()
