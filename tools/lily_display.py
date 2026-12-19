"""Optional independently hashed Android presentation bundles. No script on CDN."""
import base64, hashlib, json, re, struct
from crawler.gacha_gpu import HASH, source, collect

# These three historical PC variants have separate, verified A90 counterparts
# at the same URL. Never allow an exception by ID or folder alone.
LEGACY_VARIANTS = {
    "23f951bd476a2ea7bb89e70520a915040323dbe60d12ae599d953d0d6bb4db97":
        "51c660326ac5f71c6208c93ed722f5781d30654023f73d64f58202eae4a8cfe4",
    "7a979f38646f2a5091b637983c748f98bd9f61b347679a66ddc2bf01a79c6d8b":
        "50c66bfe21fd17b52e2e867d4d0305d1ab7f12ac8e9f8413c29faed17b929601",
    "508e7d9073dcfb2d9fcceb3881f8f3ac8caeee5ca0fd1093a379abbe5e972f0f":
        "c3e499f8b17a04b8a6905f8914c0782c78cb0cd388ebe0845f613a0091f12e28",
}

def validate_gacha(obj):
    routes=obj['routes']
    gpu_owner={}; sources=set(); covered=set(); missing=[]
    for key,r in routes.items():
        identity=source(r)
        if not HASH.fullmatch(key) or r.get('size')!=[2000,720] or not HASH.fullmatch(str(r.get('rgba'))):
            raise ValueError('Invalid gacha image contract: '+key)
        if identity in sources:
            raise ValueError('Duplicate gacha source: '+r['url'])
        sources.add(identity)
        gpu=r.get('observedGpu')
        if gpu is None:
            missing.append((key,identity))
            continue
        if not isinstance(gpu,str) or not HASH.fullmatch(gpu):
            raise ValueError('Invalid observedGpu: '+r['url'])
        if (r['id'],gpu) in gpu_owner or (gpu in routes and key!=gpu):
            raise ValueError('Ambiguous GPU match: '+r['url'])
        gpu_owner[r['id'],gpu]=key
        covered.add(identity[:-1])
    unbound=[ident[1] for k,ident in missing
             if LEGACY_VARIANTS.get(k)!=ident[-1] or ident[:-1] not in covered]
    if unbound:
        raise ValueError('Missing observedGpu, collect on A90 and build with --gacha-captures: '+', '.join(unbound))

def bind_gacha(obj,dirs):
    """Attach only exact image identities, preserving all reviewed labels and unrelated routes."""
    observations=collect(dirs)
    added=0
    for r in obj['routes'].values():
        hit=observations.get(source(r))
        if not hit:continue
        if 'observedGpu' in r and r['observedGpu']!=hit['probeGpu']:
            raise ValueError('GPU measurement disagrees with published data: '+r['url'])
        if 'observedGpu' not in r:
            r['observedGpu']=hit['probeGpu']
            added+=1
    validate_gacha(obj)
    return added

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
            validate_gacha(obj)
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
