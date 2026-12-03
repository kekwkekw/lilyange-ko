from pathlib import Path
from PIL import Image,ImageDraw,ImageFont
import numpy as np,json
B=Path(__file__).parent;id='2f33d5410b76'
im=Image.open(B/'v1'/f'{id}.png').convert('RGBA');a=np.asarray(im).copy()
# The measured cores end at x40 and start at x45. x42..43 contains only the
# joined dark outlines and their white backing, not Korean letter fill.
mask=np.zeros(a.shape[:2],dtype=np.uint8);mask[64:82,42:44]=255
a[mask>0,:3]=[255,255,253]
out=Image.fromarray(a);out.save(B/'rejected'/'period_spacing_candidate.png')
Image.fromarray(mask).save(B/'masks'/f'{id}_spacing_trial.png')
sheet=Image.new('RGB',(800,460),'#dce2ec');d=ImageDraw.Draw(sheet);font=ImageFont.truetype('C:/Windows/Fonts/NotoSansKR-Regular.ttf',18)
for k,p in enumerate([im,out]):
 d.text((k*400+12,8),['v1','좁은 연결부만 제거한 간격 후보'][k],font=font,fill='black');sheet.paste(p,(k*400+100,40),p);big=p.resize((348,352),Image.Resampling.NEAREST);sheet.paste(big,(k*400+10,130),big)
sheet.save(B/'review'/'period_trial.png')
