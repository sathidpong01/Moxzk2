"""Strict source oracle for native automatic pipeline masks; generated fixtures only."""
import argparse,json,sys,subprocess
from pathlib import Path
import numpy as np
from PIL import Image
ROOT=Path(__file__).resolve().parents[3];sys.path.insert(0,str(ROOT))
from modules.utils.image_utils import build_block_mask_data,generate_mask
from types import SimpleNamespace
from pipeline.inpainting import InpaintingHandler

def fixtures():
 base=dict(xyxy=[28,25,50,48],bubble_xyxy=[8,7,86,79],text_class='text_bubble',text='test',translation='',font_color=None)
 image=np.full((90,100,3),240,np.uint8)
 image[6:9,7:88]=0;image[78:81,7:88]=0;image[7:80,7:10]=0;image[7:80,85:88]=0
 image[28:45,30:33]=0;image[28:31,30:48]=0;image[42:45,30:48]=0;image[28:45,45:48]=0
 for name,changes,padding,require,clip in [('bubble',{},5,True,True),('even',{},4,True,True),('one',{},1,True,True),('no-clip',{},5,True,False),('manual',dict(text=''),5,False,True),('skip-empty',dict(text=''),5,True,True),('translation',dict(text='',translation='translated'),5,True,True),('plain',dict(text_class='text_free',bubble_xyxy=None),5,True,True),('crop-edge',dict(xyxy=[0,0,50,48],bubble_xyxy=None),5,True,True)]:
  yield name,image.copy(),[dict(base,**changes)],padding,require,clip
 for name,change in [('touching',lambda a:a.__setitem__((slice(30,32),slice(46,88)),0)),('tones',lambda a:a.__setitem__((slice(10,76),slice(52,84)),180)),('small-glyph',lambda a:a.__setitem__((slice(35,37),slice(53,55)),0))]:
  a=image.copy();change(a);yield name,a,[base],5,True,True
 a=image.copy();a[10:76,10:84]=[236,232,228];a[28:45,30:33]=0;a[28:31,30:48]=0;yield 'colored-solid',a,[base],2,True,True
 a=image.copy();a[10:76,10:84]=[240,240,240];a[14:21,15:30]=[230,230,230];a[28:45,30:33]=0;yield 'uniform-low-tone',a,[base],3,True,True
 a=image.copy();a[14:21,15:30]=[210,210,210];yield 'nonuniform-reject',a,[base],3,True,True
 for mode in ['manual-stroke-text','manual-stroke-background','manual-stroke-edge','manual-stroke-broad','manual-stroke-neighbor']:
  yield mode,image.copy(),[base],5,True,True
 yield 'multi-block',image.copy(),[base,dict(base,xyxy=[34,30,54,51])],5,True,True
 yield 'flat-white',np.full_like(image,255),[base],5,True,True
 yield 'flat-black',np.zeros_like(image),[base],5,True,True
 rng=np.random.default_rng(9042)
 for n in range(24):
  a=np.full((50+n%3,70+n%5,3),[30,80,220] if n%2 else [225,240,245],np.uint8)
  for _ in range(12):
   x=int(rng.integers(0,a.shape[1]-5));y=int(rng.integers(0,a.shape[0]-5));a[y:y+int(rng.integers(1,9)),x:x+int(rng.integers(1,9))]=rng.integers(0,256,3)
  b=dict(base,xyxy=[10,8,55,40],bubble_xyxy=[2,2,65,45] if n%3 else None,text_class='text_bubble' if n%3 else 'text_free')
  yield f'random-{n}',a,[b],1+n%8,True,True

def run(binary,output):
 output.mkdir(parents=True,exist_ok=False);names=[];expected=[]
 for name,image,blocks,padding,require,clip in fixtures():
  names.append(name);d=output/name;d.mkdir();Image.fromarray(image).save(d/'image.png')
  (d/'input.json').write_text(json.dumps(dict(blocks=blocks,padding=padding,require=require,clip=clip)),encoding='utf-8')
  objs=[SimpleNamespace(**b) for b in blocks];bounds=[]
  for i,b in enumerate(objs):
   mask,r=build_block_mask_data(image,b,padding,require,clip);bounds.append(None if r is None else list(r))
   if mask is not None:Image.fromarray(mask).save(d/f'python-block-{i}.png')
  generated=generate_mask(image,objs,padding);Image.fromarray(generated).save(d/'python-mask.png')
  fast_mask=generated.copy()
  if name.startswith('manual-stroke'):
   fast_mask[:]=0
   if name.endswith('text'):fast_mask[24:49,25:52]=255
   elif name.endswith('background'):fast_mask[52:59,58:67]=255
   elif name.endswith('edge'):fast_mask[3:25,3:25]=255
   elif name.endswith('broad'):fast_mask[12:74,12:82]=255
   else:fast_mask[29:34,42:94]=255
  Image.fromarray(fast_mask).save(d/'fast-mask.png')
  fast,residual,cleaned=InpaintingHandler(None)._apply_fast_bubble_cleanup(image,fast_mask,objs)
  Image.fromarray(fast).save(d/'python-fast.png');Image.fromarray(residual).save(d/'python-residual.png');(d/'python-fast-count.json').write_text(str(cleaned));expected.append(bounds)
 (output/'cases.json').write_text(json.dumps(names),encoding='utf-8')
 subprocess.run([str(binary.resolve()),str(output.resolve())],check=True)
 results=[]
 for name,bounds in zip(names,expected):
  d=output/name;actual=json.loads((d/'native-bounds.json').read_text());diffs=[]
  for i,r in enumerate(bounds):
   diffs.append(None if r is None else int(np.count_nonzero(np.array(Image.open(d/f'python-block-{i}.png'))!=np.array(Image.open(d/f'native-block-{i}.png')))))
  maskdiff=int(np.count_nonzero(np.array(Image.open(d/'python-mask.png'))!=np.array(Image.open(d/'native-mask.png'))))
  fastdiff=int(np.count_nonzero(np.array(Image.open(d/'python-fast.png'))!=np.array(Image.open(d/'native-fast.png'))))
  residualdiff=int(np.count_nonzero(np.array(Image.open(d/'python-residual.png'))!=np.array(Image.open(d/'native-residual.png'))))
  counts=(d/'python-fast-count.json').read_text()==(d/'native-fast-count.json').read_text()
  results.append(dict(case=name,fast_different_bytes=fastdiff,residual_different_bytes=residualdiff,cleaned_count_exact=counts,bounds_exact=bounds==actual,block_different_bytes=diffs,mask_different_bytes=maskdiff,exact=bounds==actual and all(v in (None,0) for v in diffs) and maskdiff==0 and fastdiff==0 and residualdiff==0 and counts))
 (output/'comparison.json').write_text(json.dumps(results,indent=2),encoding='utf-8');print(json.dumps(results,indent=2));assert all(r['exact'] for r in results)
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--binary',type=Path,required=True);p.add_argument('--output',type=Path,required=True);a=p.parse_args();run(a.binary,a.output)
