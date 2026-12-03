from pathlib import Path
from PIL import Image,ImageDraw,ImageFont
import json
B=Path(__file__).parent;P=json.loads((B/'plan.json').read_text('utf-8'));nav=[a for a in P if a['index'] in [13,20,23,24,25,26]]
F=ImageFont.truetype('C:/Windows/Fonts/NotoSansKR-Regular.ttf',16)
out=Image.new('RGB',(1400,6*155),'#aeb9c9');d=ImageDraw.Draw(out)
for k,a in enumerate(nav):
 im=Image.open(B/'final'/f"{a['id']}.png").convert('RGBA');z=im.resize((im.width*4,im.height*4),Image.Resampling.NEAREST);y=k*155
 d.text((6,y+5),a['label']+' · 최종본, 실제 4배',font=F,fill='black')
 for j,bg in enumerate(['white','#15151c','checker']):
  tile=Image.new('RGBA',z.size,'white' if bg=='checker' else bg)
  if bg=='checker':
   td=ImageDraw.Draw(tile)
   for yy in range(0,tile.height,12):
    for xx in range(0,tile.width,12):td.rectangle((xx,yy,xx+11,yy+11),fill='#ddd' if (xx//12+yy//12)%2 else '#888')
  tile=Image.alpha_composite(tile,z);out.paste(tile.convert('RGB'),(j*465+8,y+35))
out.save(B/'review'/'nav_final_backgrounds.png')
overview=Image.new('RGB',(1000,8*215),'#dce2ec');d=ImageDraw.Draw(overview)
for i,a in enumerate(P):
 x=(i%4)*250;y=(i//4)*215;im=Image.open(B/'final'/f"{a['id']}.png").convert('RGBA');d.text((x+8,y+5),f"{a['index']:02d}. {a['label']}",font=F,fill='#222');im=im.resize((im.width*2,im.height*2),Image.Resampling.NEAREST);overview.paste(im,(x+(250-im.width)//2,y+26),im)
overview.save(B/'review'/'overview_2x.png')
