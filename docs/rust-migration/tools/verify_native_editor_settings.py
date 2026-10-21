"""Isolated native Settings/WinCred checks and translation flow; no live LLM."""
import argparse
import json
from pathlib import Path

from PySide6.QtCore import QSettings

from verify_native_editor_translation import run_native, verify


def run(binary, source, output):
    output = run_native(binary, source, output, flag='--self-test-settings')
    report = verify(source, output)
    store = QSettings(str(output / 'native-settings.ini'), QSettings.IniFormat)
    store.setFallbacksEnabled(False)
    assert store.status() == QSettings.NoError
    expected = {
        'tools/translator': 'Custom',
        'llm/general_translation_rules': 'Synthetic global preference: กระชับและเป็นธรรมชาติ',
        'llm/ollama/model': 'fixture',
        'llm/ollama/num_ctx': 4096,
        'llm/ollama/num_predict': 128,
        'llm/ollama/temperature': 0.75,
        'llm/ollama/timeout': 3600,
        'llm/previous_context_pages': 7,
        'llm/next_preview_pages': 2,
        'language': 'English',
        'theme': 'Dark',
        'tools/detector': 'RT-DETR-v2',
        'tools/use_gpu': True,
        'tools/hd_strategy/strategy': 'Resize',
        'tools/hd_strategy/resize_limit': 960,
        'tools/hd_strategy/crop_margin': 512,
        'tools/hd_strategy/crop_trigger_size': 512,
        'export/export_raw_text': False,
        'export/export_translated_text': False,
        'export/export_inpainted_image': False,
        'export/project_autosave_enabled': False,
        'export/project_autosave_interval_min': 3,
        'export/project_autosave_folder': '',
        'shortcuts/save_project': 'Ctrl+S',
        'shortcuts/save_current_image': 'Ctrl+E',
        'shortcuts/undo': 'Ctrl+Z',
        'shortcuts/redo': 'Ctrl+Y',
        'shortcuts/delete_selected_box': 'Delete',
        'shortcuts/restore_text_blocks': 'Ctrl+Shift+R',
        'shortcuts/toggle_brush_strokes': 'Ctrl+D',
    }
    for key, value in expected.items():
        assert store.value(key, type=type(value)) == value, key
    assert store.value('credentials/save_keys', type=bool) is True
    assert all(not store.value(key, type=str) for key in store.allKeys() if key.endswith('api_key'))
    assert store.value('credentials/Custom_model', type=str) == 'fixture'
    assert store.value('credentials/Custom_api_url', type=str).startswith('http://127.0.0.1:')
    assert 'llm/extra_context' not in store.allKeys()
    requests = json.loads((output / 'fixture-requests.json').read_text(encoding='utf-8'))
    assert requests
    for body in requests:
        assert body['temperature'] == 1.0 and body['max_completion_tokens'] == 5000
        assert expected['llm/general_translation_rules'] in body['messages'][-1]['content'][0]['text']
    trace = (output / 'result.json').read_text(encoding='utf-8')
    for secret in ('synthetic-ollama', 'synthetic-gemini', 'synthetic-custom', 'synthetic-entered'):
        assert secret not in trace
    for name in (
        'settings-llms.png',
        'settings-credentials.png',
        'settings-general.png',
        'settings-save-export.png',
        'settings-shortcuts.png',
        'settings.png',
    ):
        assert (output / name).stat().st_size > 0
    report.update(
        native_isolated_settings_and_WinCred_assertions=True,
        actual_settings_save_reopen=True,
        independent_QSettings_types_and_values=True,
        saved_global_rules_reach_loopback_provider=True,
        custom_generation_independent_from_ollama_preferences=True,
        synthetic_keys_absent_from_action_trace=True,
        live_model_calls=0,
    )
    (output / 'independent-settings.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--binary', type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(run(args.binary, args.source, args.output), indent=2))
