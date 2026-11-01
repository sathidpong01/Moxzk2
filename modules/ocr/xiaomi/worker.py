"""Standalone worker: only the optional interpreter imports Torch/Transformers."""
import ctypes
import json
import os
import sys
from pathlib import Path


def write_response(path, payload):
    temporary = path.with_suffix('.tmp')
    temporary.write_text(json.dumps(payload, ensure_ascii=False), encoding='utf-8')
    temporary.replace(path)


class Recognizer:
    def __init__(self, model_dir):
        if os.name == 'nt':
            # Do not inherit the frozen parent's DLL search directory.
            ctypes.windll.kernel32.SetDllDirectoryW(None)
        os.environ['HF_HUB_OFFLINE'] = '1'
        os.environ['TRANSFORMERS_OFFLINE'] = '1'
        import torch
        from transformers import AutoModelForImageTextToText, AutoProcessor

        if not torch.cuda.is_available() or not torch.cuda.is_bf16_supported():
            raise RuntimeError('Xiaomi-OCR-0 requires an NVIDIA GPU with BF16 support and a compatible driver.')
        torch.set_num_threads(4)
        self.torch = torch
        self.processor = AutoProcessor.from_pretrained(model_dir, local_files_only=True)
        self.model = AutoModelForImageTextToText.from_pretrained(
            model_dir, local_files_only=True, dtype=torch.bfloat16, attn_implementation='sdpa',
        ).to('cuda').eval()

    def recognize(self, image, boxes):
        from PIL import Image

        texts = []
        for box in boxes:
            if len(box) != 4 or not all(isinstance(value, int) for value in box):
                raise ValueError('Invalid OCR region.')
            x1, y1, x2, y2 = box
            x1, y1 = max(0, x1), max(0, y1)
            x2, y2 = min(image.width, x2), min(image.height, y2)
            if x2 <= x1 or y2 <= y1:
                raise ValueError('Empty OCR region.')
            crop = image.crop((x1, y1, x2, y2))
            crop.thumbnail((2048, 2048), Image.Resampling.LANCZOS)
            messages = [{'role': 'user', 'content': [
                {'type': 'image', 'image': crop},
                {'type': 'text', 'text': 'Extract the text in the image.'},
            ]}]
            inputs = self.processor.apply_chat_template(
                messages, tokenize=True, add_generation_prompt=True, enable_thinking=False,
                return_dict=True, return_tensors='pt',
            ).to('cuda')
            with self.torch.inference_mode():
                output = self.model.generate(**inputs, max_new_tokens=512, do_sample=False)
            tokens = output[:, inputs['input_ids'].shape[1]:]
            if tokens.shape[1] >= 512:
                raise RuntimeError('Xiaomi-OCR-0 output was truncated; use a smaller text region.')
            texts.append(self.processor.batch_decode(tokens, skip_special_tokens=True)[0].strip())
        return texts


def main():
    if len(sys.argv) == 4 and sys.argv[1] == '--probe':
        response_path = Path(sys.argv[3])
        try:
            recognizer = Recognizer(sys.argv[2])
            write_response(response_path, {'device': recognizer.torch.cuda.get_device_name(0)})
            return 0
        except Exception as exc:  # noqa: BLE001 - report all failures across the process interface.
            write_response(response_path, {'error': str(exc)})
            return 1
    if sys.argv[1:] != ['--serve']:
        raise ValueError('Expected --serve or --probe MODEL RESPONSE.')
    recognizer = None
    for line in sys.stdin:
        request_path, response_path = map(Path, json.loads(line))
        try:
            from PIL import Image

            request = json.loads(request_path.read_text(encoding='utf-8'))
            if recognizer is None:
                recognizer = Recognizer(request['model_dir'])
            with Image.open(request['image_path']) as source:
                texts = recognizer.recognize(source.convert('RGB'), request['boxes'])
            write_response(response_path, {'texts': texts})
        except Exception as exc:  # noqa: BLE001 - report all failures across the process interface.
            write_response(response_path, {'error': str(exc)})
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
