from pathlib import Path
import sys,json,hashlib,logging
ROOT=Path(__file__).resolve().parents[3];sys.path.insert(0,str(ROOT))
import numpy as np
from PIL import Image
from modules.utils.textblock import TextBlock
from modules.detection.clean_mask import generate_clean_mask
from modules.utils.device import resolve_device
from modules.inpainting.lama import LaMa
from modules.inpainting.schema import Config
from pipeline.inpainting import InpaintingHandler
OUT=ROOT/'docs/performance/outlined-clean-default-2026-11-01';OUT.mkdir(parents=True,exist_ok=True)
logging.basicConfig(filename=OUT/'run.log',level=logging.INFO)
pages=json.loads((ROOT/'docs/performance/clean-trial-2026-11-01/results.json').read_text(encoding='utf-8'))['pages']
handler=InpaintingHandler(None);handler.inpainter_cache=LaMa(resolve_device(True,'onnx'),backend='onnx')
records=[]
for page in pages:
 path=Path(page['input']);assert hashlib.sha256(path.read_bytes()).hexdigest()==page['sha256']
 image=np.asarray(Image.open(path).convert('RGB')).copy()
 blocks=[TextBlock(text_bbox=np.array(b['box']),bubble_bbox=np.array(b['bubble']) if b['bubble'] is not None else None,text_class=b['class'],text=b['text']) for b in page['blocks']]
 mask=generate_clean_mask(image,blocks)
 output=handler.inpaint_image(image.copy(),mask.copy(),Config(hd_strategy='Resize',hd_strategy_resize_limit=960),blocks)
 assert output.dtype==np.uint8 and output.shape==image.shape and np.isfinite(output).all()
 # Preview publishes exactly the editable mask; neural processing must not widen it.
 output=np.where(mask[:,:,None]>0,output,image)
 assert np.array_equal(output[mask==0],image[mask==0])
 Image.fromarray(mask).save(OUT/f"page-{page['page']}-mask.png")
 Image.fromarray(output).save(OUT/f"page-{page['page']}-clean.png")
 record={'page':page['page'],'outside_mask_changed':0,'mask_pixels':int((mask>0).sum())}
 if page['page']==2:
  expected=np.asarray(Image.open(ROOT/'docs/performance/outlined-clean-2026-11-01/lama-k49-original.png'))
  actual=output[38:1138,94:950]
  record['reviewed_k49_crop_max_pixel_difference']=int(np.abs(actual.astype(int)-expected.astype(int)).max())
  assert np.array_equal(actual,expected)
  Image.fromarray(actual).save(OUT/'page-2-reviewed-crop.png')
 records.append(record);print(record,flush=True)
 assert hashlib.sha256(path.read_bytes()).hexdigest()==page['sha256']
(OUT/'checks.json').write_text(json.dumps(records,indent=2),encoding='utf-8')
