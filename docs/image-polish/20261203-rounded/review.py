from pathlib import Path
from PIL import Image,ImageDraw,ImageFont
import json,base64,html
B=Path(__file__).parent;P=json.loads((B/'plan.json').read_text('utf-8'))
F=ImageFont.truetype('C:/Windows/Fonts/NotoSansKR-Regular.ttf',16)
FONT=ImageFont.truetype('C:/Windows/Fonts/NotoSansKR-Bold.ttf',18)
cards=[]
for a in P:
 w,h=a['size'];id=a['id'];cw=max(w*4+20,250);height=h*5+115
 out=Image.new('RGB',(cw*4,height),'#dce2ec');d=ImageDraw.Draw(out);d.text((10,8),f"{a['index']:02d} {a['label']} · {w}×{h} · 위 1배 / 아래 실제 4배",font=F,fill='#222')
 versions=['original','v1','before_v2','final'];titles=['보관된 일본어 원본','v1 · 둥근 생성본','작업 전 v2','v3 · 재작업본']
 cells=[]
 for j,(v,t) in enumerate(zip(versions,titles)):
  p=B/v/f'{id}.png';im=Image.open(p).convert('RGBA');d.text((j*cw+10,36),t,font=FONT,fill='#333')
  out.paste(im,(j*cw+(cw-w)//2,65),im);big=im.resize((w*4,h*4),Image.Resampling.NEAREST);out.paste(big,(j*cw+10,80+h),big)
  uri='data:image/png;base64,'+base64.b64encode(p.read_bytes()).decode();cells.append(f'<div class="cell"><h3>{t}</h3><div class="bg"><img src="{uri}" style="--w:{w}px;--h:{h}px"></div></div>')
 out.save(B/'review'/f"{a['index']:02d}_{id}.png")
 pair=Image.new('RGB',(cw*2,height),'#dce2ec');pd=ImageDraw.Draw(pair);pd.text((10,8),f"{a['index']:02d} {a['label']} · 1배 / 실제 4배",font=F,fill='#222')
 for j,(v,t) in enumerate([('original','보관된 일본어 원본'),('final','v3 · 재작업본')]):
  im=Image.open(B/v/f'{id}.png').convert('RGBA');pd.text((j*cw+10,36),t,font=FONT,fill='#333');pair.paste(im,(j*cw+(cw-w)//2,65),im);pair.paste(im.resize((w*4,h*4),Image.Resampling.NEAREST),(j*cw+10,80+h),im.resize((w*4,h*4),Image.Resampling.NEAREST))
 pair.save(B/'review'/f"pair_{a['index']:02d}_{id}.png")
 cards.append(f'<section><h2>{a["index"]:02d}. {html.escape(a["label"])}</h2><p>{html.escape(a["plan"])}</p><div class="row">{"".join(cells)}</div></section>')
# Each final at 1x and 4x on white/black/checker plus alpha, 8 assets per sheet.
for start in range(0,32,8):
 sheet=Image.new('RGB',(1440,8*240),'#aeb9c9');d=ImageDraw.Draw(sheet)
 for k,a in enumerate(P[start:start+8]):
  id=a['id'];im=Image.open(B/'final'/f'{id}.png').convert('RGBA');w,h=im.size;y=k*240
  d.text((8,y+4),f"{a['index']:02d} {a['label']}",font=F,fill='black')
  # Crop to lower 50px: full artwork is in the per-item 4-way sheet.
  crop=im.crop((0,max(0,h-48),w,h));z=crop.resize((w*4,crop.height*4),Image.Resampling.NEAREST)
  for j,bg in enumerate(['white','black','checker','alpha']):
   x=j*360;d.text((x+10,y+25),bg,font=F,fill='black')
   tile=Image.new('RGBA',z.size,'white' if bg=='white' else '#15151c')
   if bg=='checker':
    td=ImageDraw.Draw(tile)
    for yy in range(0,tile.height,12):
     for xx in range(0,tile.width,12):td.rectangle((xx,yy,xx+11,yy+11),fill='#ddd' if (xx//12+yy//12)%2 else '#888')
   if bg=='alpha':tile=Image.merge('RGB',(z.getchannel('A'),)*3)
   else:tile=Image.alpha_composite(tile,z)
   # Some wide assets exceed cell: use narrow relevant label window without scaling.
   if tile.width>350:tile=tile.crop(((tile.width-350)//2,0,(tile.width-350)//2+350,tile.height))
   sheet.paste(tile.convert('RGB'),(x+5,y+47))
 sheet.save(B/'review'/f'backgrounds_{start+1:02d}_{start+8:02d}.png')
head='''<!doctype html><html lang="ko"><meta charset="utf-8"><title>리리안제 메뉴 v3 비교</title><style>body{font-family:system-ui;background:#edf0f5;color:#24202a;padding:18px}header{position:sticky;top:0;background:#edf0f5ee;padding:12px;z-index:1}section{background:white;padding:14px;margin:20px 0;border-radius:12px}h2{font-size:20px}h3{font-size:16px}.row{display:flex;overflow:auto;gap:14px}.cell{flex:1;min-width:max-content;text-align:center}.bg{background:var(--bg,#dce2ec);padding:16px}img{width:calc(var(--w)*var(--z,2));height:calc(var(--h)*var(--z,2));image-rendering:pixelated;max-width:none}body[data-bg="checker"] .bg{background:repeating-conic-gradient(#bbb 0% 25%,#eee 0% 50%) 50%/16px 16px}select{font:inherit;padding:6px}</style><header><h1>메뉴 32종 · 원본 / v1 / v2 / v3</h1><p>v1의 정상 그림과 둥근 글자를 우선 보존하고 필요한 부위만 수정했습니다. 확대 시 자동 축소하지 않습니다. 정적 비교이며 이번 작업의 새 실기 화면은 아닙니다.</p><label>배율 <select id="z"><option>1</option><option selected>2</option><option>4</option></select></label> <label>배경 <select id="bg"><option value="#dce2ec">회색</option><option value="white">흰색</option><option value="#15151c">검정</option><option value="checker">체커</option></select></label></header>'''
tail='''<script>document.querySelector('#z').onchange=e=>document.body.style.setProperty('--z',e.target.value);document.querySelector('#bg').onchange=e=>{document.body.dataset.bg=e.target.value;document.body.style.setProperty('--bg',e.target.value)};</script></html>'''
(B/'COMPARE.html').write_text(head+''.join(cards)+tail,'utf-8')
print('Review files prepared')
