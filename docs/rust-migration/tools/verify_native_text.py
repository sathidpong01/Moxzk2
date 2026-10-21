"""Development-only Qt text reference; never called by the native application.

Produces numeric differences and side-by-side synthetic text PNGs. Differences
are evidence to investigate, not an assertion that renderer parity has passed.
"""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys

# Qt's offscreen plugin exposes no system font families on this Windows host.
# The Windows plugin still paints into QImage without showing any windows.
os.environ.setdefault("QT_QPA_PLATFORM", "windows" if sys.platform == "win32" else "offscreen")
sys.path.insert(0, str(Path(__file__).resolve().parents[3]))

import numpy as np
from PIL import Image
from PySide6.QtCore import Qt
from PySide6.QtGui import QColor, QFontDatabase, QImage, QPainter, QTextCursor, QTextCharFormat
from PySide6.QtWidgets import QApplication, QStyleOptionGraphicsItem

from app.ui.canvas.text_item import TextBlockItem


def bounds(rgb):
    points = np.argwhere(np.any(rgb[:, :, :3] != 255, axis=2))
    if not len(points):
        raise ValueError("empty text raster")
    low, high = points.min(axis=0), points.max(axis=0) + 1
    return [int(low[1]), int(low[0]), int(high[1]), int(high[0])]


def qt_reference(case):
    if case["family"].casefold() not in {family.casefold() for family in QFontDatabase.families()}:
        raise ValueError(f'requested Qt font family is not installed: {case["family"]}')
    # Qt point size maps through actual offscreen device DPI; Parley uses pixels.
    image = QImage(800, 400, QImage.Format_RGBA8888)
    image.fill(Qt.white)
    point_size = 32.0 * 72.0 / image.logicalDpiY()
    item = TextBlockItem(font_family=case["family"], font_size=point_size,
                         render_color=QColor(20, 40, 130), alignment=Qt.AlignLeft,
                         line_spacing=1.2, outline_color=None)
    item.document().setDocumentMargin(0)
    item.set_plain_text(case["text"])
    item.setTextWidth(540)
    start = case["text"].find("English")
    if start >= 0:
        cursor = QTextCursor(item.document())
        begin = len(case["text"][:start].encode("utf-16-le")) // 2
        cursor.setPosition(begin)
        cursor.setPosition(begin + 7, QTextCursor.KeepAnchor)
        fmt = QTextCharFormat()
        fmt.setFontWeight(700)
        fmt.setFontUnderline(True)
        fmt.setForeground(QColor(180, 25, 40))
        cursor.mergeCharFormat(fmt)
    vertical = case["case"] == "vertical-candidate"
    if vertical:
        item.set_vertical(True)
        item.layout.set_max_size(100, 352)
    block = item.document().begin()
    while block.isValid():
        block.layout().setCacheEnabled(True)
        block = block.next()
    painter = QPainter(image)
    painter.setRenderHint(QPainter.TextAntialiasing)
    painter.setRenderHint(QPainter.Antialiasing)
    painter.translate(550 if vertical else 70, 28 if vertical else 35)
    if case["case"] == "rotation":
        painter.rotate(25)
    item.paint(painter, QStyleOptionGraphicsItem())
    painter.end()
    pixels = np.frombuffer(image.bits(), np.uint8).reshape(400, 800, 4).copy()
    block = item.document().begin()
    lines = 0
    geometry = []
    resolved = []
    while block.isValid():
        lines += block.layout().lineCount()
        for index in range(block.layout().lineCount()):
            line = block.layout().lineAt(index)
            geometry.append({"start_utf16": block.position() + line.textStart(),
                             "length_utf16": line.textLength(), "width": line.naturalTextWidth(),
                             "ascent": line.ascent(), "descent": line.descent(),
                             "height": line.height(), "y": block.layout().position().y() + line.y()})
        for run in block.layout().glyphRuns(0, block.length() - 1):
            raw = run.rawFont()
            record = {"family": raw.familyName(), "style": raw.styleName(), "pixel_size": raw.pixelSize()}
            if record not in resolved:
                resolved.append(record)
        block = block.next()
    vertical_geometry = []
    if vertical:
        for node in item.layout._layout_state.nodes:
            for line in node.lines:
                style = line.char_style
                char = node.qt_block.text()[line.effective_char_idx]
                tight = style.tight_char_bounds
                char_bounds, _ = style.get_char_bounds(char)
                vertical_geometry.append({"char": char, "advance": line.calculated_height,
                                          "x": line.qt_line.x(), "y": line.qt_line.y(),
                                          "standard_tight": [tight.x(), tight.y(), tight.width(), tight.height()],
                                          "char_tight": [char_bounds.x(), char_bounds.y(), char_bounds.width(), char_bounds.height()],
                                          "descent": style.font_metrics.descent()})
    return pixels, {"qt_dpi": image.logicalDpiY(), "qt_horizontal_lines": None if vertical else lines,
                    "qt_line_geometry": geometry, "qt_resolved_fonts": resolved,
                    "qt_vertical_geometry": vertical_geometry}


def compare(native, reference):
    if native.shape != reference.shape:
        raise ValueError("native and reference raster dimensions differ")
    return {
        "native_bounds": bounds(native), "qt_bounds": bounds(reference),
        "mean_absolute_rgb_error": float(np.abs(native[:, :, :3].astype(float) - reference[:, :, :3]).mean()),
        "different_rgb_pixels": int(np.any(native[:, :, :3] != reference[:, :, :3], axis=2).sum()),
        "pixel_exact": bool(np.array_equal(native[:, :, :3], reference[:, :, :3])),
    }


def run(binary, output, family):
    if output.exists():
        raise ValueError("output directory already exists")
    subprocess.run([str(binary), str(output), family], check=True)
    app = QApplication.instance() or QApplication([])
    reports = []
    for case in json.loads((output / "result.json").read_text("utf-8")):
        native = np.array(Image.open(output / f'{case["case"]}.png').convert("RGBA"))
        reference, qt_metrics = qt_reference(case)
        Image.fromarray(reference).save(output / f'{case["case"]}-qt.png')
        Image.fromarray(np.concatenate([native, reference], axis=1)).save(output / f'{case["case"]}-comparison.png')
        reports.append({"case": case["case"], "family": family,
                        "native_horizontal_lines": None if case["case"] == "vertical-candidate" else case["lines"],
                        "native_resolved_families": case["resolved_families"],
                        "native_line_geometry": case.get("line_geometry", []),
                        "native_vertical_geometry": case.get("vertical_geometry", []),
                        **qt_metrics, **compare(native, reference)})
    result = {"verification": "offline synthetic shaping/raster comparison only; not interactive IME or G1 acceptance", "cases": reports}
    (output / "comparison.json").write_text(json.dumps(result, indent=2), "utf-8")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--family", required=True)
    args = parser.parse_args()
    print(json.dumps(run(args.binary.resolve(), args.output.resolve(), args.family), indent=2))
