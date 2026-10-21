"""Development-only exact rich setter oracle; never writes owner projects."""
import argparse
import json
import subprocess
import sys
import ctypes
import os
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
import numpy as np
from PIL import Image
from PySide6.QtCore import Qt
from PySide6.QtGui import QColor, QTextCursor
from PySide6.QtWidgets import QApplication
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text_item import TextBlockItem


def fixtures():
    base = dict(text='<p style="font-family:Tahoma;font-size:19pt;color:#278849;line-height:135%">น้ำ <span style="font-weight:700;color:#a02349;text-decoration:underline">English</span> 😀</p><p style="font-family:Tahoma;font-size:13pt;text-align:right">next ภาษาไทย</p>',
                object_id='formatter-stable-id', font_family='Tahoma', font_size=21,
                bold=False, italic=False, underline=False, text_color='#ff123456',
                position=[17, 23], width=230, alignment=4, line_spacing=1.35,
                direction=0, selection_outlines=[], emotion='normal', font_manual=True)
    for selected in (None, [4, 11], [12, 14], [0, 27]):
        for kind, value in [('size', 25.5), ('bold', False), ('italic', True), ('underline', False),
                            ('color', '#cc445566'), ('alignment', 2), ('line_spacing', 1.7), ('direction', 1)]:
            yield f'{kind}-{selected}', base, [dict(kind=kind, value=value)], selected
        yield f'font-{selected}', base, [dict(kind='font', family='Tahoma', size=22)], selected
    yield 'ordered-clear-selection', base, [dict(kind='bold', value=True), dict(kind='italic', value=True)], [4,11]
    yield 'plain-thai', dict(base, text='น้ำ English 😀\nภาษาไทย'), [dict(kind='size', value=24)], None
    yield 'unknown-integer-metadata',dict(base,future_counter=18446744073709551615,future_data={'signed':-9223372036854775807}),[dict(kind='italic',value=True)],None
    vertical=dict(base,vertical=True,height=220,text='木น้ำ😀A\n日本語')
    for selection in (None,[0,2]):
        for kind,value in [('size',25.5),('bold',True),('italic',True),('underline',True),
                           ('color','#cc445566'),('alignment',2),('line_spacing',1.7),('direction',1)]:
            yield f'vertical-{kind}-{selection}',vertical,[dict(kind=kind,value=value)],selection
        yield f'vertical-font-{selection}',vertical,[dict(kind='font',family='Tahoma',size=22)],selection


def reference(item_state, changes, selection, background):
    renderer = ImageSaveRenderer(background)
    renderer.add_state_to_image({'text_items_state': [item_state]})
    item = next(i for i in renderer.scene.items() if isinstance(i, TextBlockItem))
    if selection:
        cursor = item.textCursor()
        cursor.setPosition(selection[0])
        cursor.setPosition(selection[1], QTextCursor.KeepAnchor)
        item.setTextCursor(cursor)
    for change in changes:
        kind = change['kind']
        if kind == 'font': item.set_font(change['family'], change['size'])
        elif kind == 'size': item.set_font_size(change['value'])
        elif kind == 'color': item.set_color(QColor(change['value']))
        elif kind == 'alignment': item.set_alignment(Qt.AlignmentFlag(change['value']))
        elif kind == 'direction': item.set_direction(Qt.LayoutDirection(change['value']))
        else: getattr(item, f'set_{kind}')(change['value'])
    metadata = dict(item_state, text=item.toHtml())
    for key in ['font_family', 'font_size', 'bold', 'italic', 'underline', 'line_spacing']:
        metadata[key] = getattr(item, key)
    metadata['text_color'] = item.text_color.name(QColor.HexArgb)
    metadata['alignment'] = item.alignment.value
    metadata['direction'] = item.direction.value
    return metadata, renderer.render_to_image()


def native_compositor(bridge):
    # Development oracle only: both renderers share the same Qt glyph cache/history.
    # The shipping executable continues to use Rust and the native Qt ABI alone.
    directory = os.add_dll_directory(str(bridge.resolve().parent))
    library = ctypes.CDLL(str(bridge.resolve()))
    compose = library.moxzk_qt_compose
    compose.argtypes = [ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t,
                        ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t,
                        ctypes.POINTER(ctypes.c_size_t)]
    compose.restype = ctypes.c_int

    def render(state, background):
        height, width, _ = background.shape
        payload = json.dumps(dict(width=width, height=height, text_items_state=[state]), ensure_ascii=False).encode()
        rgba = np.dstack([background, np.full((height, width), 255, dtype=np.uint8)]).tobytes()
        request = ctypes.create_string_buffer(payload)
        artwork = ctypes.create_string_buffer(rgba)
        pixels = ctypes.create_string_buffer(len(rgba))
        metadata = ctypes.create_string_buffer(1024 * 1024)
        length = ctypes.c_size_t()
        status = compose(request, len(payload), artwork, len(rgba), pixels, len(rgba), metadata, len(metadata), ctypes.byref(length))
        assert length.value <= len(metadata)
        assert status == 0, (status, metadata.raw[:length.value])
        return np.frombuffer(pixels.raw, dtype=np.uint8).reshape(height, width, 4)[:, :, :3].copy()

    return render, (directory, library)


def run(binary, output, bridge=None):
    output.mkdir(parents=True, exist_ok=False)
    app = QApplication.instance() or QApplication([])
    compose, lifetime = native_compositor(bridge or binary.parent / 'libmoxzk_qt_text.dll')
    background = np.full((250, 360, 3), 255, dtype=np.uint8)
    Image.fromarray(background).save(output / 'background.png')
    results = []
    for ordinal, (name, item, changes, selection) in enumerate(fixtures()):
        case = output / str(ordinal)
        case.mkdir()
        request = dict(item=item, changes=changes, selection_utf16=selection)
        (case / 'request.json').write_text(json.dumps(request, ensure_ascii=False), encoding='utf-8')
        expected, expected_pixels = reference(item, changes, selection, background)
        subprocess.run([str(binary.resolve()), '--format', str((case/'request.json').resolve()), str((case/'result.json').resolve())], check=True)
        actual = json.loads((case/'result.json').read_text(encoding='utf-8'))
        # Exact canonical HTML catches per-span format loss independently of pixels.
        equal = actual == expected
        (case/'expected.json').write_text(json.dumps(expected, ensure_ascii=False, indent=2), encoding='utf-8')
        (case/'page.json').write_text(json.dumps({'text_items_state':[actual]}, ensure_ascii=False), encoding='utf-8')
        subprocess.run([str(binary.resolve()), '--page', str((case/'page.json').resolve()), str((output/'background.png').resolve()), str((case/'native').resolve())], check=True)
        cold_native = np.array(Image.open(case/'native/page.png').convert('RGB'))
        count = int(np.any(cold_native != expected_pixels, axis=2).sum())
        # Simulate save/reopen from returned canonical HTML and metadata.
        _, reopened_pixels = reference(actual, [], None, background)
        cold_reopened = int(np.any(cold_native != reopened_pixels, axis=2).sum())
        native = compose(actual, background)
        reopened = int(np.any(native != reopened_pixels, axis=2).sum())
        Image.fromarray(native).save(case/'same-application-native.png')
        Image.fromarray(reopened_pixels).save(case/'reopened-python.png')
        Image.fromarray(np.concatenate([reopened_pixels, native], axis=1)).save(case/'side.png')
        results.append(dict(case=name, exact_html_and_metadata=equal,
                            persisted_same_application_different_rgb_pixels=reopened,
                            cold_process_vs_live_different_rgb_pixels=count,
                            cold_process_vs_reopened_different_rgb_pixels=cold_reopened,
                            live_vs_persisted_different_rgb_pixels=int(np.any(expected_pixels != reopened_pixels, axis=2).sum())))
    invalid = [dict(kind='size',value=22), dict(kind='color',value='not a color')]
    (output/'invalid.json').write_text(json.dumps(dict(item=item,changes=invalid)),encoding='utf-8')
    rejected = subprocess.run([str(binary.resolve()),'--format',str((output/'invalid.json').resolve()),str((output/'must-not-exist.json').resolve())],capture_output=True)
    assert rejected.returncode != 0 and not (output/'must-not-exist.json').exists()
    (output/'comparison.json').write_text(json.dumps(results,indent=2),encoding='utf-8')
    print(json.dumps(results,indent=2))
    assert all(r['exact_html_and_metadata']
               and r['persisted_same_application_different_rgb_pixels']==0
               and r['cold_process_vs_reopened_different_rgb_pixels']==0 for r in results)
    assert app is not None and lifetime


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--binary',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--bridge',type=Path)
    args = parser.parse_args()
    run(args.binary,args.output,args.bridge)
