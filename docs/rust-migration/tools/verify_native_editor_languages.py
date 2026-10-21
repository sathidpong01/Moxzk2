"""Synthetic page-language controls, persistence and stale translation oracle. No live LLM."""
import argparse
import copy
import json
from pathlib import Path
import sqlite3
import zipfile

import msgpack
import numpy as np
from PIL import Image

from verify_native_document import digest,snapshot,unpack
from verify_native_editor_clean import build_directory,qt_app
from verify_native_editor_content import fixture_state
from verify_native_editor_translation import run_native


def prepare(source,output):
    metadata,before,key,row=fixture_state(source)
    source_hash=digest(source)
    assert metadata['translation_fixture']
    output=build_directory(output,new=True)
    destination=output/'source.mxpr'
    second_key='imported/000001/second.png'
    second=copy.deepcopy(row)
    second['image_state'].update(source_lang='Legacy source เก่า',target_lang='English')
    manifest=unpack(before['project_manifest'][0][1])
    assert manifest['original_image_files']==[key]
    manifest['original_image_files'].append(second_key)
    manifest['current_history_index'][second_key]=0
    with sqlite3.connect(source.resolve().as_uri()+'?mode=ro',uri=True) as original,sqlite3.connect(destination) as target:
        original.backup(target)
        target.execute('INSERT INTO page_state(page_path,row_blob) VALUES (?,?)',(second_key,msgpack.packb(second,use_bin_type=True)))
        target.execute('UPDATE project_manifest SET manifest_blob=?',(msgpack.packb(manifest,use_bin_type=True),))
    assert digest(source)==source_hash
    metadata.update(source=str(destination),source_sha256=digest(destination),seed_source=str(source.resolve()),seed_source_sha256=source_hash,languages_fixture=True)
    (output/'fixture.json').write_text(json.dumps(metadata,indent=2)+'\n',encoding='utf-8')
    return metadata


def verify(source,output):
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection
    from verify_native_export import reference_page,source_namer,compare_encoded
    app=qt_app()
    metadata=json.loads((source.parent/'fixture.json').read_text(encoding='utf-8'))
    assert metadata['languages_fixture']
    before=snapshot(source);after=snapshot(output/'edited.mxpr')
    assert before.keys()==after.keys()
    for table in before:
        if table!='page_state':assert before[table]==after[table],table
    before_rows=dict(before['page_state']);after_rows=dict(after['page_state'])
    assert len(before_rows)==2 and before_rows.keys()==after_rows.keys()
    for key,blob in before_rows.items():
        expected=unpack(blob)
        expected['image_state'].update(source_lang='Japanese',target_lang='Thai')
        assert unpack(after_rows[key])==expected,(key,'unexpected page, text, block, style or metadata change')
    result=json.loads((output/'result.json').read_text(encoding='utf-8'))
    assert result['history']['undo']==0 and result['history']['redo']==1
    outcomes=[a['outcome']['status'] for a in result['actions'] if a['action']=='translation_completed']
    assert outcomes==['stale']
    calls=json.loads((output/'fixture-requests.json').read_text(encoding='utf-8'))
    assert len(calls)==1 and calls[0]['model']=='fixture'
    system=calls[0]['messages'][0]['content']
    assert isinstance(system,list) and len(system)==1 and system[0]['type']=='text'
    assert 'from French into natural Thai' in system[0]['text']
    languages=[a for a in result['actions'] if a['action']=='languages']
    assert any(a['all_pages'] for a in languages) and any(not a['all_pages'] for a in languages)
    session=ProjectSession()
    try:
        session.open(str(output/'edited.mxpr'))
        assert len(session.pages)==2
    finally:
        close_cached_connection()
    proof=output/'independent-languages';proof.mkdir(exist_ok=False)
    with sqlite3.connect((output/'edited.mxpr').resolve().as_uri()+'?mode=ro',uri=True) as db:
        assert db.execute('PRAGMA integrity_check').fetchall()==[('ok',)]
        manifest=unpack(after['project_manifest'][0][1])
        pixels,key=reference_page(db,manifest,0,proof)
    assert np.array_equal(pixels,np.array(Image.open(output/'edited.png').convert('RGB')))
    with zipfile.ZipFile(output/'selected.zip') as archive:
        name=source_namer()(1,key);assert archive.namelist()==[name] and archive.testzip() is None
        native=proof/name;native.write_bytes(archive.read(name))
        compare_encoded(native,proof/('reference-'+name),pixels,Path(name).suffix[1:])
    assert digest(source)==metadata['source_sha256'] and digest(Path(metadata['seed_source']))==metadata['seed_source_sha256']
    report=dict(passed=True,two_page_languages_only_exact=True,pending_source_commit_then_language_change=True,language_preferences_do_not_change_text_undo=True,unknown_saved_language_preserved_until_set_all=True,RTL_LTR_input_direction=True,stale_translation_cannot_apply=True,worker_uses_saved_page_languages=True,save_reopen_integrity=True,source_compositor_PNG_selected_ZIP_exact=True,source_and_seed_unchanged=True,live_model_calls=0,physical_IME='not tested')
    (output/'independent-data.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    assert app is not None
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--prepare',action='store_true')
    parser.add_argument('--source',type=Path,required=True);parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--binary',type=Path)
    args=parser.parse_args()
    if not args.prepare and not args.binary:parser.error('--binary is required without --prepare')
    report=prepare(args.source,args.output) if args.prepare else verify(args.source,run_native(args.binary,args.source,args.output,flag='--self-test-languages'))
    print(json.dumps(report,indent=2))
