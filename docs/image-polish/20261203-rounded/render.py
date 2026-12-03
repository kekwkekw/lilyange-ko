from pathlib import Path
from PIL import Image, ImageDraw, ImageFont, ImageChops
import numpy as np,json,shutil,hashlib
from collections import deque

B=Path(__file__).parent
P=json.loads((B/'plan.json').read_text('utf-8'))
NAV={13,20,23,24,25,26}
S=8
def disk_expand(im,r):
 out=Image.new('L',im.size)
 for dy in range(-r,r+1):
  for dx in range(-r,r+1):
   if dx*dx+dy*dy<=r*r:
    shifted=Image.new('L',im.size);shifted.paste(im,(dx,dy));out=ImageChops.lighter(out,shifted)
 return out
def bbox(mask):
 y,x=np.where(mask>16)
 return [int(x.min()),int(y.min()),int(x.max()+1),int(y.max()+1)]
samples=[]
for a in P:
 if a['index'] not in NAV:continue
 q=np.asarray(Image.open(B/'original'/f"{a['id']}.png").convert('RGBA'))
 m=(q[:,:,3]>250)&(q[:,:,:3].max(2)<140)
 samples.extend(q[:,:,:3][m].tolist())
color=tuple(np.median(samples,axis=0).astype(int).tolist())
records=[]
for a in P:
 p=B/'v1'/f"{a['id']}.png";im=Image.open(p).convert('RGBA');settings={'method':'preserve_v1_composition','font':None,'reason':'Reuse existing reviewed rounded lettering and artwork without redrawing.'}
 result=im
 if a['index'] in NAV:
  q=np.asarray(im).astype(float);rgb=q[:,:,:3];alpha=q[:,:,3]/255
  m=(alpha>.98)&(rgb.max(2)<130)
  old=np.median(rgb[m],axis=0)
  # White outline and dark fill are the only colors in these six text-only sprites.
  # Solve coverage against the measured fill; preserve the original raster glyph shape.
  coverage=np.clip(np.mean((255-rgb)/(255-old),axis=2),0,1)*alpha
  mask=Image.fromarray(np.round(coverage*255).astype('uint8'))
  beforebox=bbox(np.asarray(mask))
  hi=None
  if a['index']==13:
   # Keep the wide rounded glyph. Only 3px of height is traded for the missing outline.
   crop=mask.crop(tuple(beforebox));target=(crop.width,min(crop.height,23))
   crop=crop.resize((target[0]*S,target[1]*S),Image.Resampling.BICUBIC)
   hi=Image.new('L',(im.width*S,im.height*S));hi.paste(crop,((hi.width-crop.width)//2,(hi.height-crop.height)//2))
   mask=hi.resize(im.size,Image.Resampling.LANCZOS)
  if hi is None:hi=mask.resize((im.width*S,im.height*S),Image.Resampling.BICUBIC)
  outline=disk_expand(hi,12).resize(im.size,Image.Resampling.LANCZOS)
  result=Image.new('RGBA',im.size,(255,255,255,0));result.putalpha(outline)
  glyph=Image.new('RGBA',im.size,color+(255,));glyph.putalpha(mask)
  result=Image.alpha_composite(result,glyph)
  mask.save(B/'masks'/f"{a['id']}_glyph.png");glyph.save(B/'layers'/f"{a['id']}_glyph.png");outline.save(B/'masks'/f"{a['id']}_outline.png")
  settings={'method':'reuse_v1_glyph_mask','font':None,'fill_rgb':color,'measured_v1_fill':old.tolist(),'outline_rgb':[255,255,255],'outline_radius_px':1.5,'glyph_bbox_before':beforebox,'glyph_bbox_after':bbox(np.asarray(mask)),'gacha_height_fit':23 if a['index']==13 else None,'background':'transparent; no plate reconstruction','antialias':'existing glyph alpha; circle dilation at 8x for outline only; gacha centered at half pixel'}
 if a['index'] in NAV:result.save(B/'final'/p.name)
 else:shutil.copyfile(p,B/'final'/p.name)
 diff=np.any(np.asarray(result)!=np.asarray(im),axis=2)
 Image.fromarray(diff.astype('uint8')*255).save(B/'masks'/f"{a['id']}_changed_vs_v1.png")
 records.append({'id':a['id'],'index':a['index'],**settings})
(B/'render_settings.json').write_text(json.dumps(records,ensure_ascii=False,indent=2)+'\n','utf-8')

# Explore the bounded white letter cores of the existing period-limited label.
a=P[30];im=Image.open(B/'v1'/f"{a['id']}.png").convert('RGBA');q=np.asarray(im)
roi=q[62:83,5:82];white=(roi[:,:,:3].min(2)>150)&(roi[:,:,3]>200)
labels=np.zeros(white.shape,dtype=int);components=[];idx=0
for y,x in zip(*np.where(white)):
 if labels[y,x]:continue
 idx+=1;queue=deque([(y,x)]);labels[y,x]=idx;pts=[]
 while queue:
  yy,xx=queue.popleft();pts.append((yy,xx))
  for dy,dx in [(-1,0),(1,0),(0,-1),(0,1)]:
   ny,nx=yy+dy,xx+dx
   if 0<=ny<white.shape[0] and 0<=nx<white.shape[1] and white[ny,nx] and not labels[ny,nx]:labels[ny,nx]=idx;queue.append((ny,nx))
 yy,xx=zip(*pts);edge=min(yy)==0 or max(yy)==white.shape[0]-1 or min(xx)==0 or max(xx)==white.shape[1]-1
 components.append({'component':idx,'area':len(pts),'bbox':[min(xx)+5,min(yy)+62,max(xx)+6,max(yy)+63],'edge':edge})
(B/'period_components.json').write_text(json.dumps(components,indent=2,default=lambda v:v.item()),'utf-8')
debug=im.resize((im.width*8,im.height*8),Image.Resampling.NEAREST);d=ImageDraw.Draw(debug)
for c in components:
 if c['area']<3 or c['edge']:continue
 x,y,r,b=c['bbox'];d.rectangle((x*8,y*8,r*8,b*8),outline='red',width=1);d.text((x*8,y*8),str(c['component']),fill='blue')
debug.save(B/'review'/'period_components.png')
print('Generated 32 candidates. Native original text RGB:',color)
