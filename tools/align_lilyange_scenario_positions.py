"""Relocate approved fragments only with unique current raw-source evidence."""
from pathlib import Path
from collections import defaultdict,Counter
import argparse,copy,hashlib,json

def read(p):return json.loads(Path(p).read_text(encoding='utf-8-sig'))
def rows(p):
 with Path(p).open(encoding='utf-8-sig') as f:
  for line in f:
   if line.strip():yield json.loads(line)
def sha(s):return hashlib.sha256(s.encode()).hexdigest()
def digest(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()
def write(p,x,compact=False):
 p=Path(p);p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes((json.dumps(x,ensure_ascii=False,**({'separators':(',',':')} if compact else {'indent':2}))+'\n').encode())
def main():
 p=argparse.ArgumentParser();p.add_argument('--base',type=Path,required=True);p.add_argument('--candidate',type=Path,required=True);p.add_argument('--handoff',type=Path,required=True);p.add_argument('--adoption',type=Path,required=True);p.add_argument('--crawler-root',type=Path,required=True);p.add_argument('--audit',type=Path,required=True);a=p.parse_args()
 audit=list(rows(a.audit/'scenario_audit.jsonl'));scripts={r['script'] for r in audit if r['action']=='existing_preserved' and not r['same_guard']}
 index=read(a.candidate/'translations/ko/scenario_index.json');baseidx=read(a.base/'translations/ko/scenario_index.json')
 positions=defaultdict(dict);bykey={};cache={}
 for o in rows(a.crawler_root/'text_exports/LilyAnge-Text-20261128/official/scenarios/dialogue.jsonl'):
  sc=o['script']
  if sc not in scripts:continue
  rawpath=(a.crawler_root/o['origin']['input']).resolve();assert rawpath.is_relative_to(a.crawler_root.resolve())
  if rawpath not in cache:
   cache[rawpath]={}
   for r in rows(rawpath):
    s=r.get('playback_spot') or {}
    if r.get('command_class')=='PrintText':cache[rawpath][(s.get('scriptName'),s.get('lineIndex'),s.get('inlineIndex'))]=r
  key=f"{o['line_index']}:{o['inline_index']}";raw=cache[rawpath].get((sc,o['line_index'],o['inline_index']))
  if not raw:continue
  source=o['text'];mode=1 if '{G_PlayerName}' in source or '{PLAYER_NAME}' in source else 0
  g=sha(source.replace('{G_PlayerName}','{PLAYER_NAME}') if mode else source)
  if g!=raw.get('source_guard_sha256_player_template' if mode else 'source_guard_sha256_exact'):continue
  evidence={'source':source,'mode':mode,'g':g,'lh':raw.get('line_hash') or ''}
  if (sc,key) in bykey and bykey[(sc,key)]!=evidence:raise ValueError('Ambiguous raw script version')
  bykey[(sc,key)]=evidence;positions[(sc,mode,g)][key]=evidence
 translations={r['source_id']:r['translation_ko'] for r in rows(a.adoption/'qa/stage_b_reconstructed_sources.jsonl') if r['status']=='accepted'}
 for r in rows(a.handoff/'input/prepared_reuse.jsonl'):translations.setdefault(sha(r['source_jp']),r['translation_ko'])
 moves=[];fills=[];unresolved=[];tests=[]
 for sc in sorted(scripts):
  original=read(a.base/baseidx[sc]['path'])['fragments'];doc=read(a.candidate/index[sc]['path']);frags=doc['fragments'];plans={}
  for oldkey,f in original.items():
   options=positions.get((sc,f['m'],f['g']),{})
   if len(options)==1:
    newkey,e=next(iter(options.items()))
    if newkey!=oldkey:
     assert frags.get(oldkey)==f
     plans[oldkey]=(newkey,e,f)
  # Remove every moving source before assigning destinations; handles shift chains.
  for oldkey in plans:del frags[oldkey]
  for oldkey,(newkey,e,f) in plans.items():
   target=frags.get(newkey)
   if target is not None and target['g']!=f['g']:raise ValueError(('Relocation destination conflict',sc,oldkey,newkey))
   nf=dict(f);nf['lh']=e['lh'];frags[newkey]=nf
   moves.append({'script':sc,'from':oldkey,'to':newkey,'source_guard_sha256':f['g'],'translation_sha256':sha(f['t']),'original_translation_preserved':True})
   tests.append({'script':sc,'key':newkey,'path':index[sc]['path'],'source_jp':e['source'],'translation_ko':f['t']})
  for r in audit:
   if r['script']!=sc or r['action']!='existing_preserved' or r['same_guard']:continue
   key=r['key'];e=bykey.get((sc,key))
   if not e:unresolved.append({'script':sc,'key':key,'reason':'no_raw_evidence'});continue
   if key in frags:
    assert frags[key]['g']==e['g'];continue
   ko=translations.get(sha(e['source']))
   if ko is None:unresolved.append({'script':sc,'key':key,'reason':'no_adopted_translation'});continue
   if e['mode']:ko=ko.replace('{G_PlayerName}','{PLAYER_NAME}')
   frags[key]={'lh':e['lh'],'m':e['mode'],'g':e['g'],'t':ko}
   fills.append({'script':sc,'key':key,'source_guard_sha256':e['g']})
   tests.append({'script':sc,'key':key,'path':index[sc]['path'],'source_jp':e['source'],'translation_ko':ko})
  # Every old approved meaning/guard remains represented; only position/hash metadata may change.
  for f in original.values():assert any((n['g'],n['m'],n['t'])==(f['g'],f['m'],f['t']) for n in frags.values())
  write(a.candidate/index[sc]['path'],doc,True);file=a.candidate/index[sc]['path'];index[sc]={'path':index[sc]['path'],'sha256':digest(file),'bytes':file.stat().st_size,'count':len(frags)}
 write(a.candidate/'translations/ko/scenario_index.json',index,True)
 manifest=read(a.candidate/'manifest.json');rel=manifest['core']['scenario_index']['path'];f=a.candidate/rel;manifest['core']['scenario_index']={'path':rel,'sha256':digest(f),'bytes':f.stat().st_size}
 manifest['stats']['scenario_fragments']=sum(e['count'] for e in index.values());manifest['stage_b']['scenario_position_alignment']={'approved_fragments_relocated':len(moves),'newly_filled_positions':len(fills),'unresolved':len(unresolved)}
 write(a.candidate/'manifest.json',manifest)
 report={'scripts':sorted(scripts),'moves':moves,'fills':fills,'unresolved':unresolved,'all_original_translation_guard_pairs_preserved':True,'manifest_sha256':digest(a.candidate/'manifest.json')};write(a.audit/'SCENARIO_ALIGNMENT.json',report)
 with (a.adoption/'runtime_scenario_alignment_cases.jsonl').open('w',encoding='utf8',newline='\n') as f:
  for t in tests:f.write(json.dumps(t,ensure_ascii=False,separators=(',',':'))+'\n')
 print(json.dumps({'scripts':sorted(scripts),'relocated':len(moves),'filled':len(fills),'unresolved':len(unresolved),'runtime_cases':len(tests)},ensure_ascii=False))
if __name__=='__main__':main()
