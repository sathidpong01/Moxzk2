from pathlib import Path
import json,numpy as np,ast
from PIL import Image,ImageDraw
B=Path(__file__).resolve().parents[3]/'build/bubble-gpu-trial-2026-11-01'; quality={}
for key in ['current','x','og','kit']:
 d=json.loads((B/(key+'-results.json')).read_text()); ref=d['variants']['cpu']['pages']; summary={}
 for variant,r in d['variants'].items():
  assert 'error' not in r
  assert all(len(p['seconds'])==5 for p in r['pages'])
  if variant=='cpu': continue
  assert r['kernel_counts'].get('CUDAExecutionProvider',0)>0
  pages=[]
  for i,p in enumerate(r['pages']):
   a=np.asarray(ref[i]['detections']['boxes']); b=np.asarray(p['detections']['boxes']); ca=np.asarray(ref[i]['detections']['classes']); cb=np.asarray(p['detections']['classes']); assert len(a)==len(b); assert np.isfinite(b).all(); used=set(); matches=[]; deltas=[]
   for j,box in enumerate(a):
    inter=np.maximum(0,np.minimum(box[2:],b[:,2:])-np.maximum(box[:2],b[:,:2])).prod(axis=1); area=np.maximum(0,box[2:]-box[:2]).prod(); areas=np.maximum(0,b[:,2:]-b[:,:2]).prod(axis=1); iou=inter/np.maximum(area+areas-inter,1e-9); iou[cb!=ca[j]]=0
    for k in used: iou[k]=0
    k=int(np.argmax(iou)); used.add(k); matches.append(float(iou[k])); deltas.append(float(np.abs(box-b[k]).max()))
   print(key,variant,i+1,'min IoU',min(matches),'max delta',max(deltas),flush=True)
   if variant!='cuda-int8': assert min(matches)>.95
   row={'reference_count':len(a),'variant_count':len(b),'same_class_iou_gate_095':min(matches)>=.95,'min_same_class_iou':min(matches),'mean_same_class_iou':float(np.mean(matches)),'max_coordinate_difference_px':max(deltas)}
   if key=='kit':
    size=Image.open(d['inputs'][i]['path']).size; masks=[]
    for item in [ref[i]['detections'],p['detections']]:
     mask=Image.new('1',size); draw=ImageDraw.Draw(mask)
     for poly in item['mask_polygons']:
      assert np.isfinite(poly).all()
      if len(poly)>2: draw.polygon([tuple(v) for v in poly],fill=1)
     masks.append(np.array(mask,bool))
    row['union_mask_iou']=float((masks[0]&masks[1]).sum()/(masks[0]|masks[1]).sum()); assert row['union_mask_iou']>.99
   pages.append(row)
  summary[variant]=pages
 quality[key]=summary
(B/'quality-check.json').write_text(json.dumps(quality,indent=2)); print(json.dumps(quality,indent=2))
