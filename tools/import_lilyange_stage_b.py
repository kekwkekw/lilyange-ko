"""Import approved/reviewed source pairs into a new CDN, preserving the base.

Only observed API paths and source-guarded Naninovel fragments are published.
Community/news translations remain separate hash-keyed reference files.
"""
from pathlib import Path
from collections import Counter,defaultdict
from datetime import datetime,timezone
import argparse,copy,hashlib,json,re,shutil,sys

def rows(p):
 with Path(p).open(encoding='utf-8-sig') as f:
  for s in f:
   if s.strip():yield json.loads(s)
def read(p):return json.loads(Path(p).read_text(encoding='utf-8-sig'))
def digest(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()
def shas(s):return hashlib.sha256(s.encode('utf8')).hexdigest()
def write(p,v,compact=False):
 p=Path(p);p.parent.mkdir(parents=True,exist_ok=True)
 p.write_bytes((json.dumps(v,ensure_ascii=False,**({'separators':(',',':')} if compact else {'indent':2}))+'\n').encode('utf8'))
def wr(p,rr):
 p=Path(p);p.parent.mkdir(parents=True,exist_ok=True)
 with p.open('w',encoding='utf8',newline='\n') as f:
  for r in rr:f.write(json.dumps(r,ensure_ascii=False,separators=(',',':'))+'\n')
def ref(p,relative):return {'path':relative,'sha256':digest(p),'bytes':p.stat().st_size}
def norm(p):return p.removeprefix('$.').replace('[]','[*]')

def main():
 pa=argparse.ArgumentParser();pa.add_argument('--base',type=Path,required=True);pa.add_argument('--handoff',type=Path,required=True);pa.add_argument('--adoption',type=Path,required=True);pa.add_argument('--master',type=Path,required=True);pa.add_argument('--crawler-root',type=Path,required=True);pa.add_argument('--out',type=Path,required=True);pa.add_argument('--audit',type=Path,required=True);a=pa.parse_args()
 sys.path.insert(0,str(a.base/'tools'))
 from build_lilytrans_cdn import verify_output,scenario_group_for,sanitize_filename
 def load_master(directory):
  root=Path(directory).resolve();m=read(root/'manifest.json')
  if m.get('stage')!='unified-master' or m.get('status')!='COMPLETE':raise ValueError('Expected complete unified master')
  for name,entry in m['files'].items():
   p=(root/name).resolve()
   if not p.is_relative_to(root) or p.stat().st_size!=entry['bytes'] or digest(p)!=entry['sha256']:raise ValueError('Master artifact integrity failure')
  return list(rows(root/'records.jsonl'))
 assert not a.out.exists(),'Output must be a new directory'
 pre=verify_output(a.base);assert pre['ok'],pre
 manifest=read(a.base/'manifest.json');index=read(a.base/manifest['core']['scenario_index']['path'])
 paths={'manifest.json',manifest['images']['path']};paths.update(r['path'] for r in manifest['core'].values());paths.update(r['path'] for r in index.values())
 if manifest.get('font'):paths.add(manifest['font']['path'])
 for f in manifest.get('fonts',[]):paths.add(f['path'])
 for relative in sorted(paths):
  src=(a.base/relative).resolve();dst=(a.out/relative).resolve();assert src.is_relative_to(a.base.resolve()) and dst.is_relative_to(a.out.resolve())
  dst.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(src,dst)
 core={k:read(a.out/v['path']) for k,v in manifest['core'].items()}
 original_core=copy.deepcopy(core);ui=core['ui'];names=core['names'];api=core['api_dict']
 accepted={r['source_id']:r for r in rows(a.adoption/'qa/stage_b_reconstructed_sources.jsonl') if r['status']=='accepted'}
 withheld={r['source_id'] for r in rows(a.adoption/'qa/stage_b_reconstructed_sources.jsonl') if r['status']!='accepted'}
 prepared=list(rows(a.handoff/'input/prepared_reuse.jsonl'))
 master=load_master(a.master);byrecord={r['record_id']:r for r in master};by_jp=defaultdict(list)
 for r in master:by_jp[r['source_jp']].append(r)
 placements={r['source_id']:r['contexts'] for r in rows(a.handoff/'input/placements.jsonl')}
 selected=[]
 for r in master:
  sid=shas(r['source_jp']);x=accepted.get(sid)
  if x:selected.append((r,x['translation_ko'],'stage_b'))
 for p in prepared:
  if p.get('record_id') in byrecord:
   r=byrecord[p['record_id']];assert r['source_jp']==p['source_jp'];selected.append((r,p['translation_ko'],'prepared_reuse'))
  else:
   for r in by_jp.get(p['source_jp'],[]):
    if shas(r['source_jp']) not in withheld:selected.append((r,p['translation_ko'],'prepared_reuse'))
 changes=[];conflicts=[];counts=Counter();categories=defaultdict(Counter);published_ids=set()
 def insert(mapping,jp,ko,target,kind):
  old=mapping.get(jp)
  if old is not None:
   if old!=ko:conflicts.append({'target':target,'source_sha256':shas(jp),'existing':old,'candidate':ko,'kind':kind});counts['existing_conflict_preserved']+=1
   else:counts['existing_equal']+=1
   return False
  mapping[jp]=ko;changes.append({'target':target,'source_sha256':shas(jp),'translation_ko':ko,'kind':kind});counts[kind+'_added']+=1;published_ids.add(shas(jp));return True
 for r,ko,kind in selected:
  cat=r['category'];jp=r['source_jp'];sid=shas(jp)
  if cat=='scenarios':continue
  assert sid not in withheld
  if r.get('source_tier') not in ('official_public_anonymous','official_authenticated_sanitized'):continue
  observed=[]
  if r.get('endpoint') and r.get('path_pattern'):observed.append(r)
  observed.extend(o for o in r.get('observations',[]) if o.get('source_tier','').startswith('official') and o.get('endpoint') and o.get('path_pattern'))
  for c in placements.get(sid,[]):
   if c.get('source_tier','').startswith('official'):
    if c.get('endpoint') and c.get('path_pattern'):observed.append(c)
    observed.extend(c.get('additional_paths',[]))
  for o in observed:
   ep=o['endpoint'];path=norm(o['path_pattern'])
   if '*' in ep or path=='*':raise ValueError('Generic response replacement is not an observed path')
   if insert(api.setdefault(ep,{}).setdefault(path,{}),jp,ko,'api:'+ep+':'+path,'api'):categories[cat]['api_added']+=1
  if cat in ('character_names','skills','equipment','items','live_ui','static_ui'):
   if insert(ui,jp,ko,'ui','ui'):categories[cat]['ui_added']+=1
  if cat=='character_names':
   if insert(names,jp,ko,'names','names'):categories[cat]['names_added']+=1
 # Resolve scenarios against the raw extracted command at the observed position.
 scenario_targets={}
 for r,ko,kind in selected:
  if r['category']=='scenarios':scenario_targets[(r['script'],r['line_index'],r['inline_index'])]=(r,ko,kind)
 scenario_docs={};raw_cache={};scenario_audit=[];seen_scenario=set()
 text_export=a.crawler_root/'text_exports/LilyAnge-Text-20261128/official/scenarios/dialogue.jsonl'
 for observed in rows(text_export):
  key=(observed['script'],observed['line_index'],observed['inline_index'])
  if key not in scenario_targets or key in seen_scenario:continue
  r,ko,kind=scenario_targets[key]
  if observed['text']!=r['source_jp']:continue
  origin=observed.get('origin',{}).get('input','')
  path=(a.crawler_root/Path(origin)).resolve()
  if not path.is_relative_to(a.crawler_root.resolve()) or not path.is_file():continue
  if path not in raw_cache:
   raw_cache[path]={}
   for raw in rows(path):
    spot=raw.get('playback_spot') or {};k=(spot.get('scriptName'),spot.get('lineIndex'),spot.get('inlineIndex'))
    if raw.get('command_class')=='PrintText':raw_cache[path][k]=raw
  raw=raw_cache[path].get(key)
  if not raw:continue
  jp=r['source_jp'];mode=1 if '{G_PlayerName}' in jp or '{PLAYER_NAME}' in jp else 0
  guard=shas(jp.replace('{G_PlayerName}','{PLAYER_NAME}') if mode else jp)
  raw_guard=raw.get('source_guard_sha256_player_template') if mode else raw.get('source_guard_sha256_exact')
  if guard!=raw_guard:scenario_audit.append({'script':key[0],'key':f'{key[1]}:{key[2]}','action':'guard_evidence_mismatch'});continue
  script=key[0];fkey=f'{key[1]}:{key[2]}'
  if script not in index:
   relative=f'translations/ko/scenarios/{scenario_group_for(script)}/{sanitize_filename(script)}.json';index[script]={'path':relative};scenario_docs[script]={'script':script,'fragments':{}}
  if script not in scenario_docs:scenario_docs[script]=read(a.out/index[script]['path'])
  frags=scenario_docs[script]['fragments']
  payload={'lh':raw.get('line_hash') or '', 'm':mode,'g':guard,'t':ko.replace('{G_PlayerName}','{PLAYER_NAME}') if mode else ko}
  if fkey in frags:
   counts['scenario_existing_preserved']+=1
   if frags[fkey]!=payload:scenario_audit.append({'script':script,'key':fkey,'action':'existing_preserved','same_guard':frags[fkey].get('g')==guard})
  else:
   frags[fkey]=payload;counts['scenario_fragments_added']+=1;published_ids.add(shas(jp));scenario_audit.append({'script':script,'key':fkey,'action':'added','source_sha256':shas(jp),'mode':mode})
  seen_scenario.add(key)
 for key in sorted(set(scenario_targets)-seen_scenario):scenario_audit.append({'script':key[0],'key':f'{key[1]}:{key[2]}','action':'no_verified_raw_guard'})
 for script,doc in scenario_docs.items():
  rel=index[script]['path'];write(a.out/rel,doc,True);index[script]=ref(a.out/rel,rel)|{'count':len(doc['fragments'])}
 # News/community have translations but no invented runtime hooks.
 news=[];community=[]
 for sid,s in accepted.items():
  x={'source_id':sid,'translation_ko':s['translation_ko'],'categories':s['categories']}
  if all(c.startswith('community_') for c in s['categories']):community.append(x)
  elif any(c in ('news','news_titles') for c in s['categories']):news.append(x)
 wr(a.out/'translations/ko/reference/news.jsonl',news);wr(a.out/'translations/ko/reference/community.jsonl',community)
 # Preserve every existing dictionary row and fragment, including dirty-worktree Stage 4.
 def subset(old,new):
  if isinstance(old,dict):
   for k,v in old.items():assert k in new;subset(v,new[k])
  else:assert old==new
 for k in ('ui','names','api_dict'):subset(original_core[k],core[k])
 for k in ('ui','names','api_dict'):
  relative=manifest['core'][k]['path'];write(a.out/relative,core[k]);manifest['core'][k]=ref(a.out/relative,relative)
 relative=manifest['core']['scenario_index']['path'];write(a.out/relative,index,True);manifest['core']['scenario_index']=ref(a.out/relative,relative)
 manifest['generated_at']=datetime.now(timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
 manifest['stats'].update(ui_entries=len(ui),names_entries=len(names),api_dict_endpoints=len(api),api_dict_entries=sum(len(d) for paths in api.values() for d in paths.values()),scenario_scripts=len(index),scenario_fragments=sum(i['count'] for i in index.values()))
 manifest['stage_b']={'input_result_sha256':digest(a.adoption/'adopted_stage_b_results.jsonl'),'base_manifest_sha256':digest(a.base/'manifest.json'),'hold_policy_sha256':digest(a.handoff/'policy/HOLD_POLICY_FROZEN.md'),'project_provisional_units':191,'withheld_units':55,'counts':dict(counts)}
 manifest['reference_texts']={k:ref(a.out/f'translations/ko/reference/{k}.jsonl',f'translations/ko/reference/{k}.jsonl') for k in ('news','community')}
 write(a.out/'manifest.json',manifest)
 verification=verify_output(a.out);assert verification['ok'],verification
 summary={'schema':'lilyange-stage-b-import-v1','base':str(a.base),'candidate':str(a.out),'counts':dict(counts),'category_counts':dict(categories),'accepted_original_sources':len(accepted),'withheld_original_sources':len(withheld),'new_runtime_source_ids':len(published_ids),'news_reference_sources':len(news),'community_reference_sources':len(community),'scenario_targets':len(scenario_targets),'scenario_verified_positions':len(seen_scenario),'conflict_records_preserved':len(conflicts),'before_stats':read(a.base/'manifest.json')['stats'],'after_stats':manifest['stats'],'verification':verification,'manifest_sha256':digest(a.out/'manifest.json')}
 a.audit.mkdir(parents=True,exist_ok=True);write(a.audit/'IMPORT_REPORT.json',summary);wr(a.audit/'changes.jsonl',changes);wr(a.audit/'preserved_conflicts.jsonl',conflicts);wr(a.audit/'scenario_audit.jsonl',scenario_audit)
 print(json.dumps(summary,ensure_ascii=False,indent=2))
if __name__=='__main__':main()
