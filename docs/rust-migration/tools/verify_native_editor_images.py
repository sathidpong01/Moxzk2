"""Independent synthetic Ollama image GUI oracle; never contacts a real provider.

Prepare from an existing synthetic clean fixture, then run --self-test-images.
All writes are confined to ignored build/. Source and seed remain hash checked.
"""
import argparse
import base64
import hashlib
import io
import json
from pathlib import Path
import sqlite3

import msgpack
import numpy as np
from PIL import Image, JpegImagePlugin

from verify_native_document import digest, unpack
from verify_native_editor_clean import build_directory, qt_app
from verify_native_editor_content import fixture_state
from verify_native_editor_translation import prepare as prepare_translation, run_native, verify


def prepare(source, output):
    metadata = prepare_translation(source, output)
    destination = Path(metadata['source'])
    _, _, key, row = fixture_state(destination)
    with sqlite3.connect(destination) as db:
        manifest = unpack(db.execute('SELECT manifest_blob FROM project_manifest').fetchone()[0])
        reference = manifest['unique_images'][str(row['image_file_ref'])]
        original_hash = reference['hash'] if isinstance(reference, dict) else reference
        raw = db.execute('SELECT data FROM blobs WHERE hash=?', (original_hash,)).fetchone()[0]
        width, height = Image.open(io.BytesIO(raw)).size
        y, x = np.indices((height, width))
        history = np.stack(((x*7+y*3)%256, (x*2+y*11)%256, (x*13+y*5)%256), axis=-1).astype(np.uint8)
        refs = []
        next_id = max(map(int, manifest['unique_images']), default=-1) + 1
        for name, image in [(str(next_id), Image.fromarray(history)),
                            (str(next_id+1), Image.new('RGB', (width, height), (255, 0, 255)))]:
            buffer = io.BytesIO(); image.save(buffer, format='PNG'); data = buffer.getvalue()
            blob_hash = hashlib.sha256(data).hexdigest()
            db.execute("INSERT OR IGNORE INTO blobs VALUES(?, 'image', '.png', ?, ?)", (blob_hash, len(data), data))
            assert name not in manifest['unique_images']
            manifest['unique_images'][name] = {'hash': blob_hash}
            refs.append(name)
        row['image_history_refs'] = [row['image_file_ref'], refs[0]]
        row['image_data_ref'] = refs[1]
        manifest.setdefault('current_history_index', {})[key] = 1
        # Visible repair would contaminate both the page and lettering crop if included.
        row['image_state']['brush_strokes'] = [{
            'kind': 'repair', 'pen': '#ff00ff', 'width': 19.0,
            'path': {'type': 'qpainterpath', 'data': 'M 35.0 60.0 L 180.0 60.0'}}]
        db.execute('UPDATE page_state SET row_blob=? WHERE page_path=?', (msgpack.packb(row, use_bin_type=True), key))
        db.execute('UPDATE project_manifest SET manifest_blob=?', (msgpack.packb(manifest, use_bin_type=True),))
    metadata.update(source_sha256=digest(destination), images_fixture=True,
                    distinct_original_history_current=True, seeded_repair_strokes=1)
    (output/'fixture.json').write_text(json.dumps(metadata, indent=2)+'\n', encoding='utf-8')
    assert digest(source) == metadata['seed_source_sha256']
    return metadata


class ImageOracle:
    def __init__(self, source):
        self.application = qt_app()
        from app.projects.parsers import ProjectDecoder
        from app.ui.canvas.save_renderer import ImageSaveRenderer
        _, before, key, row = fixture_state(source)
        manifest = unpack(before['project_manifest'][0][1])
        self.source = source
        self.checks = []
        with sqlite3.connect(source.resolve().as_uri()+'?mode=ro', uri=True) as db:
            def read(reference):
                meta = manifest['unique_images'][str(reference)]
                blob_hash = meta['hash'] if isinstance(meta, dict) else meta
                return np.array(Image.open(io.BytesIO(db.execute('SELECT data FROM blobs WHERE hash=?', (blob_hash,)).fetchone()[0])).convert('RGB'))
            selected = manifest.get('current_history_index', {}).get(key, 0)
            reference = row['image_history_refs'][selected]
            baseline = read(reference)
            assert not np.array_equal(baseline, read(row['image_file_ref']))
            assert not np.array_equal(baseline, read(row['image_data_ref']))
            renderer = ImageSaveRenderer(baseline)
            patches = []
            for patch in row['patches']:
                raw = db.execute('SELECT data FROM blobs WHERE hash=?', (patch['png_hash'],)).fetchone()[0]
                patches.append({'bbox': patch['bbox'], 'image': np.array(Image.open(io.BytesIO(raw)).convert('RGB'))})
            renderer.apply_patches(patches)
            self.page = renderer.render_to_image()
        # This independently uses the retained source compositor with no text or repair state.
        assert not np.array_equal(self.page, baseline), 'fixture patch must affect context pixels'
        height, width = self.page.shape[:2]
        self.boxes = {}
        self.crops = []
        for index, block in enumerate(row['image_state']['blk_list']):
            block = block['data']; key = f'block-{index}'
            xyxy = block.get('xyxy')
            if isinstance(xyxy, dict):
                xyxy = ProjectDecoder().decode(xyxy)
            if xyxy is None or len(xyxy) != 4 or not np.isfinite(xyxy).all():
                continue
            left, top, right, bottom = map(round, xyxy)
            clipped = [max(0, left), max(0, top), min(width, right), min(height, bottom)]
            if clipped[0] < clipped[2] and clipped[1] < clipped[3]:
                self.boxes[key] = clipped
            left, top, right, bottom = max(0, left-4), max(0, top-4), min(width, right+4), min(height, bottom+4)
            if str(block.get('text') or '').strip() and left < right and top < bottom:
                crop = Image.fromarray(self.page[top:bottom, left:right])
                scale = min(300/crop.width, 224/crop.height, 3)
                crop = crop.resize((max(1, round(crop.width*scale)), max(1, round(crop.height*scale))), Image.Resampling.LANCZOS)
                self.crops.append((key, np.array(crop)))
        assert len(self.crops) == 4 and len(self.boxes) == 4
        self.columns = min(3, len(self.crops))
        self.sheet = np.full((((len(self.crops)+self.columns-1)//self.columns)*264, self.columns*320, 3), 255, np.uint8)
        self.labels = []
        for index, (key, crop) in enumerate(self.crops):
            x, y = index % self.columns*320+8, index//self.columns*264
            self.sheet[y+30:y+30+crop.shape[0], x:x+crop.shape[1]] = crop
            self.labels.append((key, x, y+4))
        self._paint_labels()
        buffer = io.BytesIO(); Image.fromarray(self.page).save(buffer, format='JPEG')
        self.jpeg = Image.open(io.BytesIO(buffer.getvalue()))
        self.jpeg_pixels = np.array(self.jpeg.convert('RGB'))

    def _paint_labels(self):
        from PySide6.QtCore import QRect, Qt
        from PySide6.QtGui import QFont, QImage, QPainter
        height, width = self.sheet.shape[:2]
        rgba = np.concatenate((self.sheet, np.full((height, width, 1), 255, np.uint8)), axis=2)
        image = QImage(rgba.data, width, height, rgba.strides[0], QImage.Format_RGBA8888).copy()
        painter = QPainter(image)
        font = QFont('Tahoma'); font.setPixelSize(18)
        painter.setFont(font); painter.setPen(Qt.black); painter.setRenderHint(QPainter.TextAntialiasing, True)
        for key, x, y in self.labels:
            painter.drawText(QRect(x, y, 300, 24), Qt.AlignLeft | Qt.AlignTop | Qt.TextSingleLine, key)
        painter.end()
        self.sheet = np.asarray(image.bits()).reshape(height, image.bytesPerLine())[:, :width*4].reshape(height, width, 4)[:, :, :3].copy()

    def inspect(self, body):
        assert body['stream'] is False
        user = body['messages'][-1]
        text = user['content']; assert isinstance(text, str)
        assert len(user['images']) == 2, 'full page and complete pre-batch detail sheet required'
        raw = [base64.b64decode(value, validate=True) for value in user['images']]
        assert raw[0].startswith(b'\xff\xd8\xff') and raw[1].startswith(b'\x89PNG\r\n\x1a\n')
        page = Image.open(io.BytesIO(raw[0])); detail = Image.open(io.BytesIO(raw[1]))
        assert page.format == 'JPEG' and detail.format == 'PNG'
        assert np.array_equal(np.array(page.convert('RGB')), self.jpeg_pixels), 'page differs from selected history + patches or JPEG75 policy'
        assert page.quantization == self.jpeg.quantization and JpegImagePlugin.get_sampling(page) == 2
        actual = np.array(detail.convert('RGB'))
        assert actual.shape == self.sheet.shape
        for index, (key, crop) in enumerate(self.crops):
            x, y = index % self.columns*320+8, index//self.columns*264+30
            assert np.array_equal(actual[y:y+crop.shape[0], x:x+crop.shape[1]], crop), f'Pillow Lanczos crop differs: {key}'
        assert np.array_equal(actual, self.sheet), 'label identity/geometry or white tile background differs'
        layout_line = next(line for line in text.splitlines() if line.startswith('{') and 'block-0' in line and 'block_id' not in line)
        assert json.loads(layout_line) == self.boxes
        height, width = self.page.shape[:2]
        assert f'Image width={width}, height={height}.' in text
        self.checks.append({'model': body['model'], 'full_page_JPEG75_exact': True,
                            'all_four_stable_ids_and_geometry': True, 'detail_Pillow_Lanczos_exact': True,
                            'Tahoma_18px_labels_and_white_padding_exact': True})
        return text


def run(binary, source, output):
    metadata = json.loads((source.parent/'fixture.json').read_text(encoding='utf-8'))
    assert metadata['images_fixture'] and metadata['distinct_original_history_current']
    oracle = ImageOracle(source)
    result = run_native(binary, source, output, flag='--self-test-images', image_oracle=oracle)
    report = verify(source, result)
    assert len(oracle.checks) >= 2 and any(check['model'] == 'fixture-fail' for check in oracle.checks)
    report.update(image_context=True, image_requests=oracle.checks,
                  selected_history_plus_patches_no_brush_or_text=True,
                  label_font='Tahoma 18px; intentionally differs from Pillow bundled default font')
    (output/'independent-images.json').write_text(json.dumps(report, indent=2)+'\n', encoding='utf-8')
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--prepare', action='store_true')
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--binary', type=Path)
    args = parser.parse_args()
    print(json.dumps(prepare(args.source, args.output) if args.prepare else run(args.binary, args.source, args.output), indent=2))
