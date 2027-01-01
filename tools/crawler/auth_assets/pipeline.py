from __future__ import annotations
import base64
from collections import Counter, defaultdict
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import tempfile
from urllib.parse import urlsplit, parse_qsl
from . import contract as c
from . import carnival

PUBLIC='official_public_anonymous'
COMMUNITY='community_wiki_not_official_master'

def read(path):return c.loads(Path(path).read_bytes())
def rows(path):
    with Path(path).open(encoding='utf-8') as f:
        for line in f:
            if line.strip():yield c.loads(line)
def write(path,value):Path(path).write_bytes(c.compact(value)+b'\n')
def write_rows(path,values):
    with Path(path).open('wb') as f:
        for row in values:f.write(c.compact(row)+b'\n')
def file_ref(path):
    p=Path(path);return {'path':str(p.resolve()),'sha256':c.digest(p.read_bytes()),'bytes':p.stat().st_size}
def checked_file(root,rel,ref):
    p=(Path(root)/rel).resolve()
    if not p.is_relative_to(Path(root).resolve()):raise ValueError('Artifact escapes root')
    if p.stat().st_size!=ref['bytes'] or c.digest(p.read_bytes())!=ref['sha256']:raise ValueError('Artifact SHA-256 mismatch: '+rel)
    return p
def verify_stage(path):
    m=read(Path(path)/'manifest.json')
    if m.get('schema')!='lilyange-hybrid-stage-v1' or m.get('status')!='COMPLETE':raise ValueError('Invalid hybrid stage manifest')
    for name,ref in m['files'].items():checked_file(path,name,ref)
    return m

def publish(root,name,inputs,producer):
    """Completed stages are immutable; failures never publish a success manifest."""
    root=Path(root);root.mkdir(parents=True,exist_ok=True);dst=root/name
    tool_hashes={Path(p).name:c.digest(Path(p).read_bytes()) for p in (__file__,c.__file__)}
    signature=c.digest(c.compact({'inputs':inputs,'policy':c.POLICY_HASH,'version':'0.2.0','tools':tool_hashes}))
    if dst.exists():
        existing=verify_stage(dst)
        if existing['input_signature']!=signature:raise ValueError('Inputs changed within run; choose a new run ID')
        return existing
    with tempfile.TemporaryDirectory(prefix='.'+name+'-',dir=root) as temp:
        work=Path(temp);summary=producer(work)
        files={p.relative_to(work).as_posix():{'sha256':c.digest(p.read_bytes()),'bytes':p.stat().st_size} for p in sorted(work.rglob('*')) if p.is_file()}
        m={'schema':'lilyange-hybrid-stage-v1','stage':name,'status':'COMPLETE','version':'0.2.0','input_signature':signature,
           'policy_sha256':c.POLICY_HASH,'tool_sha256':tool_hashes,'inputs':inputs,'files':files,'summary':summary,'full_game_coverage_proven':False}
        write(work/'manifest.json',m)
        # Rename a ready sibling directory; TemporaryDirectory cleanup only sees the old name.
        os.rename(work,dst)
    return m

JP_RE=re.compile(r'[\u3040-\u30ff\u3400-\u9fff\uff66-\uff9f]')
BROAD_TEXT_FIELDS={
    'name','chara_name','ability_name','description','title','text','word',
    'stage_name','chapter_name','item_name','item_description','conditions_name',
    'banner_date','gacha_ticket_name','get_location_txt','getLocationTxt',
    'detail','message','summary','label','caption','comment','subtitle','reason',
}

def _infer_broad_category(endpoint, path_pattern, key, info_type=None):
    ep=endpoint.lower()
    low_pat=path_pattern.lower()
    if 'character_ability_info' in ep or re.search(r'(?:^|\.)(?:next_)?(?:ult|passive)_(?:group|list)|(?:^|\.)ability_(?:name|set[123])(?:\.|$)',low_pat):
        return 'skills'
    if 'equipment_book' in ep or 'equipment' in low_pat:
        return 'equipment'
    if 'character_book' in ep:
        if key in ('chara_name','name') and 'character_info' not in low_pat:
            return 'character_names'
        if 'character_info' in low_pat:
            return 'character_profiles' if info_type in range(2001,2008) else 'character_voice_lines'
    if key in ('chara_name',) or low_pat.endswith(('home_chara[*].name','random_candidate_list[*].name','user_character_list[*].name')):
        return 'character_names'
    return 'live_ui'

def normalize_broad_capture(capture, schema_acc=None):
    endpoint=capture['endpoint'];out=[];assets=[]
    if endpoint in carnival.ROUTES:
        capture = dict(capture, payload=carnival.project(endpoint, capture['payload']))
    def record_schema(pattern, kind):
        if schema_acc is None:return
        ep_map=schema_acc.setdefault(endpoint,{})
        st=ep_map.setdefault(pattern,{'types':set(),'count':0})
        st['types'].add(kind);st['count']+=1

    def walk(node, path='$', pattern='$', context=(), info=None, key=''):
        if node is None:
            record_schema(pattern,'null');return
        if isinstance(node,dict):
            record_schema(pattern,'object')
            next_ctx=context
            if type(node.get('m_character_id')) is int:
                next_ctx=context+(('character',str(node['m_character_id'])),)
            elif type(node.get('equipment_id')) is int:
                next_ctx=context+(('equipment',str(node['equipment_id'])),)
            elif type(node.get('achievement_id')) is int:
                next_ctx=context+(('achievement',str(node['achievement_id'])),)
            elif type(node.get('badge_id')) is int:
                next_ctx=context+(('badge',str(node['badge_id'])),)
            elif type(node.get('id')) is int:
                # Nested story/info/effect IDs are not their owner's character ID.
                if 'info_type' in node:kind='character_info'
                elif re.fullmatch(r'ability_set[123]',key):kind='effect'
                elif 'ability_level' in node or (key in ('skill','ultimate') and 'ability_name' in node):kind='ability'
                elif 'chara_name' in node or key in ('characters_book','character_list'):kind='character'
                elif 'equipment' in key.lower():kind='equipment'
                else:kind=key or 'item'
                next_ctx=context+((kind,str(node['id'])),)
            if type(node.get('ability_level')) is int:
                next_ctx=next_ctx+(('ability_level',str(node['ability_level'])),)
            if 'info_type' in node and isinstance(node['info_type'],int):
                info=node['info_type']
            for k,v in node.items():
                is_num_key=bool(re.fullmatch(r'[0-9]{1,12}',str(k)))
                next_pat=pattern+'[*]' if is_num_key else pattern+'.'+str(k)
                walk(v, path+'.'+str(k), next_pat, next_ctx, info, str(k))
        elif isinstance(node,list):
            record_schema(pattern,'array')
            for idx,v in enumerate(node):
                walk(v, f'{path}[{idx}]', pattern+'[*]', context, info, key)
        elif isinstance(node,bool):
            record_schema(pattern,'boolean')
        elif isinstance(node,(int,float)):
            record_schema(pattern,'number')
        elif isinstance(node,str):
            record_schema(pattern,'string')
            if not node.strip():return
            # Inventory observed URLs even when their host is not yet recognized.
            # Unclassified references are data only, never downloader inputs.
            matches=list(c.URL_RE.finditer(node))
            for match in matches:
                observed=c.clean_observed_url(match.group())
                if not observed:continue
                try:
                    clean_url=c.safe_url(observed);recognized=True
                except ValueError:
                    clean_url=observed;recognized=False
                assets.append({'url':clean_url,'endpoint':endpoint,'json_path':path,
                               'recognized_static':recognized,
                               'source_tier':c.TIER,'input_sha256':capture['input_sha256'],
                               'raw_sha256':capture['input_sha256'],'hash_scope':'capture_or_har_input_file'})
            if matches and len(matches)==1 and matches[0].span()==(0,len(node)):return
            if key in BROAD_TEXT_FIELDS or JP_RE.search(node):
                pat_clean=pattern.removeprefix('$.')
                category=_infer_broad_category(endpoint, pat_clean, key, info)
                ids=dict(context);selector=capture['selectors']
                charid=ids.get('character') or selector.get('character_id') or selector.get('chara_id')
                entity='/'.join(k+':'+v for k,v in context) or 'selectors:'+json.dumps(selector,sort_keys=True,separators=(',',':'))
                row={'category':category,'entity_id':entity,'field':pattern,'source_jp':node,'source_tier':c.TIER,
                     'endpoint':endpoint,'json_path':path,'path_pattern':pat_clean,'selectors':selector,
                     'input_sha256':capture['input_sha256'],'capture_mode':'broad'}
                if charid and str(charid).isdigit():row['character_id']=int(charid)
                if endpoint in ('/total_war_detail','/total_war_index','/event_quest_special'):
                    for field in ('quest_stage_id','quest_id'):
                        v=selector.get(field)
                        if re.fullmatch('[0-9]{1,12}',str(v)):row[field]=int(v)
                if info is not None:row['info_type']=info
                if 'equipment' in ids and str(ids['equipment']).isdigit():row['equipment_id']=int(ids['equipment'])
                if 'ability' in ids and str(ids['ability']).isdigit():row['ability_id']=int(ids['ability'])
                if 'ability_level' in ids and str(ids['ability_level']).isdigit():row['ability_level']=int(ids['ability_level'])
                if 'effect' in ids and str(ids['effect']).isdigit():row['effect_id']=int(ids['effect'])
                if 'achievement' in ids:row['achievement_id']=int(ids['achievement'])
                if 'badge' in ids:row['badge_id']=int(ids['badge'])
                out.append(row)
    walk(capture['payload'])
    # Preserve known character/ability/equipment identities. A broad heuristic
    # must not reinterpret a nested ability ID as its owning character's ID.
    if endpoint in c.POLICY['endpoints'] and isinstance(capture['payload'],dict):
        try:
            # Broad bodies contain fields absent from the reviewed schema (for
            # example ability_lock). Project only this identity-overlay input;
            # keep the full broad body and its observations above unchanged.
            projected=c.validate_payload(endpoint,capture['payload'],strict=False)
            known,_=normalize_capture({**capture,'broad':False,'payload':projected})
        except (ValueError,TypeError,KeyError,AttributeError):
            known=[]  # An unseen shape remains observable; it is not a gate.
        by_path={(r['json_path'],r['source_jp']):r for r in known}
        for row in out:
            old=by_path.get((row['json_path'],row['source_jp']))
            if old:
                for field in ('category','entity_id','character_id','equipment_id','info_type'):
                    row.pop(field,None)
                    if field in old:row[field]=old[field]
    return out,assets

def normalize_capture(capture, schema_acc=None):
    records, assets = _normalize_capture(capture, schema_acc)
    if capture['endpoint'] == '/home_index':
        canvas = capture['payload'].get('home_canvas') or {}
        for row in records:
            m = re.fullmatch(r'\$\.home_canvas\.(home_chara|random_candidate_list)\[(\d+)\]\.text\.(\d{1,8})', row['json_path'])
            if not m:
                continue
            items = canvas.get(m[1]) if isinstance(canvas, dict) else None
            if not isinstance(items, list) or int(m[2]) >= len(items):
                continue
            item = items[int(m[2])]
            cid = item.get('target_id') if isinstance(item, dict) else None
            if type(cid) is int and cid > 0:
                row.update(character_id=cid, info_type=int(m[3]),
                           entity_id=f'character:{cid}/info_type:{int(m[3])}')
    return records, assets

def _normalize_capture(capture, schema_acc=None):
    if capture.get('broad') or capture['endpoint'] not in c.POLICY['endpoints']:
        return normalize_broad_capture(capture, schema_acc=schema_acc)
    endpoint=capture['endpoint'];spec=c.POLICY['endpoints'][endpoint];out=[];assets=[]
    def walk(node,spec,path='$',pattern='$',context=(),info=None):
        if node is None:return
        if 'properties' in spec:
            if spec.get('entity'):
                ent=spec['entity'];identity=node.get(ent['key'])
                if identity is not None:context=context+((ent['kind'],str(identity)),)
            if 'info_type' in node:info=node['info_type']
            for k,v in node.items():walk(v,spec['properties'][k],path+'.'+k,pattern+'.'+k,context,info)
        elif 'elements' in spec:
            for key,v in (enumerate(node) if isinstance(node,list) else node.items()):
                suffix=f'[{key}]' if isinstance(node,list) else '.'+str(key)
                walk(v,spec['elements'],path+suffix,pattern+'[*]',context,info)
        elif spec['type']=='url' and node:
            pointer='/'+'/'.join(re.findall(r'[^.\[\]$]+',path))
            assets.append({'url':node,'endpoint':endpoint,'json_path':path,'json_pointer':pointer,
                           'source_tier':c.TIER,'input_sha256':capture['input_sha256'],
                           'raw_sha256':capture['input_sha256'],'hash_scope':'capture_or_har_input_file'})
        elif spec.get('category') and isinstance(node,str) and node.strip():
            category=spec['category']
            if category=='character_info':category='character_profiles' if info in range(2001,2008) else 'character_voice_lines'
            ids=dict(context);selector=capture['selectors'];charid=ids.get('character') or selector.get('character_id') or selector.get('chara_id')
            entity='/'.join(k+':'+v for k,v in context) or 'selectors:'+json.dumps(selector,sort_keys=True,separators=(',',':'))
            row={'category':category,'entity_id':entity,'field':pattern,'source_jp':node,'source_tier':c.TIER,
                 'endpoint':endpoint,'json_path':path,'path_pattern':pattern.removeprefix('$.'),'selectors':selector,
                 'input_sha256':capture['input_sha256']}
            if charid:row['character_id']=int(charid)
            if info is not None:row['info_type']=info
            if 'equipment' in ids:row['equipment_id']=int(ids['equipment'])
            out.append(row)
    walk(capture['payload'],spec)
    return out,assets

def read_har(path, broad=True):
    raw=Path(path).read_bytes()
    # The response-size bound applies per response, not to an entire session HAR.
    doc=json.loads(raw,object_pairs_hook=c.no_duplicates);entries=doc.get('log',{}).get('entries')
    if not isinstance(entries,list):raise ValueError('HAR log.entries missing')
    captures=[];skipped=Counter()
    for index,entry in enumerate(entries):
        req=entry.get('request',{});resp=entry.get('response',{});u=urlsplit(req.get('url',''))
        ep='/'+u.path.rstrip('/').rsplit('/',1)[-1]
        if u.scheme!='https' or u.hostname!='lilyange.saikyo.biz' or u.username or u.password or u.port not in (None,443):
            skipped['outside_game_host']+=1;continue
        if c.is_blocked_auth_endpoint(ep):
            skipped['blocked_auth_endpoint']+=1;continue
        in_policy=ep in c.POLICY['endpoints']
        if not in_policy and not broad:
            skipped['outside_reviewed_endpoints']+=1;continue
        if req.get('method') not in ('GET','POST') or not 200<=resp.get('status',0)<300:
            skipped['non_success_response']+=1;continue
        content=resp.get('content',{})
        mime=content.get('mimeType','').lower()
        if not any(t in mime for t in ('json','text/plain','text/html')):
            skipped['non_text_response']+=1;continue
        body=content.get('text')
        if not isinstance(body,str):
            skipped['missing_response_body']+=1;continue
        if content.get('encoding')=='base64':
            try:body=base64.b64decode(body,validate=True)
            except ValueError:
                skipped['invalid_body_encoding']+=1;continue
        elif content.get('encoding'):
            skipped['unsupported_body_encoding']+=1;continue
        try:
            parsed_body=c.loads(body)
        except (ValueError, UnicodeDecodeError):
            # A successful login/region/error HTML page is not a data response.
            skipped['unreadable_response' if 'json' in mime else 'non_json_response']+=1
            continue
        if not isinstance(parsed_body,(dict,list)):
            skipped['non_structured_response']+=1;continue
        post=req.get('postData',{});form=[]
        if post.get('params'):form=[(x.get('name',''),x.get('value','')) for x in post['params']]
        elif post.get('text'):
            if 'json' in post.get('mimeType',''):
                try:
                    post_json=c.loads(post['text']);form=list(post_json.items()) if isinstance(post_json,dict) else []
                except ValueError:skipped['request_selectors_unparsed']+=1
            elif 'x-www-form-urlencoded' in post.get('mimeType',''):form=parse_qsl(post['text'])
            else:skipped['request_selectors_unparsed']+=1
        if in_policy and not broad:
            payload=c.validate_payload(ep,parsed_body,strict=False)
            selected=c.selectors(req.get('url',''),form)
            is_broad_entry=False
        else:
            payload=c.sanitize_broad_payload(parsed_body)
            c.validate_broad_payload(ep,payload)
            selected=c.broad_selectors(req.get('url',''),form)
            is_broad_entry=True
        captures.append({'endpoint':ep,'selectors':selected,'payload':payload,'input_sha256':c.digest(raw),
                         'legacy_projected':False,'broad':is_broad_entry,'har_entry_index':index,'captured_at_utc':entry.get('startedDateTime')})
    return captures,dict(skipped)

def auth_import(root,capture_dir=None,hars=(),allow_legacy=False):
    paths=sorted(Path(capture_dir).glob('*.sanitized.json')) if capture_dir else []
    harpaths=[Path(p) for p in hars]
    if not paths and not harpaths:raise ValueError('Supply nonempty --auth-capture-dir or --har')
    inputs={'captures':[file_ref(p) for p in paths],'hars':[file_ref(p) for p in harpaths],'allow_legacy_v1':allow_legacy}
    def produce(work):
        captures=[];rejected=[];skipped=Counter()
        for path in paths:
            try:captures.append(c.read_capture(path,allow_legacy))
            except (ValueError,KeyError,TypeError,UnicodeDecodeError) as ex:
                rejected.append({'file':path.name,'reason':str(ex)})
        for path in harpaths:
            values,reasons=read_har(path);captures.extend(values);skipped.update(reasons)
        if not captures:raise ValueError('No importable responses: '+str(rejected[:3]))
        (work/'payloads').mkdir();records=[];assets=[];seen=set();counts=Counter();legacy=0;broad_count=0;schema_acc={}
        for cap in captures:
            identity=c.digest(c.compact({'endpoint':cap['endpoint'],'selectors':cap['selectors'],'payload':cap['payload']}))
            if identity in seen:continue
            seen.add(identity);legacy+=cap['legacy_projected'];counts[cap['endpoint']]+=1
            is_broad=bool(cap.get('broad')) or cap['endpoint'] not in c.POLICY['endpoints']
            broad_count+=int(is_broad)
            env=c.envelope_broad(cap['endpoint'],cap['payload'],cap['selectors'],cap['captured_at_utc']) if is_broad else c.envelope(cap['endpoint'],cap['payload'],cap['selectors'],cap['captured_at_utc'])
            write(work/'payloads'/(identity+'.sanitized.json'),env)
            rr,aa=normalize_capture(cap, schema_acc=schema_acc);records.extend(rr);assets.extend(aa)
        write_rows(work/'records.jsonl',records)
        write(work/'rejected_inputs.json',rejected)
        schema_summary={
            ep:{pat:{'types':sorted(st['types']),'count':st['count']} for pat,st in sorted(pmap.items())}
            for ep,pmap in sorted(schema_acc.items())
        }
        write(work/'endpoint_schema_summary.json',{'schema':'lilyange-endpoint-schema-summary-v1','endpoints':schema_summary})
        urlmap={};unclassified=[]
        for r in assets:
            if not r.get('recognized_static',True):
                unclassified.append(r);continue
            urlmap.setdefault(r['url'],{'url':r['url'],'status':'referenced_only','observations':[]})['observations'].append({k:v for k,v in r.items() if k!='url'})
        inventory={'schema':'lilyange-api-url-inventory-v1','network_requests':0,'complete_game_coverage_proven':False,'items':[urlmap[k] for k in sorted(urlmap)],'unique_asset_urls':len(urlmap),'unclassified_url_references':unclassified}
        write(work/'asset_inventory.json',inventory)
        result={'captures':len(seen),'rejected_captures':len(rejected),'input_complete':not rejected,'broad_captures':broad_count,'endpoints':dict(counts),'legacy_projected':legacy,'records':len(records),'categories':dict(Counter(r['category'] for r in records)),
                'asset_urls':len(urlmap),'unclassified_url_references':len(unclassified),'har_skipped':dict(skipped),'reviewed_endpoints':sorted(c.POLICY['endpoints']),'observed_endpoints':sorted(counts)}
        write(work/'report.json',result);return result
    return publish(root,'auth-import',inputs,produce)

PUBLIC_FILES={
 'scenarios/dialogue.jsonl':'scenarios','scenarios/choices.jsonl':'scenarios','skills.jsonl':'skills',
 'character_name_candidates.jsonl':'character_names','event_character_names.jsonl':'character_names',
 'equipment/from_boxes.jsonl':'equipment','equipment/from_news.jsonl':'equipment',
 'ui/builtin.jsonl':'static_ui','ui/remote.jsonl':'static_ui','guide.jsonl':'live_ui',
 'box_rewards.jsonl':'items','social_profiles.jsonl':'character_profiles','event_special.jsonl':'live_ui','news.jsonl':'news'}

def public_records(directory):
    directory=Path(directory);directory=directory/'official' if (directory/'official').is_dir() else directory
    for rel,category in PUBLIC_FILES.items():
        path=directory/rel
        if not path.exists():continue
        sha=c.digest(path.read_bytes())
        for n,r in enumerate(rows(path),1):
            text=r.get('source_jp',r.get('text',r.get('source')))
            if not isinstance(text,str) or not text.strip():continue
            pointer=r.get('json_pointer','')
            parts=[p for p in pointer.split('/') if p]
            pattern=''
            for part in parts:pattern+=('[*]' if part.isdigit() else ('.' if pattern else '')+part)
            endpoint='/'+r['endpoint'].strip('/') if r.get('endpoint') else ''
            entity_id=str(r.get('character_id') or r.get('equipment_id') or r.get('stable_key') or f'{rel}:{n}')
            if category=='skills':entity_id+=f"/ability:{r.get('ability_id')}/level:{r.get('ability_level')}"
            row={'category':category,'entity_id':entity_id,
                 'field':pattern if category=='skills' and pattern else r.get('field','text'),'source_jp':text,'source_tier':PUBLIC,'endpoint':endpoint,'path_pattern':pattern,
                 'json_path':pointer,'input_sha256':sha,'input_file':rel,'input_line':n}
            for k in ('character_id','equipment_id','ability_id','ability_level','script','line_index','inline_index','selected','selection_kind','canonical_game_display_name_proven','text_basis','channel'):
                if k in r:row[k]=r[k]
            for k in ('source_sha256','raw_response_sha256'):
                if re.fullmatch('[0-9a-f]{64}',str(r.get(k,''))):row[k]=r[k]
            # These are selected static source fields only; no original request/account structure is propagated.
            yield row

def unified_master(root,public_dir=None):
    root=Path(root);auth=verify_stage(root/'auth-import')
    inputs={'auth_manifest':file_ref(root/'auth-import/manifest.json')}
    if public_dir:
        base=Path(public_dir);base=base/'official' if (base/'official').exists() else base
        inputs['public_files']=[file_ref(base/r) for r in PUBLIC_FILES if (base/r).is_file()]
    def produce(work):
        merged={};field_values=defaultdict(set)
        master_tables={'characters':defaultdict(dict),'equipment':defaultdict(dict)}
        for rel in auth['files']:
            if not rel.startswith('payloads/'):continue
            captured=c.read_capture(root/'auth-import'/rel)
            if not isinstance(captured['payload'],dict):continue
            for name,key in [('characters','characters_book'),('equipment','equipment_book')]:
                book=captured['payload'].get(key,[])
                book=book.values() if isinstance(book,dict) else book if isinstance(book,list) else []
                for row in book:
                    if not isinstance(row,dict) or type(row.get('id')) is not int:continue
                    variant=c.digest(c.compact(row))
                    item=master_tables[name][row['id']].setdefault(variant,{'data':row,'observations':[]})
                    item['observations'].append({'source_tier':c.TIER,'endpoint':captured['endpoint'],
                                                 'sanitized_capture_sha256':captured['input_sha256']})
        allrows=list(rows(root/'auth-import/records.jsonl'))
        if public_dir:allrows.extend(public_records(public_dir))
        names=defaultdict(list)
        for r in allrows:
            if r['source_tier'] not in (PUBLIC,c.TIER):raise ValueError('Non-official tier requires separate review')
            if r['category']=='character_names' and r.get('character_id'):
                # Event/item name candidates are advisory; authenticated book names win explicitly.
                if r['source_tier']==c.TIER or r.get('selected'):names[int(r['character_id'])].append(r)
            key=(r['category'],r['source_tier'],r.get('endpoint',''),r['entity_id'],r['field'],r['source_jp'])
            stable=c.digest(c.compact(key));origin={k:v for k,v in r.items() if k not in ('source_jp','category','entity_id','field')}
            if stable not in merged:merged[stable]={**r,'record_id':stable,'observations':[]}
            merged[stable]['observations'].append(origin)
            field_values[key[:-1]].add(r['source_jp'])
        records=[merged[k] for k in sorted(merged)]
        write_rows(work/'records.jsonl',records)
        conflicts=[{'field_key':list(k),'source_values':sorted(v)} for k,v in sorted(field_values.items()) if len(v)>1]
        name_table=[]
        for cid,options in sorted(names.items()):
            authnames=sorted({r['source_jp'] for r in options if r['source_tier']==c.TIER});fallback=sorted({r['source_jp'] for r in options})
            candidates=authnames or fallback
            name_table.append({'character_id':cid,'source_jp':candidates[0] if len(candidates)==1 else None,
                               'official_display_name_proven':len(authnames)==1,'candidates':sorted(set(fallback)),
                               'conflict':len(candidates)>1,'series_ko':'성관' if any('(星冠)' in n for n in candidates) else None,
                               'observations':options})
        write(work/'character_names.json',name_table)
        for name,table in master_tables.items():
            # Conflicting observations are retained rather than silently picked by arrival order.
            write(work/(name+'_master.json'),[{'id':key,'conflict':len(variants)>1,'variants':list(variants.values())} for key,variants in sorted(table.items())])
        write_rows(work/'conflicts.jsonl',conflicts)
        for cat in sorted({r['category'] for r in records}):write_rows(work/(cat+'.jsonl'),(r for r in records if r['category']==cat))
        # Keep the downloader-compatible inventory, including authenticated-reference provenance.
        write(work/'asset_inventory.json',read(root/'auth-import/asset_inventory.json'))
        result={'records':len(records),'categories':dict(Counter(r['category'] for r in records)),
                'tiers':dict(Counter(r['source_tier'] for r in records)),'character_names':len(name_table),
                'confirmed_book_names':sum(r['official_display_name_proven'] for r in name_table),'conflicts':len(conflicts),
                'character_master_ids':len(master_tables['characters']),'equipment_master_ids':len(master_tables['equipment']),
                'community_auto_merge':False,'full_character_roster_completeness_proven':False}
        write(work/'report.json',result);return result
    return publish(root,'unified-master',inputs,produce)

def load_cdn(directory):
    root=Path(directory).resolve();manifest=read(root/'manifest.json');refs=[file_ref(root/'manifest.json')];core={}
    for k,ref in manifest['core'].items():
        p=checked_file(root,ref['path'],ref);core[k]=read(p);refs.append(file_ref(p))
    scenarios={}
    for script,ref in core['scenario_index'].items():
        p=checked_file(root,ref['path'],ref);d=read(p)
        if d.get('script')!=script or len(d['fragments'])!=ref['count']:raise ValueError('Scenario index mismatch')
        scenarios[script]=d['fragments'];refs.append(file_ref(p))
    return core,scenarios,refs

def normpath(value):return value.removeprefix('$.').replace('[]','[*]')
def translated(value):return isinstance(value,str) and bool(value.strip())

def delta_status(r,core,scenarios):
    source=r['source_jp'];ep=r.get('endpoint','');path=normpath(r.get('path_pattern',''))
    if r['category']=='scenarios':
        key=f"{r['line_index']}:{r['inline_index']}";frag=scenarios.get(r['script'],{}).get(key)
        if frag and translated(frag.get('t')):
            mode=frag.get('m');text=source.replace('{G_PlayerName}','{PLAYER_NAME}') if mode==1 else source
            if mode in (0,1) and frag.get('g') in {c.digest(text.encode()),c.digest(text.replace('\r\n','\n').encode())}:return 'covered_position_guard'
        return 'position_guard_mismatch' if frag else 'missing_position'
    for endpoint in (ep,'*') if ep else ():
        for p,mapping in core.get('api_dict',{}).get(endpoint,{}).items():
            if normpath(p)==path and translated(mapping.get(source)):return 'covered_api_path'
    if ep:
        for rule in core.get('api_templates',[]):
            if rule.get('endpoint') not in (ep,'*') or path not in [normpath(p) for p in rule.get('paths',[])]:continue
            normalized=source.translate(str.maketrans('０１２３４５６７８９','0123456789'))
            try:match=re.fullmatch(rule['source_regex'],normalized)
            except re.error:continue
            if match and rule.get('ko_format'):return 'covered_api_template'
    if r['category']=='static_ui' and translated(core.get('ui',{}).get(source)):return 'covered_ui'
    # Reusable dictionaries are candidates; they do not prove this endpoint/path is wired.
    for name in ('ui','names'):
        if translated(core.get(name,{}).get(source)):return 'dictionary_reuse_needs_mapping'
    for paths in core.get('api_dict',{}).values():
        if any(translated(m.get(source)) for m in paths.values()):return 'dictionary_reuse_needs_mapping'
    return 'new_source'

def delta_export(root,cdn_dir):
    root=Path(root);verify_stage(root/'unified-master');core,scenarios,refs=load_cdn(cdn_dir)
    inputs={'unified_manifest':file_ref(root/'unified-master/manifest.json'),'cdn':refs}
    def produce(work):
        categorized=defaultdict(list);states=defaultdict(Counter);unique=defaultdict(set);reuse=[];position=[]
        guards={frag.get('g') for frags in scenarios.values() for frag in frags.values() if translated(frag.get('t'))}
        for r in rows(root/'unified-master/records.jsonl'):
            status=delta_status(r,core,scenarios);states[r['category']][status]+=1
            if status.startswith('covered_'):continue
            row={**r,'cdn_status':status,'requires_translation':status=='new_source'}
            if r['category']=='scenarios':
                hashes={c.digest(t.encode()) for t in (r['source_jp'],r['source_jp'].replace('{G_PlayerName}','{PLAYER_NAME}'))}
                row['requires_translation']=not bool(hashes & guards)
                row['source_guard_elsewhere']=bool(hashes&guards)
                position.append(row)
            elif status=='dictionary_reuse_needs_mapping':reuse.append(row)
            group='untranslated_scenarios' if r['category']=='scenarios' else 'untranslated_skills' if r['category']=='skills' else 'untranslated_equipment_and_books' if r['category'] in ('equipment','character_names','character_profiles','character_voice_lines') else 'untranslated_live_ui'
            categorized[group].append(row)
            if row['requires_translation']:unique[r['category']].add(r['source_jp'])
        for group in ('untranslated_scenarios','untranslated_skills','untranslated_equipment_and_books','untranslated_live_ui'):write_rows(work/(group+'.jsonl'),categorized[group])
        write_rows(work/'dictionary_reuse_needs_mapping.jsonl',reuse)
        write_rows(work/'scenario_position_delta.jsonl',position)
        result={'category_states':{k:dict(v) for k,v in states.items()},'new_translation_unique_by_category':{k:len(v) for k,v in unique.items()},
                'new_translation_unique_union':len(set().union(*unique.values())) if unique else 0,
                'output_rows':{k:len(v) for k,v in categorized.items()},'cdn_verified_files':len(refs),
                'cdn_manifest_sha256':refs[0]['sha256'],'runtime_coverage_proven':False}
        write(work/'report.json',result);return result
    return publish(root,'delta-export',inputs,produce)

def execute(args):
    root=args.work_dir/'runs'/args.run_id/'hybrid'
    command=args.command
    if command in ('auth-import','hybrid-run'):auth_import(root,args.auth_capture_dir,args.har,args.allow_legacy_v1)
    if command in ('unified-master','hybrid-run'):unified_master(root,args.public_text_dir)
    if command in ('delta-export','hybrid-run'):
        if not args.cdn_dir:raise ValueError('--cdn-dir is required')
        delta_export(root,args.cdn_dir)
    stages={p.name:verify_stage(p)['summary'] for p in sorted(root.iterdir()) if p.is_dir() and not p.name.startswith('.')}
    return {'schema':'lilyange-hybrid-report-v1','root':str(root),'stages':stages,'full_game_coverage_proven':False}
