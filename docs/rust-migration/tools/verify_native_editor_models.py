"""Ollama model GUI/stream/cancel loopback oracle; never contacts a real model."""
import argparse
import json
from pathlib import Path
from PySide6.QtCore import QSettings

from verify_native_editor_translation import run_native,verify


def run(binary,source,output):
    output=run_native(binary,source,output,flag='--self-test-models')
    report=verify(source,output)
    requests=json.loads((output/'fixture-model-requests.json').read_text(encoding='utf-8'))
    assert [(row['method'],row['path']) for row in requests]==[
        ('GET','/api/tags'),('POST','/api/show'),
        ('GET','/api/tags'),('POST','/api/show'),
        ('POST','/api/pull'),('GET','/api/tags'),('POST','/api/show'),
        ('POST','/api/pull'),('GET','/api/tags'),('POST','/api/show')]
    assert [row['body']['model'] for row in requests if row['path']=='/api/show']==[
        'typed-fixture','fixture-missing','pull-fixture','after-cancel']
    assert [row['body'] for row in requests if row['path']=='/api/pull']==[
        {'model':'pull-fixture','stream':True},{'model':'slow-fixture','stream':True}]
    result=json.loads((output/'result.json').read_text(encoding='utf-8'))
    outcomes=[row['outcome'] for row in result['actions'] if row['action']=='models_completed']
    assert [row['status'] for row in outcomes]==['ready','failed','pulled','cancelled','ready']
    assert all(row['busy'] is False for row in outcomes)
    assert outcomes[0]['selected_model']=='typed-fixture'
    assert outcomes[0]['capabilities']==['completion','vision']
    assert outcomes[2]['models'][-1]['digest']=='fixture-digest-pulled'
    assert [row['request_id'] for row in outcomes]==sorted(set(row['request_id'] for row in outcomes))
    trace=(output/'result.json').read_text(encoding='utf-8')
    for text in ('private-provider-body','synthetic-ollama','synthetic-gemini','synthetic-custom','synthetic-entered'):
        assert text not in trace
    store=QSettings(str(output/'native-settings.ini'),QSettings.IniFormat)
    store.setFallbacksEnabled(False)
    assert store.allKeys()==['llm/ollama/model']
    assert store.value('llm/ollama/model',type=str)=='fixture:two'
    assert (output/'settings-models.png').stat().st_size>0
    report.update(model_catalog_and_capabilities=True,toolbar_settings_metadata_sync=True,
        typed_selection_preserved=True,stream_progress_and_pull_refresh=True,
        model_edit_cancels_and_waits_before_recovery=True,
        model_selection_preserves_pending_source_composition=True,
        sanitized_model_errors=True,model_operations_do_not_mutate_project=True,
        refresh_does_not_implicitly_save_preferences=True,
        explicit_toolbar_selection_persists_only_model=True,live_model_calls=0)
    (output/'independent-models.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--binary',type=Path,required=True)
    parser.add_argument('--source',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args()
    print(json.dumps(run(args.binary,args.source,args.output),indent=2))
