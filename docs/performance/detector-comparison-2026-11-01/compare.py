from pathlib import Path
import sys, json, time, hashlib, statistics, platform
ROOT=Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT))
import numpy as np
from PIL import Image, ImageDraw, ImageFont
import onnxruntime as ort
from modules.utils.download import models_base_dir
from modules.detection.rtdetr_v2_onnx import RTDetrV2ONNXDetection, _make_rtdetr_session_options
from modules.detection.ctd_mask import _resize_input
from modules.ocr.ppocr.engine import PPOCRv5Engine, _make_ppocr_session_options
from modules.ocr.ppocr.preprocessing import det_preprocess
OUT=Path(__file__).parent
FILES=[Path('C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-4ba0726f-847d-43df-8028-bda16d17c080.webp'),Path('C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-58d35ad7-4a2c-4bfb-8260-1a0f7beb65ff.webp')]
MODELS=[Path(models_base_dir)/p for p in ['detection/detector-v4-s_int8.onnx','detection/comictextdetector.pt.onnx','ocr/ppocr-v5-onnx/ch_PP-OCRv5_mobile_det.onnx']]
def nms(boxes,scores,classes,threshold=.35):
    order=np.argsort(-scores); keep=[]
    while len(order):
        i=int(order[0]); keep.append(i); other=order[1:]
        intersection=np.maximum(0,np.minimum(boxes[i,2:],boxes[other,2:])-np.maximum(boxes[i,:2],boxes[other,:2])).prod(axis=1)
        area=np.maximum(0,boxes[:,2:]-boxes[:,:2]).prod(axis=1)
        iou=intersection/np.maximum(area[i]+area[other]-intersection,1e-9)
        order=other[(iou<=threshold)|(classes[other]!=classes[i])]
    return keep[:300]
assert nms(np.array([[0,0,10,10],[0,0,10,10],[20,20,30,30]]),np.array([.9,.8,.7]),np.array([0,0,0]))==[0,2]
assert nms(np.array([[0,0,10,10],[0,0,10,10]]),np.array([.9,.8]),np.array([0,1]))==[0,1]
images=[np.array(Image.open(p).convert('RGB')) for p in FILES]
sessions=[]; loads=[]
for path in MODELS:
    start=time.perf_counter(); sessions.append(ort.InferenceSession(str(path),_make_rtdetr_session_options(),providers=['CPUExecutionProvider'])); loads.append(time.perf_counter()-start)
rt=RTDetrV2ONNXDetection(); rt.session=sessions[0]
pp=PPOCRv5Engine(); pp.det_sess=sessions[2]
def run_rt(img):
    bubbles,boxes=rt._detect_single_image(img)
    return {'boxes':np.asarray(boxes).reshape(-1,4).tolist(),'bubbles':np.asarray(bubbles).reshape(-1,4).tolist()}
def run_ctd(img):
    h,w=img.shape[:2]; r=1024/max(h,w); sw,sh=round(w*r),round(h*r)
    padded=np.zeros((1024,1024,3),np.uint8); padded[:sh,:sw]=_resize_input(img,sw,sh)
    x=np.ascontiguousarray(padded[:,:,::-1].transpose(2,0,1)[None],dtype=np.float32)/255
    pred=sessions[1].run(['blk'],{'images':x})[0][0]
    assert pred.shape[1]==7 and np.isfinite(pred).all()
    pred=pred[pred[:,4]>.4]; scores=pred[:,4]*pred[:,5:].max(axis=1); cls=pred[:,5:].argmax(axis=1)
    valid=scores>.4; pred,scores,cls=pred[valid],scores[valid],cls[valid]
    boxes=np.column_stack([pred[:,:2]-pred[:,2:4]/2,pred[:,:2]+pred[:,2:4]/2])
    keep=nms(boxes,scores,cls); boxes=boxes[keep]; boxes[:,[0,2]]*=w/sw; boxes[:,[1,3]]*=h/sh
    return {'boxes':boxes.tolist(),'scores':scores[keep].tolist(),'classes':cls[keep].tolist()}
def run_pp(img):
    boxes,scores=pp._det_infer(img)
    return {'boxes':[[float(q[:,0].min()),float(q[:,1].min()),float(q[:,0].max()),float(q[:,1].max())] for q in boxes],'quads':np.asarray(boxes).tolist(),'scores':list(map(float,scores))}
fns=[run_rt,run_ctd,run_pp]; names=['RT-DETR v4-s INT8','Comic Text Detector (blocks)','PP-OCRv5 mobile (lines)']
results=[[None]*2 for _ in fns]; times=[[[] for _ in images] for _ in fns]
for j,fn in enumerate(fns):
    for i,img in enumerate(images):
        results[j][i]=fn(img)
        assert len(results[j][i]['boxes']) and np.isfinite(results[j][i]['boxes']).all()
        print('warmup',names[j],i+1,len(results[j][i]['boxes']),flush=True)
for repeat in range(5):
    for j in (range(3) if repeat%2==0 else reversed(range(3))):
        for i,img in enumerate(images):
            start=time.perf_counter(); result=fns[j](img); elapsed=time.perf_counter()-start
            assert np.allclose(result['boxes'],results[j][i]['boxes'])
            times[j][i].append(elapsed)
    print('round',repeat+1,flush=True)
report={'device':'CPUExecutionProvider, 4 intra-op threads, sequential','python':sys.version,'onnxruntime':ort.__version__,'cpu':platform.processor(),'failures':0,'inputs':[{'path':str(p),'sha256':hashlib.sha256(p.read_bytes()).hexdigest(),'size':[im.shape[1],im.shape[0]]} for p,im in zip(FILES,images)],'models':[]}
font=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',22)
small=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',16)
colors=['#e11d48','#2563eb','#059669']
for j,name in enumerate(names):
    report['models'].append({'name':name,'path':str(MODELS[j]),'sha256':hashlib.sha256(MODELS[j].read_bytes()).hexdigest(),'load_seconds':loads[j],'pages':[{'detections':results[j][i],'seconds':times[j][i],'median':statistics.median(times[j][i]),'min':min(times[j][i]),'max':max(times[j][i])} for i in range(2)]})
for i,img in enumerate(images):
    sheet=Image.new('RGB',(1800,930),'#f4f4f5'); draw=ImageDraw.Draw(sheet)
    for j,name in enumerate(names):
        thumb=Image.fromarray(img); thumb.thumbnail((590,840)); x=j*600+(600-thumb.width)//2; y=80
        sheet.paste(thumb,(x,y)); sx=thumb.width/img.shape[1]; sy=thumb.height/img.shape[0]
        for k,box in enumerate(results[j][i]['boxes']):
            a,b,c,d=box; coords=(x+a*sx,y+b*sy,x+c*sx,y+d*sy); draw.rectangle(coords,outline=colors[j],width=3)
            label=str(k+1); draw.rectangle((coords[0],coords[1]-19,coords[0]+28,coords[1]),fill=colors[j]); draw.text((coords[0]+2,coords[1]-19),label,font=small,fill='white')
        draw.text((j*600+12,12),name,font=font,fill=colors[j]); draw.text((j*600+12,43),f"{len(results[j][i]['boxes'])} boxes | median {statistics.median(times[j][i]):.3f} s",font=small,fill='black')
    sheet.save(OUT/f'page-{i+1}-comparison.jpg',quality=94)
    for j in range(3):
        annotated=Image.fromarray(img); d=ImageDraw.Draw(annotated)
        for k,box in enumerate(results[j][i]['boxes']):
            d.rectangle(tuple(box),outline=colors[j],width=5); d.text((box[0],max(0,box[1]-25)),str(k+1),font=font,fill=colors[j],stroke_width=1)
        annotated.save(OUT/f'page-{i+1}-model-{j+1}.jpg',quality=94)
(OUT/'results.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
print(json.dumps([{'name':m['name'],'pages':[{k:p[k] for k in ['median','min','max']}|{'boxes':len(p['detections']['boxes'])} for p in m['pages']]} for m in report['models']],indent=2),flush=True)
