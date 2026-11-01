from pathlib import Path
import sys,json,logging
ROOT=Path(__file__).resolve().parents[3];sys.path.insert(0,str(ROOT))
import numpy as np
from PIL import Image,ImageDraw
import imkit as imk
from modules.inpainting.lama import LaMa
from modules.inpainting.aot import AOT
from modules.inpainting.schema import Config
from modules.utils.device import resolve_device
OUT=ROOT/'docs/performance/outlined-clean-2026-11-01'; OUT.mkdir(parents=True,exist_ok=True)
logging.basicConfig(filename=OUT/'run.log',level=logging.INFO)
prior=ROOT/'docs/performance/clean-trial-2026-11-01'
page=json.loads((prior/'results.json').read_text(encoding='utf-8'))['pages'][1]
image=np.asarray(Image.open(page['input']).convert('RGB')).copy()
# Fixed detector region and OCR from the previous run; no detector/OCR substitutions.
box=page['blocks'][2]['box']; x1,y1,x2,y2=box
cropbox=(max(0,x1-64),max(0,y1-64),min(image.shape[1],x2+160),min(image.shape[0],y2+160))
l,t,r,b=cropbox; crop=image[t:b,l:r].copy()
base=np.asarray(Image.open(prior/'page-2-ctd-mask.png')).copy()
only=np.zeros_like(base);only[y1:y2,x1:x2]=base[y1:y2,x1:x2]
model=LaMa(resolve_device(True,'onnx'),backend='onnx')
records={'crop':cropbox,'box':box,'variants':[]}
tiles=[crop];labels=['Original']
for kernel,limit in [(17,0),(33,0),(49,0),(33,960)]:
 mask=imk.dilate(only,np.ones((kernel,kernel),np.uint8))[t:b,l:r]
 config=Config(hd_strategy='Original') if limit==0 else Config(hd_strategy='Resize',hd_strategy_resize_limit=limit)
 output=model(crop.copy(),mask.copy(),config)
 assert np.isfinite(output).all() and output.shape==crop.shape
 output=np.clip(np.rint(output),0,255).astype(np.uint8)
 assert np.array_equal(output[mask==0],crop[mask==0])
 name=f'lama-k{kernel}-{limit or "original"}'
 Image.fromarray(output).save(OUT/f'{name}.png');Image.fromarray(mask).save(OUT/f'{name}-mask.png')
 tiles.append(output);labels.append(name)
 records['variants'].append({'name':name,'mask_pixels':int((mask>0).sum()),'outside_mask_changed':0})
 print(name,flush=True)
 del output
del model
model=AOT(resolve_device(True,'onnx'),backend='onnx')
mask=imk.dilate(only,np.ones((33,33),np.uint8))[t:b,l:r]
output=model(crop.copy(),mask.copy(),Config(hd_strategy='Original'))
assert np.isfinite(output).all() and output.shape==crop.shape
output=np.clip(np.rint(output),0,255).astype(np.uint8)
assert np.array_equal(output[mask==0],crop[mask==0])
Image.fromarray(output).save(OUT/'aot-k33-original.png')
tiles.append(output);labels.append('aot-k33-original')
records['variants'].append({'name':'aot-k33-original','mask_pixels':int((mask>0).sum()),'outside_mask_changed':0})
w=500;h=round(crop.shape[0]*w/crop.shape[1]);sheet=Image.new('RGB',(w*3,(h+35)*2),'#eeeeee');draw=ImageDraw.Draw(sheet)
for i,(tile,label) in enumerate(zip(tiles,labels)):
 px=(i%3)*w;py=(i//3)*(h+35)
 sheet.paste(Image.fromarray(tile).resize((w,h)),(px,py+35));draw.text((px+8,py+10),label,fill='black')
sheet.save(OUT/'comparison.jpg',quality=95)
(OUT/'results.json').write_text(json.dumps(records,indent=2),encoding='utf-8')
print('done',flush=True)
