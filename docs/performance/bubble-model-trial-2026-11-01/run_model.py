from pathlib import Path
import sys,json,time,hashlib,statistics,os
ROOT=Path(__file__).resolve().parents[3]; sys.path.insert(0,str(ROOT))
import numpy as np
from PIL import Image
import psutil
BASE=ROOT/'build/bubble-model-trial-2026-11-01'
INPUTS=[Path('C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-4ba0726f-847d-43df-8028-bda16d17c080.webp'),Path('C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-58d35ad7-4a2c-4bfb-8260-1a0f7beb65ff.webp')]
def ort_options():
 import onnxruntime as ort
 opt=ort.SessionOptions(); opt.intra_op_num_threads=4; opt.inter_op_num_threads=1; opt.execution_mode=ort.ExecutionMode.ORT_SEQUENTIAL; opt.log_severity_level=3
 return opt
key=sys.argv[1]; process=psutil.Process(); images=[Image.open(p).convert('RGB') for p in INPUTS]
start=time.perf_counter(); inference=[]
if key in ['current','x']:
 import onnxruntime as ort
 models_base_dir=Path(os.environ["LOCALAPPDATA"])/"Moxzk/models"
 _make_rtdetr_session_options=ort_options
 path=Path(models_base_dir)/'detection/detector-v4-s_int8.onnx' if key=='current' else BASE/'tori29umai-model.onnx'
 size=640 if key=='current' else 1280; threshold=.3 if key=='current' else .5
 session=ort.InferenceSession(str(path),_make_rtdetr_session_options(),providers=['CPUExecutionProvider'])
 def run(im):
  rgb=np.asarray(im.resize((size,size),Image.Resampling.BILINEAR if key=='x' else Image.Resampling.BICUBIC),np.float32)/255
  t=time.perf_counter(); labels,boxes,scores=session.run(None,{'images':rgb.transpose(2,0,1)[None],'orig_target_sizes':np.array([im.size],np.int64)})[:3]; inference.append(time.perf_counter()-t)
  labels,boxes,scores=labels[0],boxes[0],scores[0]
  assert np.isfinite(boxes).all() and np.isfinite(scores).all()
  wanted=np.isin(labels,[1,2]) if key=='current' else labels==1
  keep=wanted&(scores>=threshold)
  return {'boxes':boxes[keep].tolist(),'scores':scores[keep].tolist(),'bubbles':boxes[(labels==0)&(scores>=threshold)].tolist() if key=='current' else [],'mask_polygons':[],'text_at_03':int((wanted&(scores>=.3)).sum()),'text_boxes_at_03':boxes[wanted&(scores>=.3)].tolist(),'text_scores_at_03':scores[wanted&(scores>=.3)].tolist(),'all_above_threshold':[{'class':int(l),'score':float(s),'box':b.tolist()} for l,b,s in zip(labels,boxes,scores) if s>=threshold]}
else:
 import torch
 torch.set_num_threads(4); torch.set_num_interop_threads(1)
 from ultralytics import YOLO
 path=BASE/('ogkalu-comic-speech-bubble-detector.pt' if key=='og' else 'kitsumed-model_dynamic.onnx')
 size=1024 if key=='og' else 640; threshold=.25
 model=YOLO(str(path),task='detect' if key=='og' else 'segment')
 configured=False
 def run(im):
  global configured
  result=model.predict(source=im,imgsz=size,conf=threshold,iou=.7,device='cpu',rect=False,verbose=False)[0]
  if key=='kit' and not configured:
   import onnxruntime as ort
   _make_rtdetr_session_options=ort_options
   model.predictor.model.backend.session=ort.InferenceSession(str(path),_make_rtdetr_session_options(),providers=['CPUExecutionProvider'])
   configured=True
   result=model.predict(source=im,imgsz=size,conf=threshold,iou=.7,device='cpu',rect=False,verbose=False)[0]
  boxes=result.boxes.xyxy.cpu().numpy(); assert np.isfinite(boxes).all()
  return {'boxes':boxes.tolist(),'scores':result.boxes.conf.cpu().numpy().tolist(),'bubbles':[],'mask_polygons':[] if result.masks is None else [p.tolist() for p in result.masks.xy],'speed_ms':result.speed}
load=time.perf_counter()-start
initial=[]
for i,im in enumerate(images):
 t=time.perf_counter(); r=run(im); initial.append(r); print(key,'warmup',i+1,len(r['boxes']),round(time.perf_counter()-t,2),flush=True)
rows=[{'detections':r,'seconds':[],'rss_bytes':[]} for r in initial]
for repeat in range(5):
 for i in ([0,1] if repeat%2==0 else [1,0]):
  t=time.perf_counter(); r=run(images[i]); elapsed=time.perf_counter()-t
  assert np.allclose(r['boxes'],initial[i]['boxes'])
  rows[i]['seconds'].append(elapsed); rows[i]['rss_bytes'].append(process.memory_info().rss)
 print(key,'round',repeat+1,flush=True)
for r in rows:
 r.update(median=statistics.median(r['seconds']),min=min(r['seconds']),max=max(r['seconds']))
report={'key':key,'path':str(path),'sha256':hashlib.sha256(path.read_bytes()).hexdigest(),'input_size':size,'threshold':threshold,'load_seconds':load,'cpu':'AMD Ryzen 5 3500','providers':'CPU only','threads':4,'failures':0,'ort_seconds':inference,'peak_working_set_bytes':getattr(process.memory_info(),'peak_wset',None),'inputs':[{'path':str(p),'sha256':hashlib.sha256(p.read_bytes()).hexdigest(),'size':list(im.size)} for p,im in zip(INPUTS,images)],'pages':rows}
(BASE/(key+'-results.json')).write_text(json.dumps(report,indent=2),encoding='utf-8')
print(json.dumps({'key':key,'pages':[{'boxes':len(r['detections']['boxes']),'median':r['median']} for r in rows],'peak_MB':report['peak_working_set_bytes']/1048576},indent=2),flush=True)


