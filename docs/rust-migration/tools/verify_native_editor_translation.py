"""Synthetic native translation GUI, guarded application and source codec oracle.

Default runs a deterministic loopback fixture, never an LLM. --live runs only the
explicit native Ollama/gemma4:31b-cloud route. Outputs stay under ignored build/.
"""
import argparse
import copy
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
from contextlib import closing
import sqlite3
import subprocess
import sys
import threading
import time
import zipfile

import msgpack
import numpy as np
from PIL import Image

ROOT=Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT))
from verify_native_document import digest,snapshot,unpack,to_sqlite, cleanup_sqlite_copy
from verify_native_editor_content import fixture_state
from verify_native_editor_clean import build_directory,qt_app

TRANSLATIONS={'block-0':'สวัสดี <tag>& 😀 แล้วเจอกันนะ','block-1':'พรุ่งนี้เจอกันนะ อย่าลืมรอด้วย'}


def prepare(source,output):
    metadata,before,key,row=fixture_state(source)
    source_hash=digest(source)
    output=build_directory(output,new=True)
    destination=output/'source.mxpr'
    blocks=row['image_state']['blk_list']
    item=row['image_state']['viewer_state']['text_items_state'][0]
    assert len(blocks)==4 and blocks[0]['data']['object_id']==item['object_id']
    for index,(source_text,translation,baseline) in enumerate([
        ('Hello there.','',None),('See you tomorrow.','',None),
        ('Manually corrected dialogue.','คำแปลที่แก้เอง','old AI draft'),
        ('Legacy dialogue.','คำแปลเดิม',None)]):
        block=blocks[index]['data']
        block.update(text=source_text,translation=translation,story_generated_translation=baseline,story_previous_translation=f'previous baseline {index}')
    row['image_state'].update(source_lang='English',target_lang='Thai')
    manifest=unpack(before['project_manifest'][0][1])
    manifest.update(project_glossary='hello -> สวัสดี # greeting',project_memory='This is a synthetic greeting scene.',llm_extra_context='Use concise Thai dialogue.',auto_story_memory='',auto_story_memory_enabled=False)
    with sqlite3.connect(source.resolve().as_uri()+'?mode=ro',uri=True) as original,sqlite3.connect(destination) as target:
        original.backup(target)
        target.execute('UPDATE page_state SET row_blob=? WHERE page_path=?',(msgpack.packb(row,use_bin_type=True),key))
        target.execute('UPDATE project_manifest SET manifest_blob=?',(msgpack.packb(manifest,use_bin_type=True),))
    assert digest(source)==source_hash
    metadata.update(source=str(destination),source_sha256=digest(destination),seed_source=str(source.resolve()),seed_source_sha256=source_hash,translation_fixture=True)
    (output/'fixture.json').write_text(json.dumps(metadata,indent=2)+'\n',encoding='utf-8')
    return metadata


def run_native(binary,source,output,live=False,flag=None,image_oracle=None):
    flag=flag or ('--self-test-translate-live' if live else '--self-test-translate')
    assert flag in (['--self-test-translate-live','--self-test-images-live'] if live else ['--self-test-translate','--self-test-languages','--self-test-settings','--self-test-models','--self-test-images','--self-test-story'])
    output=build_directory(output)
    assert not output.exists()
    fixture=json.loads((source.parent/'fixture.json').read_text(encoding='utf-8'))
    assert fixture['translation_fixture'] and digest(source)==fixture['source_sha256']
    requests=[]
    model_requests=[]
    model_state={'pulled':False}
    class Handler(BaseHTTPRequestHandler):
        def log_message(self,*args):
            pass
        def model_json(self,body,status=200):
            payload=json.dumps(body).encode()
            self.send_response(status)
            self.send_header('Content-Type','application/json');self.send_header('Content-Length',str(len(payload)));self.send_header('Connection','close');self.end_headers()
            try:self.wfile.write(payload)
            except ConnectionError:pass
        def do_GET(self):
            assert flag=='--self-test-models' and self.path=='/api/tags'
            assert self.headers.get('Authorization') in (None,'Bearer','Bearer ')
            model_requests.append({'method':'GET','path':self.path})
            models=[{'name':'fixture:one','digest':'fixture-digest-one','size':10},{'name':'fixture:two','digest':'fixture-digest-two','size':20}]
            if model_state['pulled']:models.append({'name':'pull-fixture','digest':'fixture-digest-pulled','size':30})
            self.model_json({'models':models})
        def do_POST(self):
            length=int(self.headers.get('Content-Length','0'))
            assert 0<length<=(20*1024*1024 if image_oracle else 65536)
            body=json.loads(self.rfile.read(length))
            if flag=='--self-test-models' and self.path in ('/api/show','/api/pull'):
                assert self.headers.get('Authorization') in (None,'Bearer','Bearer ')
                model_requests.append({'method':'POST','path':self.path,'body':body})
                if self.path=='/api/show':
                    self.model_json({'error':'private-provider-body'},404) if body['model']=='fixture-missing' else self.model_json({'capabilities':['completion','vision']})
                    return
                assert body['stream'] is True and body['model'] in ('pull-fixture','slow-fixture')
                parts=[json.dumps({'status':'private-provider-body','completed':2,'total':10}).encode()+b'\n',json.dumps({'status':'downloading','completed':10,'total':10}).encode()+b'\n',b'{"status":"success"}\n']
                self.send_response(200);self.send_header('Content-Type','application/x-ndjson');self.send_header('Content-Length',str(sum(map(len,parts))));self.send_header('Connection','close');self.end_headers()
                try:
                    self.wfile.write(parts[0]);self.wfile.flush()
                    time.sleep(0.8 if body['model']=='slow-fixture' else 0.08)
                    if body['model']=='pull-fixture':model_state['pulled']=True
                    for part in parts[1:]:self.wfile.write(part);self.wfile.flush()
                except ConnectionError:pass
                return
            if image_oracle and self.path=='/api/show':
                assert self.headers.get('Authorization') in (None,'Bearer','Bearer ')
                model_requests.append({'method':'POST','path':self.path,'body':body})
                self.model_json({'capabilities':['completion','vision']})
                return
            assert self.path==('/api/chat' if image_oracle else '/v1/chat/completions')
            requests.append(body)
            assert self.headers.get('Authorization') in (None,'Bearer','Bearer '), 'fixture must never receive a credential'
            parts=body['messages'][-1]['content']
            if image_oracle:
                text=image_oracle.inspect(body)
            else:
                assert isinstance(parts,list) and len(parts)==1 and parts[0]['type']=='text'
                text=parts[0]['text']
            blocks=json.loads(text.rsplit('\n',1)[-1])
            assert [block['block_id'] for block in blocks]==['block-0','block-1']
            assert 'สวัสดี' in text and 'Use concise Thai dialogue.' in text and 'synthetic greeting scene' in text
            content=json.dumps({'translations':[{'block_id':block['block_id'],'text':TRANSLATIONS[block['block_id']]} for block in blocks]},ensure_ascii=False)
            if body['model']=='fixture-fail':
                content='{broken'
            elif len(requests)>1:
                time.sleep(0.35)
            response=({'message':{'role':'assistant','content':content},'done':True,'done_reason':'stop'} if image_oracle
                      else {'choices':[{'finish_reason':'stop','message':{'content':content}}]})
            payload=json.dumps(response,ensure_ascii=False).encode()
            self.send_response(200)
            self.send_header('Content-Type','application/json');self.send_header('Content-Length',str(len(payload)));self.send_header('Connection','close');self.end_headers()
            try:
                self.wfile.write(payload)
            except ConnectionError:
                pass
    server=None
    if not live:
        server=ThreadingHTTPServer(('127.0.0.1',0),Handler)
        thread=threading.Thread(target=server.serve_forever,daemon=True);thread.start()
    environment=os.environ.copy()
    environment['PATH']=str(binary.resolve().parent)+';'+environment.get('SystemRoot','C:/Windows')+'/System32;'+environment.get('SystemRoot','C:/Windows')
    environment['QT_PLUGIN_PATH']=str(binary.resolve().parent)
    environment['QT_QPA_PLATFORM_PLUGIN_PATH']=str(binary.resolve().parent/'platforms')
    environment['QT_QPA_PLATFORM']='windows'
    if server:
        environment['MOXZK_TRANSLATION_TEST_PORT']=str(server.server_port)
    try:
        completed=subprocess.run([str(binary.resolve()),flag,str(source.resolve()),str(output.resolve())],env=environment,capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=180,creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
    finally:
        if server:
            server.shutdown();server.server_close();thread.join(timeout=2)
    assert output.exists(),'native app did not create proof directory'
    (output/'native-stdout.txt').write_text(completed.stdout,encoding='utf-8')
    (output/'native-stderr.txt').write_text(completed.stderr,encoding='utf-8')
    (output/'fixture-requests.json').write_text(json.dumps(requests,ensure_ascii=False,indent=2),encoding='utf-8')
    if flag in ('--self-test-models','--self-test-images'):
        (output/'fixture-model-requests.json').write_text(json.dumps(model_requests,indent=2)+'\n',encoding='utf-8')
    assert completed.returncode==0,completed.stderr
    return output


def run(binary,source,output,live):
    return verify(source,run_native(binary,source,output,live),live)


def verify(source,output,live=False,story_expected=None):
    from app.projects.parsers import ProjectDecoder
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection
    from app.ui.canvas.save_renderer import ImageSaveRenderer
    from app.ui.canvas.text_item import TextBlockItem
    from modules.rendering.render import pyside_word_wrap
    from verify_native_export import reference_page,source_namer,compare_encoded
    application=qt_app()
    metadata,before,key,original=fixture_state(source)
    proof=output/'independent-translation';proof.mkdir(exist_ok=False)
    after=snapshot(output/'edited.mxpr')
    assert before.keys()==after.keys()
    for table in before:
        if table=='project_manifest' and story_expected is not None:
            assert set(story_expected)=={'llm_extra_context','project_glossary','project_memory'}
            assert all(isinstance(value,str) for value in story_expected.values())
            assert len(before[table])==len(after[table])==1
            old_row,new_row=before[table][0],after[table][0]
            assert old_row[:1]+old_row[2:]==new_row[:1]+new_row[2:]
            expected_manifest=unpack(old_row[1]);expected_manifest.update(story_expected)
            assert unpack(new_row[1])==expected_manifest,'unexpected story manifest change'
        elif table!='page_state':assert before[table]==after[table],table
    assert len(after['page_state'])==1 and after['page_state'][0][0]==key
    actual=unpack(after['page_state'][0][1]); expected=copy.deepcopy(original)
    for index in [0,1]:
        value=actual['image_state']['blk_list'][index]['data']['translation']
        assert value.strip()
        if not live:assert value==TRANSLATIONS[f'block-{index}']
        expected['image_state']['blk_list'][index]['data'].update(translation=value,story_generated_translation=value)
    decoded_original=msgpack.unpackb(before['page_state'][0][1],raw=False,object_hook=ProjectDecoder().decode)
    old_item=decoded_original['image_state']['viewer_state']['text_items_state'][0]
    renderer=ImageSaveRenderer(np.full((400,500,3),255,np.uint8));renderer.add_state_to_image({'text_items_state':[old_item]})
    item=next(item for item in renderer.scene.items() if isinstance(item,TextBlockItem));bounds=item.boundingRect()
    translated=actual['image_state']['blk_list'][0]['data']['translation']
    wrapped,_,width,height=pyside_word_wrap(translated,item.font_family,bounds.width(),bounds.height(),float(item.line_spacing),float(item.outline_width),item.bold,item.italic,item.underline,item.alignment,item.direction,item.font_size,item.font_size,item.vertical,True,'th',True)
    origin=item.transformOriginPoint();item.set_plain_text(wrapped);item.setTextWidth(bounds.width());item.setTransformOriginPoint(origin)
    item.set_layout_overflow(width+2*item.outline_width>bounds.width() or height+2*item.outline_width>bounds.height())
    expected_item=expected['image_state']['viewer_state']['text_items_state'][0]
    expected_item['text']=item.toHtml()
    expected_item['layout_overflow']=item.layout_overflow
    expected_item['selection_outlines']=[{'type':'selection_outline_info','data':{'start':o.start,'end':o.end,'color':{'type':'qcolor','data':o.color.name(o.color.NameFormat.HexArgb)},'width':o.width,'type':o.type.value}} for o in item.selection_outlines]
    assert actual==expected,'native canonical, rendered, manual or unknown data differs from source expected command'
    result=json.loads((output/'result.json').read_text(encoding='utf-8'))
    outcomes=[a['outcome'] for a in result['actions'] if a['action']=='translation_completed']
    assert [a['status'] for a in outcomes]==(['applied'] if live else ['applied','applied','failed','cancelled','stale'])
    stats=[a for a in result['actions'] if a['action']=='translation_stats']
    assert stats[0]['request_count']==1 and not stats[0]['from_cache']
    if not live:assert len(stats)==2 and stats[1]['from_cache'] and stats[1]['request_count']==0
    assert result['history']['undo']==1 and result['history']['redo']==(0 if live else 1)
    session=ProjectSession()
    sqlite_path, temp_dir = to_sqlite(output/'edited.mxpr')
    try:
        try:
            session.open(str(sqlite_path))
            assert len(session.pages[0].blk_list)==4
            assert [block.translation for block in session.pages[0].blk_list]==[b['data']['translation'] for b in expected['image_state']['blk_list']]
        finally:
            close_cached_connection()
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri()+'?mode=ro',uri=True)) as db:
            assert db.execute('PRAGMA integrity_check').fetchall()==[('ok',)]
            pixels,_=reference_page(db,unpack(after['project_manifest'][0][1]),0,proof)
    finally:
        cleanup_sqlite_copy(temp_dir)
    assert np.array_equal(pixels,np.array(Image.open(output/'edited.png').convert('RGB')))
    with zipfile.ZipFile(output/'selected.zip') as archive:
        name=source_namer()(1,key);assert archive.namelist()==[name] and archive.testzip() is None
        native=proof/name;native.write_bytes(archive.read(name));compare_encoded(native,proof/('reference-'+name),pixels,Path(name).suffix[1:])
    assert digest(source)==metadata['source_sha256'] and digest(Path(metadata['seed_source']))==metadata['seed_source_sha256']
    report=dict(passed=True,live_ollama_gemma4_only=live,source_token_wrap_HTML_exact=True,canonical_AI_baselines_manual_legacy_unknown_exact=True,one_command_undo_redo=True,cached_revision_rebind=not live,failed_cancelled_stale_atomicity=not live,source_IME_preedit_guard=not live,python_codec_session_integrity=True,source_compositor_PNG_selected_ZIP_exact=True,source_and_seed_unchanged=True,physical_IME='not tested')
    if story_expected is not None:
        report['source_IME_preedit_guard']=False
        report['story_IME_preedit_guard']=True
        report['unsaved_story_revision_stale_guard']=True
        report['paired_content_and_story_drafts_retained']=True
    (output/'independent-data.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    assert application is not None
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--prepare',action='store_true');parser.add_argument('--live',action='store_true')
    parser.add_argument('--source',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--binary',type=Path)
    args=parser.parse_args()
    report=prepare(args.source,args.output) if args.prepare else run(args.binary,args.source,args.output,args.live)
    print(json.dumps(report,indent=2))
