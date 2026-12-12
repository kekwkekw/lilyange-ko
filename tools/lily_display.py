"""Optional independently hashed Android presentation bundles. No script on CDN."""
import base64, hashlib, json, re, struct

def compile_display(root,out,manifest,held):
    sources=[]
    folder=root/'authoring/ko/display'
    for name in ('gacha','news','fortune'):
        source=folder/(name+'.json')
        if not source.exists():continue
        obj=json.loads(source.read_bytes())
        if obj['schema']!=1:raise ValueError(name)
        sources.append(source)
        if name=='fortune':
            for i,p in enumerate(obj['pages'][1:],2):
                if p['file']!=f'fortune{i}.png':raise ValueError(name)
                path=folder/p['file']
                b=path.read_bytes()
                if hashlib.sha256(b).hexdigest()!=p['sha'] or struct.unpack('>II',b[16:24])!=(1024,1024):
                    raise ValueError(path)
                p['png']=base64.b64encode(b).decode('ascii')
                sources.append(path)
        if name=='gacha':
            for route in obj['routes'].values():
                for x,y,w,h,size,label,style,sha in route['labels']:
                    b=base64.b64decode(obj['plates'][sha],validate=True)
                    if hashlib.sha256(b).hexdigest()!=sha or struct.unpack('>II',b[16:24])!=(2*w,2*h):
                        raise ValueError('Invalid lettering')
                    if not (0<=x<x+w<=2000 and 0<=y<y+h<=720):raise ValueError('Label out of bounds')
        if name=='news':
            for jp,ko in obj['translations'].items():
                if hashlib.sha256(jp.encode()).hexdigest() in held or not ko or re.findall(r'\d+',jp)!=re.findall(r'\d+',ko):
                    raise ValueError('Held or mismatched notice node')
            for article in obj['articles'].values():
                for t in [article['title'],*article['sequence']]:
                    if re.search('[ぁ-んァ-ヺ一-龥]',t) and t not in obj['translations']:raise ValueError('Missing notice node')
        rel=f'translations/ko/display/{name}.json'
        target=out/rel
        target.parent.mkdir(exist_ok=True,parents=True)
        data=json.dumps(obj,ensure_ascii=False,separators=(',',':')).encode()
        target.write_bytes(data)
        manifest.setdefault('files',{})[rel]=dict(sha256=hashlib.sha256(data).hexdigest(),bytes=len(data))
    return sources
