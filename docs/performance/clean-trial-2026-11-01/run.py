from pathlib import Path
import sys, json, time, logging, hashlib
ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
import numpy as np
from PIL import Image, ImageDraw
from modules.utils.device import resolve_device
from modules.detection.rtdetr_v2_onnx import RTDetrV2ONNXDetection
from modules.ocr.oneocr_engine import WindowsOneOCREngine
from modules.detection.ctd_mask import CTDMaskGenerator
from app.controllers.clean_preview import standard_mask
from modules.inpainting.lama import LaMa
from modules.inpainting.schema import Config
from pipeline.inpainting import InpaintingHandler

OUT = ROOT / 'docs/performance/clean-trial-2026-11-01'
OUT.mkdir(parents=True, exist_ok=True)
logging.basicConfig(filename=OUT/'run.log', level=logging.INFO, force=True)
paths = [Path('C:/Users/ZAYHIII/AppData/Local/Temp') / n for n in [
 'codex-clipboard-4ba0726f-847d-43df-8028-bda16d17c080.webp',
 'codex-clipboard-58d35ad7-4a2c-4bfb-8260-1a0f7beb65ff.webp']]
device = resolve_device(True, 'onnx')
det = RTDetrV2ONNXDetection(); det.initialize(device=device)
ocr = WindowsOneOCREngine(); ocr.initialize()
ctd = CTDMaskGenerator()
model = LaMa(device, backend='onnx')
handler = InpaintingHandler(None); handler.inpainter_cache = model
records = {'device':device, 'providers':model.session.get_providers(), 'pages':[]}
def save_json():
 (OUT/'results.json').write_text(json.dumps(records, ensure_ascii=False, indent=2), encoding='utf-8')
try:
 for page, path in enumerate(paths, 1):
  image = np.asarray(Image.open(path).convert('RGB')).copy()
  blocks = det.detect(image); ocr.process_image(image, blocks)
  data = {'page':page, 'input':str(path), 'sha256':hashlib.sha256(path.read_bytes()).hexdigest(),
    'blocks':[{'box':b.xyxy.tolist(), 'bubble':b.bubble_xyxy.tolist() if b.bubble_xyxy is not None else None,
     'class':b.text_class, 'text':b.text} for b in blocks], 'variants':[]}
  records['pages'].append(data); save_json()
  print('OCR complete page',page, 'blocks',len(blocks), flush=True)
  masks = {'standard':standard_mask(image, blocks), 'ctd':ctd.generate_mask(image, blocks)}
  tiles = [image]
  labels = ['Original']
  for name, mask in masks.items():
   Image.fromarray(mask).save(OUT/f'page-{page}-{name}-mask.png')
   overlay = image.copy(); active = mask > 0
   overlay[active] = (overlay[active]*.4 + np.array([255,0,0])*.6).astype(np.uint8)
   Image.fromarray(overlay).save(OUT/f'page-{page}-{name}-overlay.jpg', quality=95)
   for limit in [960,1536]:
    start = time.perf_counter()
    result = handler.inpaint_image(image.copy(), mask.copy(), Config(hd_strategy='Resize', hd_strategy_resize_limit=limit), blocks)
    elapsed = time.perf_counter()-start
    assert result.shape == image.shape and np.isfinite(result).all()
    result = np.clip(np.rint(result),0,255).astype(np.uint8)
    # Match CleanPreviewController: only publish pixels authorized by its editable mask.
    result = np.where(active[:,:,None],result,image)
    assert np.array_equal(result[~active], image[~active])
    filename = f'page-{page}-{name}-{limit}.png'
    Image.fromarray(result).save(OUT/filename)
    data['variants'].append({'mask':name,'limit':limit,'seconds_single_cold_or_warm':elapsed,
     'mask_pixels':int(active.sum()),'changed_pixels':int(np.any(result!=image,axis=2).sum()),
     'outside_mask_changed':0,'file':filename})
    tiles.append(result); labels.append(f'{name} / LaMa {limit}')
    save_json(); print(page,name,limit,round(elapsed,2),flush=True)
  thumb_width=540
  thumb_height=round(image.shape[0]*thumb_width/image.shape[1])
  sheet=Image.new('RGB',(thumb_width*len(tiles),thumb_height+40),'#eeeeee')
  draw=ImageDraw.Draw(sheet)
  for i,(tile,label) in enumerate(zip(tiles,labels)):
   sheet.paste(Image.fromarray(tile).resize((thumb_width,thumb_height)),(i*thumb_width,40))
   draw.text((i*thumb_width+10,12),label,fill='black')
  sheet.save(OUT/f'page-{page}-comparison.jpg',quality=95)
finally:
 ocr.close()
save_json()
