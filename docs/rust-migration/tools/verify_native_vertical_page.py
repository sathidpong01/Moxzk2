"""Development-only independent saved vertical page oracle. No owner data writes."""
import argparse
import json
import subprocess
from pathlib import Path
import sys
import numpy as np
from PIL import Image
from PySide6.QtWidgets import QApplication
ROOT=Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT))
from verify_native_page_text import ImageSaveRenderer, OutlineInfo, OutlineType, QColor

def fixtures():
    base=dict(vertical=True,text='木啊中文測試「Hello」！？。น้ำไทย',font_family='Tahoma',font_size=20,
              text_color='#123456',position=[25,19],width=170,height=220,alignment=4,line_spacing=1.2,selection_outlines=[])
    for name,text in [('cjk','木啊中文測試「括号」！？。'),('thai','น้ำไทยทดสอบ\nใหม่'),('latin','Hello, (world)! 123'),('empty',''),('paragraphs','木啊\n\n中文\n'),('spaces','  木 啊  中文 '),('fallback','木น้ำ😀A')]:
        yield name,dict(base,text=text)
    html='<p style="font-family:Tahoma;font-size:20pt;color:#147823">木<span style="font-size:31pt;font-weight:700;color:#921833;text-decoration:underline">น้ำA</span>啊</p><p style="font-family:Arial;font-size:13pt;font-style:italic">中文！？</p>'
    yield 'rich',dict(base,text=html)
    yield 'outline',dict(base,text=html,selection_outlines=[dict(start=1,end=5,color='#ffee99',width=2.5,type='selection')])
    yield 'wrap',dict(base,height=67,text='木啊中文測試木啊中文測試',line_spacing=1.7)
    yield 'rotation',dict(base,text=html,rotation=27,scale=1.17,transform_origin=[67,103])
    yield 'clip',dict(base,text=html,position=[-22,265],rotation=-19)
    yield 'rtl',dict(base,text='English العربية น้ำ「木」',direction=1)
    yield 'no-size',dict(base,width=None,height=None,text='木啊中文')
    yield 'zero-height',dict(base,height=0,text='木啊中文')
    for index,text in enumerate(['木น้ำ😀A','😀AB木','𠀀A木','A😀B']):
        yield f'unicode-tail-{index}',dict(base,text=text)

def run(binary,output):
    output.mkdir(parents=True,exist_ok=False)
    app=QApplication.instance() or QApplication([])
    y,x=np.indices((330,330))
    background=np.stack((210+x%37,210+y%41,230+(x+y)%23),axis=-1).astype(np.uint8)
    Image.fromarray(background).save(output/'background.png')
    results=[]
    for name,item in fixtures():
        state={'text_items_state':[item]}
        path=output/f'{name}.json';path.write_text(json.dumps(state,ensure_ascii=False),encoding='utf-8')
        ref=json.loads(json.dumps(state))
        ref['text_items_state'][0]['selection_outlines']=[OutlineInfo(o['start'],o['end'],QColor(o['color']),o['width'],OutlineType(o['type'])) for o in item['selection_outlines']]
        renderer=ImageSaveRenderer(background);renderer.add_state_to_image(ref)
        expected=renderer.render_to_image()
        native=output/f'{name}-native'
        process=subprocess.run([str(binary.resolve()),'--page',str(path.resolve()),str((output/'background.png').resolve()),str(native.resolve())],capture_output=True,text=True,encoding='utf-8',timeout=90)
        if process.returncode:
            results.append(dict(case=name,error=process.stderr,pixel_exact=False));continue
        actual=np.array(Image.open(native/'page.png').convert('RGB'))
        count=int(np.any(expected!=actual,axis=2).sum())
        Image.fromarray(expected).save(output/f'{name}-qt.png')
        Image.fromarray(np.concatenate((expected,actual),axis=1)).save(output/f'{name}-side.png')
        qtitems=[i for i in renderer.scene.items() if hasattr(i,'document')]
        qt_bounds=[list(i.boundingRect().getRect()) for i in qtitems]
        metadata=json.loads((native/'result.json').read_text(encoding='utf-8'))
        bounds_equal=qt_bounds==[item['bounds'] for item in metadata['items']]
        coverage=all(item['layout_utf16_units']==item['text_utf16_units'] for item in metadata['items'])
        results.append(dict(case=name,pixel_exact=count==0,different_rgb_pixels=count,bounds_exact=bounds_equal,all_text_units_laid_out=coverage,qt_bounds=qt_bounds,native_metadata=metadata))
    (output/'comparison.json').write_text(json.dumps(results,indent=2),encoding='utf-8')
    print(json.dumps(results,indent=2))
    assert all(r['pixel_exact'] and r.get('bounds_exact',False) and r.get('all_text_units_laid_out',False) for r in results),'strict vertical page parity failed'
    assert app is not None

if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--binary',type=Path,required=True);parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args();run(args.binary,args.output)
