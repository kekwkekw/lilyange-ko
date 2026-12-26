"""Compile reviewed image artwork and source-specific bindings for LilyMod."""
from pathlib import Path
import hashlib,json,shutil,struct
from urllib.parse import urlsplit

def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def safe(root,rel):
    p=(root/rel).resolve()
    if not p.is_relative_to(root.resolve()):raise ValueError('Image path outside root')
    return p
def ref(root,rel):
    b=safe(root,rel).read_bytes()
    return {'path':rel,'sha256':hashlib.sha256(b).hexdigest(),'bytes':len(b)}

def compile_images(root,out):
    root=Path(root);out=Path(out)
    source=root/'authoring/ko/images/catalog.json'
    binding_file=root/'bindings/images.json'
    if not source.exists():
        # Preserve all payloads of a legacy catalog, not only images.json.
        if not (root/'translations/ko/images.json').exists():
            return None,[],0
        catalog=read(root/'translations/ko/images.json')
        entries=catalog.get('images',{})
        for e in (entries.values() if isinstance(entries,dict) else entries):
            rel='translations/ko/'+e['file'];p=safe(out,rel);p.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(safe(root,rel),p)
        return ref(out,'translations/ko/images.json'),[],len(entries)
    artwork={}
    for a in read(source)['images']:
        if a['id'] in artwork:raise ValueError('Duplicate artwork ID: '+a['id'])
        artwork[a['id']]=a
    compiled={};inputs=[source,binding_file];copied=set()
    groups={}
    geometry=set()
    for b in read(binding_file)['bindings']:
        a=artwork[b['image_id']]
        if a.get('publication')!='publish':continue
        if a.get('review_status')!='accepted':raise ValueError('Unreviewed image: '+a['id'])
        p=safe(root,a['file']);data=p.read_bytes()
        if data[:8]!=b'\x89PNG\r\n\x1a\n':raise ValueError('Expected PNG: '+a['id'])
        w,h=struct.unpack('>II',data[16:24])
        if [w,h]!=a['size'] or [w,h]!=b['size']:raise ValueError('Image canvas mismatch: '+a['id'])
        kind=b['kind'];url=b.get('url');name=b.get('name','')
        if kind=='url':
            u=urlsplit(url)
            if u.scheme!='https' or not u.hostname or u.fragment:raise ValueError('Invalid image URL')
            key='url:'+url
        elif kind=='sprite_geometry':
            trim=b.get('texture_rect_size')
            count=b.get('contour_points')
            if (not name or not isinstance(trim,list) or len(trim)!=2 or
                any(type(n)!=int or not 1<=n<=limit for n,limit in zip(trim,(w,h))) or
                type(count)!=int or count<3):
                raise ValueError('Invalid sprite geometry: '+a['id'])
            geometry.add((name,w,h))
            key=f'{kind}:{name}:{w}x{h}:{trim[0]}x{trim[1]}:{count}'
            if key in compiled: raise ValueError('Duplicate sprite geometry: '+key)
        elif kind in ('sprite','texture'):
            if not name:raise ValueError('Unnamed image cannot use dimensions as identity')
            key=f'{kind}:{name}:{w}x{h}'
        elif kind=='scoped':
            path=b['path'];count=b['group_size']
            if not name or type(count)!=int or not 1<=count<=32 or len(path.split('/'))<3 or any(not x or x in ('.','..') for x in path.split('/')):
                raise ValueError('Invalid scoped sprite binding')
            key='scoped:'+path
            if key in compiled:raise ValueError('Duplicate scoped target: '+path)
            if count>1:groups.setdefault(path.rsplit('/',1)[0],[]).append(count)
        elif kind=='phrase':
            if not name or not b.get('children') or len(b.get('bounds',[]))!=4:raise ValueError('Invalid assembled phrase binding')
            key='phrase:'+name
        else:raise ValueError('Unknown image binding kind')
        rel=f"images/{p.name}";digest=hashlib.sha256(data).hexdigest()
        e={'kind':kind,'name':name,'width':w,'height':h,'file':rel,'sha256':digest,'bytes':len(data)}
        if url:e['url']=url
        if kind=='scoped':e.update(path=path,group_size=count)
        if kind=='phrase':
            e['children']=b['children'];e['bounds']=b['bounds']
        if key in compiled and compiled[key]!=e:raise ValueError('Conflicting image binding: '+key)
        compiled[key]=e
        if rel not in copied:
            dest=safe(out,'translations/ko/'+rel);dest.parent.mkdir(parents=True,exist_ok=True);dest.write_bytes(data)
            inputs.append(p);copied.add(rel)
    for name,w,h in geometry:
        if any(f'{kind}:{name}:{w}x{h}' in compiled for kind in ('sprite','texture')):
            raise ValueError('Ambiguous global binding: '+name)
    for group,counts in groups.items():
        if any(n!=len(counts) for n in counts):raise ValueError('Incomplete animation group: '+group)
    target=out/'translations/ko/images.json';target.parent.mkdir(parents=True,exist_ok=True)
    target.write_text(json.dumps({'schema':1,'images':dict(sorted(compiled.items()))},ensure_ascii=False,indent=2)+'\n',encoding='utf-8',newline='\n')
    return ref(out,'translations/ko/images.json'),inputs,len(compiled)
