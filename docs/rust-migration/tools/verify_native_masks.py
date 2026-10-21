"""Independent contour oracle; frozen synthetic masks plus exhaustive 3x3 masks."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from imkit.analysis import find_contours
from modules.utils.inpainting import boxes_from_mask


def masks(exhaustive_3x3=False):
    directory = ROOT / 'docs/rust-migration/fixtures/contour-masks'
    manifest = json.loads((directory / 'manifest.json').read_text(encoding='utf-8'))
    result = {}
    for entry in manifest['cases']:
        path = directory / (entry['case'] + '.png')
        assert hashlib.sha256(path.read_bytes()).hexdigest() == entry['png_sha256']
        with Image.open(path) as image:
            result[entry['case']] = np.array(image.convert('L'))
    if exhaustive_3x3:
        for bits in range(512):
            result[f'binary-3x3-{bits}'] = np.array([(bits >> i & 1)*255 for i in range(9)], dtype=np.uint8).reshape(3, 3)
    return result


def run(binary, output, exhaustive=False, points=False, raw=False):
    output.mkdir(parents=True, exist_ok=False)
    results = []
    for name, mask in masks(exhaustive).items():
        path = output / (name + '.png')
        Image.fromarray(mask).save(path)
        expected = ([c.reshape(-1, 2).tolist() for c in find_contours(mask, threshold=127)[0]]
                    if points else [b.tolist() for b in boxes_from_mask(mask)])
        command = [str(binary.resolve()), str(path.resolve())]
        if points:
            command.append('--points')
        elif raw:
            command.append('--raw')
        completed = subprocess.run(command, capture_output=True, text=True, timeout=60)
        (output / (name+'-stderr.txt')).write_text(completed.stderr, encoding='utf-8')
        actual = json.loads(completed.stdout) if completed.returncode == 0 else None
        results.append(dict(case=name, mask_sha256=hashlib.sha256(mask.tobytes()).hexdigest(),
                            expected=expected, actual=actual, exit_code=completed.returncode,
                            passed=completed.returncode == 0 and actual == expected))
    report = dict(scope='imageproc contours versus current imkit; no inference',
                  comparison='points' if points else 'bounds',
                  binary_sha256=hashlib.sha256(binary.read_bytes()).hexdigest(), cases=results)
    (output / 'report.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    failed = [r['case'] for r in results if not r['passed']]
    assert not failed, failed
    print(json.dumps(dict(passed=len(results), comparison=report['comparison'])))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--binary', type=Path, required=True)
    parser.add_argument('--output-directory', type=Path, required=True)
    parser.add_argument('--exhaustive-3x3', action='store_true')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--points', action='store_true')
    mode.add_argument('--raw', action='store_true')
    args = parser.parse_args()
    run(args.binary, args.output_directory, args.exhaustive_3x3, args.points, args.raw)
