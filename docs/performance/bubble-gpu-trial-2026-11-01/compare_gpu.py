from pathlib import Path
import sys,os,json,time,statistics,collections,threading,hashlib,gc
ROOT=Path(__file__).resolve().parents[3]; sys.path.insert(0,str(ROOT))
import numpy as np,onnxruntime as ort
from PIL import Image
sys.path.append(str(ROOT/'build/bubble-model-trial-2026-11-01/venv/Lib/site-packages'))
os.environ['YOLO_AUTOINSTALL']='False'
import torch,pynvml,psutil
from modules.utils.device import _usable_onnx_providers
assert 'CUDAExecutionProvider' in _usable_onnx_providers()
torch.set_num_threads(4); torch.set_num_interop_threads(1)
pynvml.nvmlInit(); handle=pynvml.nvmlDeviceGetHandleByIndex(0)
B=ROOT/'build/bubble-model-trial-2026-11-01'; O=ROOT/'build/bubble-gpu-trial-2026-11-01'; key=sys.argv[1]
paths={'current':Path(os.environ['LOCALAPPDATA'])/'Moxzk/models/detection/detector-v4-s_int8.onnx','x':B/'tori29umai-model.onnx','og':B/'ogkalu-comic-speech-bubble-detector.onnx','kit':B/'kitsumed-model_dynamic.onnx'}
size={'current':640,'x':1280,'og':1024,'kit':640}[key]; threshold={'current':.3,'x':.5,'og':.25,'kit':.25}[key]
files=[Path('C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-4ba0726f-847d-43df-8028-bda16d17c080.webp'),Path('C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-58d35ad7-4a2c-4bfb-8260-1a0f7beb65ff.webp')]
images=[Image.open(p).convert('RGB') for p in files]
variants=['cpu','cuda-fp32','cuda-fp16'] if key!='current' else ['cpu','cuda-int8']
rows={}; stop=threading.Event(); vram_samples=[]
def sample():
 while not stop.wait(.025):
  try: vram_samples.append(pynvml.nvmlDeviceGetMemoryInfo(handle).used)
  except Exception: pass
baseline=pynvml.nvmlDeviceGetMemoryInfo(handle).used; monitor=threading.Thread(target=sample,daemon=True); monitor.start()
class Runner:
 def __init__(self,variant):
  self.variant=variant; self.calls=[]; self.path=paths[key] if variant!='cuda-fp16' else O/({'x':'x-mixed-fp16.onnx','og':'og-fp16.onnx','kit':'kit-ort-fp16.onnx'}[key])
  opt=ort.SessionOptions(); opt.intra_op_num_threads=4; opt.inter_op_num_threads=1; opt.execution_mode=ort.ExecutionMode.ORT_SEQUENTIAL; opt.log_severity_level=4; opt.enable_profiling=variant!='cpu'; opt.profile_file_prefix=str(O/(key+'-'+variant))
  providers=['CPUExecutionProvider'] if variant=='cpu' else [('CUDAExecutionProvider',{'cudnn_conv_algo_search':'EXHAUSTIVE','gpu_mem_limit':str(2*1024**3),'cudnn_conv_use_max_workspace':'1'}),'CPUExecutionProvider']
  t=time.perf_counter(); self.session=ort.InferenceSession(str(self.path),opt,providers=providers); self.load=time.perf_counter()-t
  assert self.session.get_providers()[0]==('CPUExecutionProvider' if variant=='cpu' else 'CUDAExecutionProvider')
  if key in ['og','kit']:
   from ultralytics import YOLO
   self.model=YOLO(str(paths[key]),task='detect' if key=='og' else 'segment')
   self.model.predict(source=images[0],imgsz=size,device='cpu',rect=False,verbose=False,conf=threshold,iou=.7)
   self.model.predictor.model.backend.session=self.session
 def run(self,im):
  if key in ['current','x']:
   rgb=np.asarray(im.resize((size,size),Image.Resampling.BICUBIC if key=='current' else Image.Resampling.BILINEAR),np.float32)/255
   t=time.perf_counter(); labels,boxes,scores=self.session.run(None,{'images':rgb.transpose(2,0,1)[None],'orig_target_sizes':np.array([im.size],np.int64)})[:3]; self.calls.append(time.perf_counter()-t)
   labels,boxes,scores=labels[0],boxes[0],scores[0]; assert np.isfinite(boxes).all() and np.isfinite(scores).all(); wanted=np.isin(labels,[1,2]) if key=='current' else labels==1; keep=wanted&(scores>=threshold)
   return {'boxes':boxes[keep].tolist(),'scores':scores[keep].tolist(),'classes':labels[keep].tolist(),'mask_polygons':[],'text_boxes_at_03':boxes[wanted&(scores>=.3)].tolist(),'text_scores_at_03':scores[wanted&(scores>=.3)].tolist()}
  r=self.model.predict(source=im,imgsz=size,device='cpu',rect=False,verbose=False,conf=threshold,iou=.7)[0]
  boxes=r.boxes.xyxy.cpu().numpy(); assert np.isfinite(boxes).all()
  return {'boxes':boxes.tolist(),'scores':r.boxes.conf.cpu().numpy().tolist(),'classes':r.boxes.cls.cpu().numpy().astype(int).tolist(),'mask_polygons':[] if r.masks is None else [p.tolist() for p in r.masks.xy],'speed_ms':r.speed}
runners={}
for variant in variants:
 try:
  runners[variant]=Runner(variant); initial=[]
  for im in images: initial.append(runners[variant].run(im))
  rows[variant]={'path':str(runners[variant].path),'sha256':hashlib.sha256(runners[variant].path.read_bytes()).hexdigest(),'providers':runners[variant].session.get_providers(),'load_seconds':runners[variant].load,'pages':[{'detections':r,'seconds':[]} for r in initial]}
  if variant!='cpu': rows[variant]['profile_path']=runners[variant].session.end_profiling()
  print(key,variant,'warm',list(map(lambda r:len(r['boxes']),initial)),flush=True)
 except Exception as e: print(key,variant,'FAILED',str(e)[:400],flush=True); rows[variant]={'error':str(e)}
for repeat in range(5):
 order=list(runners) if repeat%2==0 else list(reversed(runners))
 for variant in order:
  if 'error' in rows[variant]: continue
  for i in ([0,1] if repeat%2==0 else [1,0]):
   t=time.perf_counter(); r=runners[variant].run(images[i]); elapsed=time.perf_counter()-t; initial=rows[variant]['pages'][i]['detections']; assert np.allclose(r['boxes'],initial['boxes'],atol=.01)
   rows[variant]['pages'][i]['seconds'].append(elapsed)
 print(key,'interleaved round',repeat+1,flush=True)
for variant,r in runners.items():
 if 'error' in rows[variant]: continue
 for page in rows[variant]['pages']:
  ts=page['seconds']; page.update(median=statistics.median(ts),min=min(ts),max=max(ts))
 rows[variant]['inference_seconds']=r.calls
 if variant!='cpu':
  events=json.loads(Path(rows[variant]['profile_path']).read_text()); kernel=[e for e in events if e.get('cat')=='Node']; rows[variant]['kernel_counts']=dict(collections.Counter(e.get('args',{}).get('provider','unknown') for e in kernel)); rows[variant]['cpu_ops']=dict(collections.Counter(e.get('args',{}).get('op_name','unknown') for e in kernel if e.get('args',{}).get('provider')=='CPUExecutionProvider')); rows[variant]['gpu_ops']=dict(collections.Counter(e.get('args',{}).get('op_name','unknown') for e in kernel if e.get('args',{}).get('provider')=='CUDAExecutionProvider'))
  assert rows[variant]['kernel_counts'].get('CUDAExecutionProvider',0)>0
stop.set(); monitor.join(); result={'key':key,'size':size,'threshold':threshold,'runtime':ort.__version__,'numpy':np.__version__,'GPU':pynvml.nvmlDeviceGetName(handle),'VRAM_total_bytes':pynvml.nvmlDeviceGetMemoryInfo(handle).total,'device_used_baseline_bytes':baseline,'device_used_peak_bytes':max(vram_samples or [baseline]),'peak_process_working_set_bytes':psutil.Process().memory_info().peak_wset,'variants':rows,'inputs':[{'path':str(p),'sha256':hashlib.sha256(p.read_bytes()).hexdigest()} for p in files]}
(O/(key+'-results.json')).write_text(json.dumps(result,indent=2))
print(json.dumps({'key':key,'variants':{v:([round(p['median'],3) for p in r['pages']] if 'pages' in r else r) for v,r in rows.items()},'device_used_peak_MB':result['device_used_peak_bytes']/1048576},indent=2),flush=True)
