from pathlib import Path
import json,shutil
from PIL import Image,ImageDraw,ImageFont
BASE=Path(__file__).resolve().parents[3]/'build/bubble-model-trial-2026-11-01'
KEYS=['current','x','og','kit']; NAMES=['Current S INT8: text','V4-X Manga109: text','YOLOv8-M: bubbles','YOLOv8-M seg: bubbles']; COLORS=['#e11d48','#2563eb','#b45309','#059669']
font=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',22); small=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',16)
data=[json.loads((BASE/(k+'-results.json')).read_text()) for k in KEYS]
for i in range(2):
 sheet=Image.new('RGB',(2400,955),'#f4f4f5'); draw=ImageDraw.Draw(sheet)
 for j,(d,name,color) in enumerate(zip(data,NAMES,COLORS)):
  im=Image.open(d['inputs'][i]['path']).convert('RGBA'); w,h=im.size; im.thumbnail((590,850)); x=j*600+(600-im.width)//2; y=85; sx,sy=im.width/w,im.height/h; p=d['pages'][i]
  overlay=Image.new('RGBA',im.size); od=ImageDraw.Draw(overlay)
  for polygon in p['detections']['mask_polygons']:
   if len(polygon)>=3: od.polygon([(a*sx,b*sy) for a,b in polygon],fill=(5,150,105,55))
  im=Image.alpha_composite(im,overlay); sheet.paste(im.convert('RGB'),(x,y))
  for k,box in enumerate(p['detections']['boxes']):
   a,b,c,e=box; r=(x+a*sx,y+b*sy,x+c*sx,y+e*sy); draw.rectangle(r,outline=color,width=3); draw.rectangle((r[0],max(y,r[1]-19),r[0]+26,max(y,r[1]-19)+19),fill=color); draw.text((r[0]+2,max(y,r[1]-19)),str(k+1),font=small,fill='white')
  draw.text((j*600+10,10),name,font=font,fill=color); draw.text((j*600+10,42),f"{len(p['detections']['boxes'])} boxes | {p['median']:.2f}s | conf {d['threshold']}",font=small,fill='black')
 sheet.save(BASE/f'page-{i+1}-comparison.jpg',quality=95)
 print('rendered',i+1)
