from pathlib import Path
import json
from PIL import Image,ImageDraw,ImageFont
B=Path(__file__).resolve().parents[3]/'build/bubble-gpu-trial-2026-11-01'
selected=[('current','cpu','Current S INT8 / CPU'),('x','cuda-fp16','V4-X / CUDA mixed FP16'),('og','cuda-fp16','ogkalu text / CUDA FP16'),('kit','cuda-fp16','kitsumed masks / CUDA FP16')]
colors=['#e11d48','#2563eb','#b45309','#059669']; font=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',20); small=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',16)
for i in range(2):
 sheet=Image.new('RGB',(2400,955),'#f4f4f5'); draw=ImageDraw.Draw(sheet)
 for j,((key,variant,title),color) in enumerate(zip(selected,colors)):
  d=json.loads((B/(key+'-results.json')).read_text()); r=d['variants'][variant]['pages'][i]; im=Image.open(d['inputs'][i]['path']).convert('RGBA'); w,h=im.size; im.thumbnail((590,850)); sx,sy=im.width/w,im.height/h; x=j*600+(600-im.width)//2; y=85
  overlay=Image.new('RGBA',im.size); od=ImageDraw.Draw(overlay)
  for poly in r['detections']['mask_polygons']:
   if len(poly)>2: od.polygon([(a*sx,b*sy) for a,b in poly],fill=(5,150,105,55))
  im=Image.alpha_composite(im,overlay); sheet.paste(im.convert('RGB'),(x,y)); draw.text((j*600+10,10),title,font=font,fill=color); draw.text((j*600+10,41),f"{len(r['detections']['boxes'])} boxes | {r['median']:.3f}s | conf {d['threshold']}",font=small,fill='black')
  for k,(box,cls) in enumerate(zip(r['detections']['boxes'],r['detections']['classes'])):
   a,b,c,e=box; rect=(x+a*sx,y+b*sy,x+c*sx,y+e*sy); draw.rectangle(rect,outline=color,width=3); label=str(k+1)+(('/'+('TB' if cls==0 else 'TF')) if key=='og' else ''); draw.rectangle((rect[0],max(y,rect[1]-19),rect[0]+55,max(y,rect[1]-19)+19),fill=color); draw.text((rect[0]+2,max(y,rect[1]-19)),label,font=small,fill='white')
 sheet.save(B/f'page-{i+1}-gpu-comparison.jpg',quality=95)
 print('rendered',i+1)
