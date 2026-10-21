"""Independent imkit/Pillow quad oracle. No model download or application writes."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def main():
    import numpy as np
    from modules.ocr.ppocr.preprocessing import crop_quad
    from modules.ocr.ppocr.postprocessing import DBPostProcessor
    parser = argparse.ArgumentParser()
    parser.add_argument('--binary', type=Path, required=True)
    parser.add_argument('--output-directory', type=Path, required=True)
    parser.add_argument('--lapack-dll',type=Path)
    parser.add_argument('--recognizer',type=Path)
    parser.add_argument('--detector',action='store_true')
    args = parser.parse_args()
    output = args.output_directory.resolve()
    if not output.is_relative_to(ROOT / 'build') or output == ROOT / 'build':
        raise ValueError('new directory under build required')
    output.mkdir()
    y, x = np.indices((180, 320))
    rgb = np.stack(((x*3+y*7)%256, (x*11+y*2)%256, ((x//7+y//5)%2)*255), axis=2).astype(np.uint8)
    quads = [
        ('axis-integer', [[20,20],[220,20],[220,70],[20,70]]),
        ('axis-fractional', [[20.4,20.3],[220.6,20.3],[220.6,70.8],[20.4,70.8]]),
        ('perspective', [[21.2,18.6],[233.7,29.1],[211.4,90.8],[13.5,72.2]]),
        ('vertical', [[30,10],[70,12],[72,165],[28,164]]),
        ('outside', [[-3,-2],[160,0],[163,70],[-2,69]]),
    ]
    report = {'policy': 'Moxzk imkit + Pillow12.3.0, explicit DGESV' if args.lapack_dll else 'Moxzk imkit + Pillow12.3.0, nalgebra solve candidate', 'cases': []}
    if args.lapack_dll:
        import hashlib
        report['lapack_dll']={'path':str(args.lapack_dll.resolve()),'sha256':hashlib.sha256(args.lapack_dll.read_bytes()).hexdigest()}
    for name, quad in quads:
        case = output / name
        case.mkdir()
        (case/'image.rgb').write_bytes(rgb.tobytes())
        request = {'candidate':'moxzk-quad','width':320,'height':180,'rgb_file':'image.rgb','quads':[quad]}
        if args.lapack_dll: request['lapack_dll']=str(args.lapack_dll.resolve(strict=True))
        (case/'request.json').write_text(json.dumps(request), encoding='utf-8')
        result = subprocess.run([str(args.binary.resolve(strict=True)), 'unused.dll', str(case/'request.json'), str(case/'native')], capture_output=True, text=True, timeout=135)
        if result.returncode:
            raise RuntimeError(result.stderr)
        response = json.loads((case/'native/result.json').read_text(encoding='utf-8'))
        item = response['crops'][0]
        actual = np.fromfile(case/'native'/item['file'],dtype=np.uint8).reshape(item['height'],item['width'],3)
        expected = crop_quad(rgb, np.array(quad,dtype=np.float32))
        expected.tofile(case/'python.rgb')
        equal_shape = actual.shape == expected.shape
        delta = np.abs(actual.astype(np.int16)-expected.astype(np.int16)) if equal_shape else None
        report['cases'].append({'case':name,'exact': bool(equal_shape and np.array_equal(actual,expected)),
                                'expected_shape':list(expected.shape),'actual_shape':list(actual.shape),
                                'different_values':int(np.count_nonzero(delta)) if equal_shape else None,
                                'max_abs':int(delta.max(initial=0)) if equal_shape else None})
        if args.recognizer:
            import onnxruntime as ort
            from importlib.util import module_from_spec,spec_from_file_location
            spec=spec_from_file_location('ocr_oracle',Path(__file__).with_name('verify_native_ocr.py'))
            oracle=module_from_spec(spec)
            spec.loader.exec_module(oracle)
            dll=Path(ort.__file__).parent/'capi/onnxruntime.dll'
            for route,lang in [('paddle-ch','zh'),('paddle-ja','ja'),('paddle-en','en'),('paddle-ko','ko'),('paddle-latin','de'),('paddle-ru','ru')]:
                rh,rw=expected.shape[:2]
                blocks=[{'block_id':'quad-stable-id','xyxy':[0,0,rw,rh],'lines':[[0,0,rw,rh]],'source_lang':lang}]
                reference,models=oracle.paddle_reference(route,expected,blocks)
                rec=case/route;rec.mkdir()
                actual.tofile(rec/'image.rgb')
                (rec/'request.json').write_text(json.dumps({'engine':route,'width':rw,'height':rh,'rgb_file':'image.rgb','blocks':blocks}),encoding='utf-8')
                completed=subprocess.run([str(args.recognizer.resolve(strict=True)),str(dll),str(models),str(rec/'request.json'),str(rec/'native')],capture_output=True,text=True,timeout=135)
                if completed.returncode: raise RuntimeError(completed.stderr)
                native=json.loads((rec/'native/result.json').read_text(encoding='utf-8'))['blocks'][0]
                line=native['lines'][0];ref=reference['blocks'][0]
                tensor=np.fromfile(rec/'native'/line['preprocessing_file'],dtype=np.float32).reshape(3,48,line['target_width'])
                logits=np.fromfile(rec/'native'/line['logits_file'],dtype=np.float32).reshape(line['logits_shape'])
                exact_tensor=np.array_equal(tensor,ref['lines'][0]['preprocessing'])
                exact_logits=np.array_equal(logits,ref['lines'][0]['logits'])
                report['cases'].append({'case':name,'route':route,'stage':'retained-recognition-after-quad','exact':bool(exact_tensor and exact_logits and native['text']==ref['text']),
                                        'preprocessing_exact':bool(exact_tensor),'logits_exact':bool(exact_logits),'text_exact':native['text']==ref['text']})
    random = np.random.default_rng(43)
    for index, (h,w) in enumerate([(9,13),(37,47),(180,320)]):
        case = output / f'score-{index}'
        case.mkdir()
        probabilities = random.random((h,w),dtype=np.float32)
        polygons = [[[0,0],[w-1,0],[w-1,h-1],[0,h-1]],
                    [[1.2,2.3],[w-3.4,3.7],[w-4.9,h-1.2],[2.4,h-2.8]]]
        probabilities.tofile(case/'prob.f32')
        (case/'image.rgb').write_bytes(bytes(w*h*3))
        request = {'width':w,'height':h,'rgb_file':'image.rgb','probability_file':'prob.f32',
                   'probability_shape':[h,w],'score_boxes':polygons}
        (case/'request.json').write_text(json.dumps(request),encoding='utf-8')
        completed = subprocess.run([str(args.binary.resolve()),'unused.dll',str(case/'request.json'),str(case/'native')],capture_output=True,text=True,timeout=135)
        if completed.returncode: raise RuntimeError(completed.stderr)
        native = json.loads((case/'native/result.json').read_text(encoding='utf-8'))['moxzk_scores']
        for polygon,score in zip(polygons,native):
            expected = float(DBPostProcessor._score_fast(probabilities,np.array(polygon,dtype=np.float32)))
            report['cases'].append({'case':f'score-{index}','exact':score==expected,'python_score':expected,'native_score':score})
    from PIL import Image,ImageDraw
    post=DBPostProcessor(unclip_ratio=2.,use_dilation=False)
    maps=[]
    for name in ['empty','rectangle','hole','two-regions','boundary','tilted']:
        prob=np.zeros((96,160),dtype=np.float32)
        if name!='empty':prob[18:44,24:111]=0.9
        if name=='hole':prob[23:39,32:100]=0.1
        if name=='two-regions':prob[60:81,15:125]=0.8
        if name=='boundary':prob[:21,:25]=0.95
        if name=='tilted':
            mask=Image.new('L',(160,96));ImageDraw.Draw(mask).polygon([(12,15),(140,35),(130,70),(5,50)],fill=1)
            prob=np.array(mask,dtype=np.float32)*0.9
        maps.append((name,prob))
    retained=ROOT/'build/native-ocr-reuse-final/real-source-map/map.f32'
    retained_request=retained.with_name('request.json')
    if retained.is_file() and retained_request.is_file():
        shape=json.loads(retained_request.read_text(encoding='utf-8'))['probability_shape']
        maps.append(('retained-detector-map',np.fromfile(retained,dtype=np.float32).reshape(shape)))
    for name,prob in maps:
        case=output/('db-'+name);case.mkdir()
        prob.tofile(case/'prob.f32');(case/'image.rgb').write_bytes(bytes(320*180*3))
        request={'candidate':'moxzk-quad','width':320,'height':180,'rgb_file':'image.rgb','probability_file':'prob.f32','probability_shape':list(prob.shape)}
        (case/'request.json').write_text(json.dumps(request),encoding='utf-8')
        completed=subprocess.run([str(args.binary.resolve()),'unused.dll',str(case/'request.json'),str(case/'native')],capture_output=True,text=True,timeout=135)
        if completed.returncode: raise RuntimeError(completed.stderr)
        native=json.loads((case/'native/result.json').read_text(encoding='utf-8'))
        boxes,scores=post(prob[None,None],(180,320))
        native_boxes=np.array(native['moxzk_boxes'],dtype=np.int32).reshape(-1,4,2)
        exact_boxes=np.array_equal(boxes,native_boxes);exact_scores=np.array_equal(scores,native['moxzk_db_scores'])
        report['cases'].append({'case':name,'stage':'DB_same_probability_map','exact':bool(exact_boxes and exact_scores),
                                'quads_exact':bool(exact_boxes),'scores_exact':bool(exact_scores),
                                'python_boxes':boxes.tolist(),'native_boxes':native_boxes.tolist(),
                                'python_scores':list(scores),'native_scores':native['moxzk_db_scores']})
    if args.detector:
        import hashlib
        import onnxruntime as ort
        from PIL import ImageFont
        from modules.utils.download import ModelDownloader,ModelID
        from modules.ocr.ppocr.preprocessing import det_preprocess
        def forbidden(*args,**kwargs):raise RuntimeError('model download forbidden')
        ModelDownloader.ensure=forbidden;ModelDownloader.get=forbidden;ModelDownloader.file_path_map=forbidden
        spec=ModelDownloader.registry[ModelID.PPOCR_V5_DET_MOBILE]
        model=Path(spec.save_dir)/spec.files[0]
        digest=hashlib.sha256(model.read_bytes()).hexdigest()
        if digest!=spec.sha256[0]:raise ValueError('cached detector hash mismatch')
        image=Image.new('RGB',(320,180),'white');draw=ImageDraw.Draw(image)
        draw.text((10,25),'日本語 OCR',fill='black',font=ImageFont.truetype('C:/Windows/Fonts/msgothic.ttc',32))
        draw.text((12,90),'Native exact test',fill='black',font=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',24))
        rgb=np.array(image);case=output/'retained-detector';case.mkdir();rgb.tofile(case/'image.rgb')
        request={'candidate':'moxzk-quad','width':320,'height':180,'rgb_file':'image.rgb','model':str(model.resolve())}
        (case/'request.json').write_text(json.dumps(request),encoding='utf-8')
        dll=Path(ort.__file__).parent/'capi/onnxruntime.dll'
        completed=subprocess.run([str(args.binary.resolve()),str(dll),str(case/'request.json'),str(case/'native')],capture_output=True,text=True,timeout=135)
        if completed.returncode:raise RuntimeError(completed.stderr)
        native=json.loads((case/'native/result.json').read_text(encoding='utf-8'))
        expected_input=det_preprocess(rgb)
        native_input=np.fromfile(case/'native/det-input.f32',dtype=np.float32).reshape(1,3,*native['det_input_shape'])
        report['cases'].append({'case':'retained-detector','stage':'shared-exact-preprocessing','exact':bool(np.array_equal(expected_input,native_input))})
        # Compare against the application's detector session defaults, not probe thread settings.
        options=ort.SessionOptions();options.log_severity_level=3
        session=ort.InferenceSession(str(model),sess_options=options,providers=['CPUExecutionProvider'])
        expected_map=session.run(None,{session.get_inputs()[0].name:expected_input})[0]
        native_map=np.fromfile(case/'native/det-output.f32',dtype=np.float32).reshape(1,1,*native['probability_shape'])
        report['cases'].append({'case':'retained-detector','stage':'retained-model-probability','exact':bool(np.array_equal(expected_map,native_map))})
        expected_boxes,expected_scores=post(expected_map,(180,320))
        report['cases'].append({'case':'retained-detector','stage':'native-DB-result','exact':bool(np.array_equal(expected_boxes,np.array(native['moxzk_boxes']).reshape(-1,4,2)) and np.array_equal(expected_scores,native['moxzk_db_scores']))})
        report['detector']={'path':str(model),'sha256':digest}
    (output/'report.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    print(json.dumps(report,indent=2))
    assert all(item['exact'] for item in report['cases']), 'quad pixel parity failed; report retained'


if __name__ == '__main__':
    main()
