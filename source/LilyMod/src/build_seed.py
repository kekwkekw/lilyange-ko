"""Generate the Android offline starter from the approved translation tree."""
import hashlib, json, sys, zipfile
from pathlib import Path
root=Path(__file__).resolve().parents[3]
dest=Path(sys.argv[1])
dest.parent.mkdir(parents=True,exist_ok=True)
manifest=json.loads((root/'manifest.json').read_bytes())
entries=list(manifest['core'].values())
font=manifest['font']
if font['path']!='fonts/NotoSansKR-Regular.ttf':
    raise ValueError('offline font must match LilytransStore.CoreFiles')
entries.append(font)
entries.extend(json.loads((root/'translations/ko/scenario_index.json').read_bytes()).values())
with zipfile.ZipFile(dest.with_suffix('.tmp'),'w') as z:
    for item in entries+[{'path':'manifest.json'}]:
        key=item['path']
        if key not in ('manifest.json',font['path']) and (not key.startswith('translations/ko/') or '..' in key or '\\' in key):
            raise ValueError(key)
        data=(root/key).read_bytes()
        if key!='manifest.json' and hashlib.sha256(data).hexdigest()!=item['sha256']:
            raise ValueError('seed hash mismatch '+key)
        z.writestr(zipfile.ZipInfo(key,(2026,1,1,0,0,0)),data,compress_type=zipfile.ZIP_DEFLATED)
dest.with_suffix('.tmp').replace(dest)
