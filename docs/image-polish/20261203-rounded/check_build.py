from pathlib import Path
import json,hashlib
import argparse
parser=argparse.ArgumentParser(description="Compare this historical build with the archived baseline.")
parser.add_argument("baseline",type=Path,help="Path to the original lilytrans_hold_release snapshot")
B=Path(__file__).parent;R=parser.parse_args().baseline;C=B/'publish/cdn'
P=json.loads((B/'results.json').read_text('utf-8'));ids={a['id'] for a in P}
plan=json.loads((B/'publish/plan.json').read_text('utf-8'))
expected={'manifest.json','translations/ko/images.json'}|{f'translations/ko/images/{i}.png' for i in ids}
assert {a['path'] for a in plan['changes']}==expected
old=json.loads((R/'translations/ko/images.json').read_text('utf-8'))['images'];new=json.loads((C/'translations/ko/images.json').read_text('utf-8'))['images']
assert old.keys()==new.keys()
changes=[]
for k,v in old.items():
 n=new[k];id=Path(v['file']).stem
 if id in ids:
  assert {x:y for x,y in v.items() if x not in ['sha256','bytes']}=={x:y for x,y in n.items() if x not in ['sha256','bytes']}
  assert hashlib.sha256((C/'translations/ko'/n['file']).read_bytes()).hexdigest()==n['sha256']
  assert (C/'translations/ko'/n['file']).read_bytes()==(B/'final'/f'{id}.png').read_bytes()
  changes.append(k)
 else:assert v==n
m=json.loads((C/'manifest.json').read_text('utf-8'));oldm=json.loads((R/'manifest.json').read_text('utf-8'))
assert m['images']['sha256']==hashlib.sha256((C/'translations/ko/images.json').read_bytes()).hexdigest()
result={'changed_runtime_files':len(expected),'target_bindings':len(changes),'identity_changes':0,'non_target_image_changes':0,'matching_keys_preserved':True,'core_dictionary_refs_unchanged':m['core']==oldm['core'],'device_checked':False}
assert result['core_dictionary_refs_unchanged']
(B/'build_check.json').write_text(json.dumps(result,indent=2)+'\n','utf-8');print(result)
