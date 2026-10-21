"""Retained native Paddle DB/quad flow against actual Python engine; cached artifacts only."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys

ROOT=Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT))


def main():
    import numpy as np
    import onnxruntime as ort
    from PIL import Image,ImageDraw,ImageFont
    from modules.utils.download import ModelDownloader,ModelID
    from modules.utils.textblock import TextBlock
    from modules.ocr.ppocr.engine import PPOCRv5Engine,_make_ppocr_session_options,_rec_target_width,_crop_line
    from modules.ocr.ppocr.preprocessing import crop_quad,det_preprocess,rec_resize_norm
    from modules.ocr.ppocr.postprocessing import CTCLabelDecoder
    parser=argparse.ArgumentParser()
    parser.add_argument('--binary',type=Path,required=True)
    parser.add_argument('--lapack-dll',type=Path,required=True)
    parser.add_argument('--output-directory',type=Path,required=True)
    args=parser.parse_args()
    output=args.output_directory.resolve()
    if output==ROOT/'build' or not output.is_relative_to(ROOT/'build'):raise ValueError('new directory under build required')
    output.mkdir()
    def forbidden(*args,**kwargs):raise RuntimeError('model download forbidden')
    ModelDownloader.ensure=forbidden;ModelDownloader.get=forbidden;ModelDownloader.file_path_map=forbidden
    def artifacts(modelid):
        spec=ModelDownloader.registry[modelid]
        paths=[Path(spec.save_dir)/name for name in spec.files]
        for path,digest in zip(paths,spec.sha256):
            if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest()!=digest:raise ValueError(f'missing/unpinned cached artifact {path.name}')
        return paths
    detector=artifacts(ModelID.PPOCR_V5_DET_MOBILE)[0]
    models=detector.parent.parent
    dll=Path(ort.__file__).parent/'capi/onnxruntime.dll'
    image=Image.new('RGB',(320,180),'white');draw=ImageDraw.Draw(image)
    draw.text((10,25),'日本語 OCR',fill='black',font=ImageFont.truetype('C:/Windows/Fonts/msgothic.ttc',32))
    draw.text((12,90),'Native exact test',fill='black',font=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',24))
    rgb=np.array(image)
    report={'cases':[],'guards':[],'lapack_sha256':hashlib.sha256(args.lapack_dll.read_bytes()).hexdigest()}
    routes=[('ch','zh',ModelID.PPOCR_V6_REC_SMALL),('ja','ja',ModelID.PPOCR_V6_REC_SMALL),('en','en',ModelID.PPOCR_V5_REC_EN_MOBILE),('ko','ko',ModelID.PPOCR_V5_REC_KOREAN_MOBILE),('latin','de',ModelID.PPOCR_V5_REC_LATIN_MOBILE),('ru','ru',ModelID.PPOCR_V5_REC_ESLAV_MOBILE)]
    for route,lang,modelid in routes:
        paths=artifacts(modelid);engine=PPOCRv5Engine()
        threads=3 if route=='latin' else 6 if route=='ko' else 4
        engine.rec_sess=ort.InferenceSession(str(next(p for p in paths if p.suffix=='.onnx')),sess_options=_make_ppocr_session_options(threads),providers=['CPUExecutionProvider'])
        engine.decoder=CTCLabelDecoder(dict_path=str(next(p for p in paths if p.suffix=='.txt')))
        options=ort.SessionOptions();options.log_severity_level=3
        engine.det_sess=ort.InferenceSession(str(detector),sess_options=options,providers=['CPUExecutionProvider'])
        for variant in ['no-lines','quad-lines']:
            case=output/(route+'-'+variant);case.mkdir();rgb.tofile(case/'image.rgb')
            lines=None if variant=='no-lines' else [[[7,19],[113,19],[113,64],[7,64]],[[8,90],[196,89],[196,118],[8,118]],[[1,1],[1,1],[1,1],[1,1]]]
            block_data=[{'block_id':'full-page','xyxy':[0,0,320,180],'source_lang':lang,'lines':lines},
                        {'block_id':'second-row','xyxy':[0,75,250,145],'source_lang':lang,'lines':lines,'direction':'vertical'}]
            request={'engine':'paddle-'+route,'width':320,'height':180,'rgb_file':'image.rgb','blocks':block_data,'lapack_dll':str(args.lapack_dll.resolve(strict=True))}
            (case/'request.json').write_text(json.dumps(request),encoding='utf-8')
            completed=subprocess.run([str(args.binary.resolve(strict=True)),str(dll),str(models),str(case/'request.json'),str(case/'native')],capture_output=True,text=True,timeout=135)
            if completed.returncode:
                report['cases'].append({'case':route+'-'+variant,'exact':False,'returncode':completed.returncode,'stderr':completed.stderr.strip()})
                (output/'report.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
                raise RuntimeError(completed.stderr)
            actual=json.loads((case/'native/result.json').read_text(encoding='utf-8'))
            blocks=[TextBlock(text_bbox=np.array(b['xyxy']),source_lang=lang,lines=b['lines'],direction=b.get('direction','')) for b in block_data]
            expected=engine.process_image(rgb,blocks)
            text_exact=[b.text for b in expected]==[b['text'] for b in actual['blocks']]
            details={'case':route+'-'+variant,'text_exact':text_exact,'python_text':[b.text for b in expected],'native_text':[b['text'] for b in actual['blocks']]}
            if variant=='no-lines':
                expected_input=det_preprocess(rgb)
                native_input=np.fromfile(case/'native/det-input.f32',dtype=np.float32).reshape(actual['detector']['input_shape'])
                expected_map=engine.det_sess.run(None,{engine.det_sess.get_inputs()[0].name:expected_input})[0]
                native_map=np.fromfile(case/'native/det-output.f32',dtype=np.float32).reshape(actual['detector']['probability_shape'])
                boxes,_=engine.det_post(expected_map,(180,320))
                crops=[crop_quad(rgb,quad.astype(np.float32)) for quad in boxes]
                line_results=[b['lines'][0] for b in actual['detections']]
                details.update(detector_input_exact=bool(np.array_equal(expected_input,native_input)),detector_map_exact=bool(np.array_equal(expected_map,native_map)),quads_exact=bool(np.array_equal(boxes,np.array(actual['detector']['boxes']))))
            else:
                crops=[];line_results=[]
                from modules.ocr.ppocr.engine import _should_rotate_line_crops
                for block,native in zip(blocks,actual['blocks']):
                    rotate=_should_rotate_line_crops(block)
                    active=[block.xyxy] if block.direction.strip().lower()=='vertical' and not rotate else lines
                    for line in active:
                        crop=_crop_line(rgb,line,rotate)
                        if crop is not None and crop.size>0:crops.append(crop)
                    line_results.extend(native['lines'])
            buckets={};expected_tensors=[]
            for i,crop in enumerate(crops):
                target=_rec_target_width(crop)
                tensor=rec_resize_norm(crop,max_wh_ratio=target/48.)
                expected_tensors.append(tensor);buckets.setdefault(target,[]).append(i)
            expected_logits=[None]*len(crops)
            for target,indices in buckets.items():
                logits=engine.rec_sess.run(None,{engine.rec_sess.get_inputs()[0].name:np.stack([expected_tensors[i] for i in indices])})[0]
                if logits.shape[1]>logits.shape[2]:logits=logits.transpose(0,2,1)
                for i,values in zip(indices,logits):expected_logits[i]=values
            tensor_exact=logits_exact=len(crops)==len(line_results)
            for tensor,logits,line in zip(expected_tensors,expected_logits,line_results):
                native_tensor=np.fromfile(case/'native'/line['preprocessing_file'],dtype=np.float32).reshape(tensor.shape)
                native_logits=np.fromfile(case/'native'/line['logits_file'],dtype=np.float32).reshape(line['logits_shape'])
                tensor_exact=tensor_exact and np.array_equal(tensor,native_tensor)
                logits_exact=logits_exact and np.array_equal(logits,native_logits)
            details.update(preprocessing_exact=bool(tensor_exact),logits_exact=bool(logits_exact))
            details['exact']=all(v for k,v in details.items() if k.endswith('_exact'))
            report['cases'].append(details)
    base={'engine':'paddle-en','width':320,'height':180,'rgb_file':'image.rgb','blocks':[{'block_id':'full','xyxy':[0,0,320,180]}]}
    for name,fields,modelroot,message in [
            ('missing-lapack',{},models,'requires explicit pinned LAPACK DLL'),
            ('wrong-lapack',{'lapack_dll':str(dll.resolve())},models,'unverified LAPACK artifact hash'),
            ('missing-detector',{'lapack_dll':str(args.lapack_dll.resolve())},output,'missing local Paddle artifact'),
            ('output-budget',{'engine':'paddle-ja','blocks':[{'block_id':'budget','xyxy':[0,0,320,180],'lines':[[0,0,320,48]]*24}]},models,'conservative output allocation guard')]:
        case=output/('guard-'+name);case.mkdir();rgb.tofile(case/'image.rgb')
        (case/'request.json').write_text(json.dumps({**base,**fields}),encoding='utf-8')
        completed=subprocess.run([str(args.binary.resolve()),str(dll),str(modelroot),str(case/'request.json'),str(case/'native')],capture_output=True,text=True,timeout=135)
        exact=completed.returncode!=0 and message in completed.stderr and not (case/'native/result.json').exists()
        report['guards'].append({'case':name,'exact':exact,'stderr':completed.stderr.strip(),'published_result':False})
    (output/'report.json').write_text(json.dumps(report,indent=2,ensure_ascii=False),encoding='utf-8')
    print(json.dumps({'cases':len(report['cases']),'guards':len(report['guards']),'exact':all(c['exact'] for c in report['cases']+report['guards'])}))
    assert all(c['exact'] for c in report['cases']+report['guards']),'retained flow parity failed; report retained'


if __name__=='__main__':main()
