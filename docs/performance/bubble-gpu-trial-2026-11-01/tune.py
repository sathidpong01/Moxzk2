from pathlib import Path
import sys,json,time,gc,collections
ROOT=Path(__file__).resolve().parents[3]; sys.path.insert(0,str(ROOT))
import numpy as np,onnxruntime as ort
from PIL import Image
sys.path.append(str(ROOT/'build/bubble-model-trial-2026-11-01/venv/Lib/site-packages'))
from modules.utils.device import _usable_onnx_providers
assert 'CUDAExecutionProvider' in _usable_onnx_providers()
B=ROOT/'build/bubble-model-trial-2026-11-01'; O=ROOT/'build/bubble-gpu-trial-2026-11-01'
im=Image.open('C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-58d35ad7-4a2c-4bfb-8260-1a0f7beb65ff.webp').convert('RGB')
rows=[]
for key,size in [('x',1280),('og',1024),('kit',640)]:
 for precision in ['fp32','fp16']:
  p=({'x':B/'tori29umai-model.onnx','og':B/'ogkalu-comic-speech-bubble-detector.onnx','kit':B/'kitsumed-model_dynamic.onnx'}[key] if precision=='fp32' else O/(key+'-fp16.onnx'))
  for search in ['HEURISTIC','EXHAUSTIVE']:
   try:
    opt=ort.SessionOptions(); opt.intra_op_num_threads=4; opt.inter_op_num_threads=1; opt.log_severity_level=4
    s=ort.InferenceSession(str(p),opt,providers=[('CUDAExecutionProvider',{'cudnn_conv_algo_search':search,'gpu_mem_limit':str(4*1024**3),'cudnn_conv_use_max_workspace':'1'}),'CPUExecutionProvider']); assert s.get_providers()[0]=='CUDAExecutionProvider'
    feed={'images':np.asarray(im.resize((size,size)),np.float32).transpose(2,0,1)[None]/255}
    if key=='x': feed['orig_target_sizes']=np.array([im.size],np.int64)
    r=s.run(None,feed); assert all(np.isfinite(x).all() for x in r)
    times=[]
    for _ in range(3):
     t=time.perf_counter(); r=s.run(None,feed); times.append(time.perf_counter()-t)
    row={'key':key,'precision':precision,'search':search,'times':times,'outputs':[list(x.shape) for x in r]}; print(key,precision,search,[round(x,3) for x in times],flush=True); rows.append(row); del s; gc.collect()
   except Exception as e:
    rows.append({'key':key,'precision':precision,'search':search,'error':str(e)}); print(key,precision,search,'FAILED',str(e)[:240],flush=True)
   (O/'tuning.json').write_text(json.dumps(rows,indent=2))
