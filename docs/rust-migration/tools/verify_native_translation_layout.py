"""Exact original fixed-size wrap/setter/compositor oracle, development only."""
import argparse
import copy
import ctypes
import json
import os
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_format import native_compositor
import numpy as np
from PIL import Image
from PySide6.QtCore import Qt
from PySide6.QtGui import QColor
from PySide6.QtWidgets import QApplication
from pythainlp.tokenize import word_tokenize
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text_item import TextBlockItem, OutlineInfo, OutlineType
from modules.rendering.render import pyside_word_wrap


def cases():
    regression=None
    texts = [('en', 'Ordinary words with a very-long-hyphenated-word and <tag>& 😀 literal.'),
             ('en', 'unbreakablylongword\n next  paragraph'),
             ('th', 'พรุ่งนี้เราจะไปด้วยกันนะ อย่าลืมรอฉันด้วย 😀 English123'),
             ('th', 'น้ำ เกื้อ เดี๋ยว  คำแปล\r\nเกีย พิสูจน์ได้ค่ะ\n\n'),
             ('ja', '日本語（縦書き）ABC。甲 乙😀丙'),
             ('zh', '中文 空格 English 😀\n下一行')]
    for index, (language, text) in enumerate(texts):
        for vertical in [False, True]:
            for width in [135, 235]:
                state = dict(object_id='layout-fixture',text='<p style="font-size:14pt;color:#ff442233">Old น้ำ English 😀 words<br>second line</p>',
                             font_family='Tahoma',font_size=18.5+index,bold=index%2==0,italic=index%3==0,underline=index%4==0,
                             text_color='#ff123456',outline_color='#ffdddddd',outline_width=1.5,
                             position=[25,30],width=width,height=175,alignment=[1,4,2][index%3],direction=index%3,
                             line_spacing=1.25,vertical=vertical,rotation=0,transform_origin=[8,9],selection_outlines=[],z_value=1)
                yield f'{language}-{index}-{vertical}-{width}', language, text, state
                if index==0 and vertical and width==135:
                    regression=dict(state)
    assert regression is not None
    yield 'fractional-space-regression','en','with a',regression


def run(bridge, output):
    output = output.resolve()
    assert output.is_relative_to((ROOT/'build').resolve()) and not output.exists()
    output.mkdir(parents=True)
    app = QApplication.instance() or QApplication([])
    directory = os.add_dll_directory(str(bridge.resolve().parent))
    library = ctypes.CDLL(str(bridge.resolve()))
    prepare = library.moxzk_qt_prepare_translation
    prepare.argtypes = [ctypes.c_void_p,ctypes.c_size_t,ctypes.c_void_p,ctypes.c_size_t,ctypes.POINTER(ctypes.c_size_t)]
    prepare.restype = ctypes.c_int
    compose, compose_lifetime = native_compositor(bridge)
    results = []
    for name, language, text, state in cases():
        background = np.full((600,600,3),255,dtype=np.uint8)
        renderer = ImageSaveRenderer(background)
        renderer.add_state_to_image({'text_items_state':[state]})
        item = next(item for item in renderer.scene.items() if isinstance(item,TextBlockItem))
        bounds = item.boundingRect()
        roi = [bounds.width(),bounds.height()]
        wrapped, size, width, height = pyside_word_wrap(text,item.font_family,*roi,float(item.line_spacing),float(item.outline_width),item.bold,item.italic,item.underline,item.alignment,item.direction,item.font_size,item.font_size,item.vertical,language in ('ja','zh','th'),language,True)
        origin = item.transformOriginPoint()
        item.set_plain_text(wrapped)
        item.setTextWidth(roi[0])
        item.setTransformOriginPoint(origin)
        expected_outlines = [dict(start=o.start,end=o.end,color=o.color.name(QColor.HexArgb),width=o.width,type=o.type.value) for o in item.selection_outlines]
        expected = dict(state,text=item.toHtml(),selection_outlines=expected_outlines)
        request_state = dict(state,width=roi[0],height=roi[1])
        normalized = text.replace('\r\n','\n').replace('\r','\n')
        tokens = [word_tokenize(paragraph,engine='newmm',keep_whitespace=True) for paragraph in normalized.split('\n')] if language=='th' else None
        request = dict(item=request_state,translation=text,language=language,thai_tokens=tokens)
        payload = json.dumps(request,ensure_ascii=False).encode()
        buffer = ctypes.create_string_buffer(16*1024*1024)
        length = ctypes.c_size_t()
        status = prepare(payload,len(payload),buffer,len(buffer),ctypes.byref(length))
        proof = {'name':name,'request':request,'status':status,'expected_wrapped':wrapped,'expected_html':item.toHtml(),'expected_metrics':[width,height],'expected_outlines':expected_outlines}
        if status:
            proof['error']=buffer.raw[:length.value].decode(errors='replace')
            (output/f'{name}.json').write_text(json.dumps(proof,ensure_ascii=False,indent=2),encoding='utf-8')
            raise AssertionError(proof['error'])
        actual = json.loads(buffer.raw[:length.value])
        proof['actual']=actual
        (output/f'{name}.json').write_text(json.dumps(proof,ensure_ascii=False,indent=2),encoding='utf-8')
        assert actual['wrapped_plain']==wrapped,(name,'wrapped')
        assert [actual['translation_metrics']['width'],actual['translation_metrics']['height']]==[width,height],(name,'metrics')
        assert actual['text']==item.toHtml(),(name,'HTML')
        assert actual['selection_outlines']==expected_outlines,(name,'outlines')
        assert actual['layout_overflow']==(width+2*item.outline_width>roi[0] or height+2*item.outline_width>roi[1]),(name,'overflow')
        candidate=copy.deepcopy(state)
        candidate.update(text=actual['text'],selection_outlines=actual['selection_outlines'])
        assert item.textWidth()==state['width'],(name,'retained width differs; native document must apply geometry too',item.textWidth(),state['width'])
        actual_pixels = compose(candidate,background)
        expected_pixels=renderer.render_to_image()
        if not np.array_equal(actual_pixels,expected_pixels):
            reopened=ImageSaveRenderer(background)
            reopened_state=dict(expected,selection_outlines=[OutlineInfo(o['start'],o['end'],QColor(o['color']),o['width'],OutlineType(o['type'])) for o in expected_outlines])
            reopened.add_state_to_image({'text_items_state':[reopened_state]})
            reopened_pixels=reopened.render_to_image()
            proof['different_channels']={'live_native':int(np.count_nonzero(actual_pixels!=expected_pixels)), 'reopened_native':int(np.count_nonzero(actual_pixels!=reopened_pixels)), 'live_reopened':int(np.count_nonzero(expected_pixels!=reopened_pixels))}
            proof['source_bounds']=[item.boundingRect().x(),item.boundingRect().y(),item.boundingRect().width(),item.boundingRect().height()]
            proof['source_text_width']=item.textWidth()
            proof['source_layout_limits']=[item.layout.max_width,item.layout.max_height] if item.layout else None
            (output/f'{name}.json').write_text(json.dumps(proof,ensure_ascii=False,indent=2),encoding='utf-8')
            Image.fromarray(expected_pixels).save(output/f'{name}-source.png')
            Image.fromarray(actual_pixels).save(output/f'{name}-native.png')
            Image.fromarray(reopened_pixels).save(output/f'{name}-reopened.png')
        assert np.array_equal(actual_pixels,expected_pixels),(name,'pixels',int(np.count_nonzero(actual_pixels!=expected_pixels)))
        results.append({'name':name,'exact_wrap':True,'exact_metrics':True,'exact_HTML':True,'exact_outlines':True,'exact_pixels':True})
    (output/'result.json').write_text(json.dumps({'cases':results},indent=2),encoding='utf-8')
    print(json.dumps({'passed':len(results),'output':str(output)}))
    return app,directory,library,compose_lifetime


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--bridge',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args()
    run(args.bridge,args.output)
