"""Optional independently hashed Android presentation bundles. No script on CDN."""
import base64, hashlib, json, re, struct
from crawler.gacha_gpu import HASH, source, collect
from ko_terms import JP_RESIDUAL

FULLWIDTH_DIGITS = str.maketrans('０１２３４５６７８９', '0123456789')

def _digits(s):
    return re.findall(r'\d+', s.translate(FULLWIDTH_DIGITS))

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

def _compile_plates(obj, folder, out):
    plates = obj.get('plates')
    if not isinstance(plates, dict):
        raise ValueError('Invalid gacha plates')
    for sha, meta in plates.items():
        if (not HASH.fullmatch(sha) or not isinstance(meta, dict)
                or meta.get('file') != f'display/gacha/plates/{sha}.png'
                or any(type(meta.get(k)) is not int or not 0 < meta[k] <= 16384
                       for k in ('width', 'height'))
                or type(meta.get('bytes')) is not int or not 0 < meta['bytes'] < 33554432):
            raise ValueError('Invalid gacha plate metadata: ' + sha)

    used = set()
    for route in obj['routes'].values():
        for x, y, w, h, size, label, style, sha in route['labels']:
            if not isinstance(sha, str) or sha not in plates:
                raise ValueError('Missing gacha plate')
            if (any(type(n) is not int for n in (x, y, w, h))
                    or not (0 <= x < x+w <= 2000 and 0 <= y < y+h <= 720)):
                raise ValueError('Label out of bounds')
            if (plates[sha]['width'], plates[sha]['height']) != (2*w, 2*h):
                raise ValueError('Invalid lettering')
            used.add(sha)
    if used != plates.keys():
        raise ValueError('Unreferenced gacha plate')

    sources = []
    for sha, meta in plates.items():
        path = folder/'gacha/plates'/f'{sha}.png'
        try:
            data = path.read_bytes()
        except OSError as exc:
            raise ValueError(f'Cannot read gacha plate: {path}') from exc
        if (len(data) != meta['bytes'] or len(data) < 33
                or data[:16] != b'\x89PNG\r\n\x1a\n\0\0\0\rIHDR'
                or hashlib.sha256(data).hexdigest() != sha
                or struct.unpack('>II', data[16:24]) != (meta['width'], meta['height'])):
            raise ValueError('Invalid gacha plate PNG: ' + sha)
        target = out/'translations/ko'/meta['file']
        target.parent.mkdir(exist_ok=True, parents=True)
        target.write_bytes(data)
        sources.append(path)
    return sources

def compile_display(root,out,manifest,held):
    sources=[]
    folder=root/'authoring/ko/display'
    for name in ('gacha','news','fortune'):
        source=folder/(name+'.json')
        if not source.exists():continue
        obj=json.loads(source.read_bytes())
        if type(obj.get('schema')) is not int or obj['schema'] != (2 if name=='gacha' else 1):
            raise ValueError('Invalid display schema: '+name)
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
            sources.extend(_compile_plates(obj,folder,out))
        if name=='news':
            for jp,ko in obj['translations'].items():
                if not ko or JP_RESIDUAL.search(ko):
                    raise ValueError('Empty or untranslated notice node')
                if hashlib.sha256(jp.encode()).hexdigest() in held or _digits(jp)!=_digits(ko):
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
