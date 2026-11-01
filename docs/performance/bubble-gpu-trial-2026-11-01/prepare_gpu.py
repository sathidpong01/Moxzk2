from pathlib import Path
import sys,os
ROOT=Path(__file__).resolve().parents[3]
sys.path.append(str(ROOT/'build/bubble-model-trial-2026-11-01/venv/Lib/site-packages'))
os.environ['YOLO_AUTOINSTALL']='False'
import onnx
from onnxconverter_common import float16
from onnxruntime.transformers.float16 import convert_float_to_float16,DEFAULT_OP_BLOCK_LIST
from onnxruntime.transformers.onnx_model import OnnxModel
B=ROOT/'build/bubble-model-trial-2026-11-01'; O=ROOT/'build/bubble-gpu-trial-2026-11-01'
export=B/'ogkalu-comic-speech-bubble-detector.onnx'
if not export.exists():
 from ultralytics import YOLO
 YOLO(str(B/'ogkalu-comic-speech-bubble-detector.pt')).export(format='onnx',imgsz=1024,device='cpu',simplify=False,dynamic=False,opset=17)
for key,source,target in [('x',B/'tori29umai-model.onnx',O/'x-mixed-fp16.onnx'),('og',export,O/'og-fp16.onnx'),('kit',B/'kitsumed-model_dynamic.onnx',O/'kit-ort-fp16.onnx')]:
 model=onnx.load(str(source))
 if key=='og': model=float16.convert_float_to_float16(model,keep_io_types=True)
 else: model=convert_float_to_float16(model,keep_io_types=True,op_block_list=list(DEFAULT_OP_BLOCK_LIST)+(['GridSample'] if key=='x' else [])); OnnxModel(model).topological_sort()
 onnx.save(model,str(target)); onnx.checker.check_model(str(target)); print(key,'converted and checked',flush=True)
