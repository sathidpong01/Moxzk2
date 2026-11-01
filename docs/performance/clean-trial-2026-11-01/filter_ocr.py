from pathlib import Path
import sys, json, logging
ROOT=Path(__file__).resolve().parents[3]; sys.path.insert(0,str(ROOT))
import numpy as np
from PIL import Image, ImageDraw
from modules.utils.textblock import TextBlock
from modules.utils.device import resolve_device
from modules.inpainting.lama import LaMa
from modules.inpainting.schema import Config
from pipeline.inpainting import InpaintingHandler
from modules.detection.ctd_mask import CTDMaskGenerator
from app.controllers.clean_preview import standard_mask
OUT=ROOT/'docs/performance/clean-trial-2026-11-01'
logging.basicConfig(filename=OUT/'ocr-filter.log',level=logging.INFO)
data=json.loads((OUT/'results.json').read_text(encoding='utf-8'))
handler=InpaintingHandler(None); handler.inpainter_cache=LaMa(resolve_device(True,'onnx'),backend='onnx')
ctd=CTDMaskGenerator()
for page in data['pages']:
 image=np.asarray(Image.open(page['input']).convert('RGB')).copy()
 blocks=[TextBlock(text_bbox=np.array(b['box']),bubble_bbox=np.array(b['bubble']) if b['bubble'] is not None else None,
  text_class=b['class'],text=b['text']) for b in page['blocks'] if b['text'].strip()]
 page['ocr_nonempty_blocks']=len(blocks)
 tiles=[image]; labels=['Original']
 for name,mask in [('standard',standard_mask(image,blocks)),('ctd',ctd.generate_mask(image,blocks))]:
  active=mask>0
  Image.fromarray(mask).save(OUT/f"page-{page['page']}-ocr-{name}-mask.png")
  result=handler.inpaint_image(image.copy(),mask.copy(),Config(hd_strategy='Resize',hd_strategy_resize_limit=960),blocks)
  assert np.isfinite(result).all() and result.shape==image.shape
  result=np.where(active[:,:,None],np.clip(np.rint(result),0,255).astype(np.uint8),image)
  assert np.array_equal(result[~active],image[~active])
  file=f"page-{page['page']}-ocr-{name}-960.png"
  Image.fromarray(result).save(OUT/file)
  page['variants'].append({'mask':'ocr-'+name,'limit':960,'mask_pixels':int(active.sum()),
    'changed_pixels':int(np.any(result!=image,axis=2).sum()),'outside_mask_changed':0,'file':file})
  tiles.append(result); labels.append(f'OneOCR nonempty / {name} / LaMa 960')
 width=760; height=round(image.shape[0]*width/image.shape[1])
 sheet=Image.new('RGB',(width*3,height+40),'#eeeeee'); draw=ImageDraw.Draw(sheet)
 for i,(tile,label) in enumerate(zip(tiles,labels)):
  sheet.paste(Image.fromarray(tile).resize((width,height)),(i*width,40)); draw.text((i*width+10,12),label,fill='black')
 sheet.save(OUT/f"page-{page['page']}-ocr-comparison.jpg",quality=95)
 print('filtered page',page['page'],'blocks',len(blocks),flush=True)
 (OUT/'results.json').write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding='utf-8')
