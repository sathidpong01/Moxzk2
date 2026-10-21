mod batch_pipeline;
mod correction;
mod lettering;
mod model_job;
mod oneocr_job;
mod processing_job;
mod review;
mod search;
mod search_checks;
mod story_job;
mod translation_context;
mod translation_image;
mod translation_job;
use anyhow::{Context, Result, ensure};
use moxzk_document_spike::{
    CleanPatchEdit, DocumentPage, OcrBlockEdit, TextContentEdit, TextLine, TranslationTextEdit,
};
use moxzk_ocr_spike::{Block, Line, OcrResult};
use moxzk_qt_text_spike::{
    export,
    page::{ProjectRaster, moxzk_qt_shutdown, render_project_page},
};
use processing_job::{
    Operation, ProcessingCompletion, ProcessingInput, ProcessingJob, ProcessingOutput,
    ProcessingStamp,
};
use serde_json::{Value, json};
use std::{
    collections::BTreeMap,
    ffi::c_void,
    path::{Path, PathBuf},
};

unsafe extern "C" {
    fn moxzk_editor_run(
        json: *const u8,
        length: usize,
        rgba: *const u8,
        rgba_length: usize,
        callback: extern "C" fn(*mut c_void, *const u8, usize) -> i32,
        context: *mut c_void,
        hidden: i32,
    ) -> i32;
    fn moxzk_editor_update(
        json: *const u8,
        length: usize,
        rgba: *const u8,
        rgba_length: usize,
    ) -> i32;
    fn moxzk_editor_preview(rgba: *const u8, length: usize, width: i32, height: i32) -> i32;
    fn moxzk_editor_status(message: *const u8, length: usize);
    fn moxzk_editor_models(json: *const u8, length: usize) -> i32;
    fn moxzk_editor_uuid(buffer: *mut u8, length: usize) -> i32;
    fn moxzk_editor_renderable(text: *const u8, length: usize) -> i32;
    fn moxzk_editor_export_progress(current: usize, total: usize) -> i32;
}
struct NativeSession;
impl Drop for NativeSession {
    fn drop(&mut self) {
        // SAFETY: the main-thread UI has exited and no Qt objects or buffers escape.
        unsafe { moxzk_qt_shutdown() };
    }
}
struct App {
    correction: correction::State,
    review: review::State,
    search_session: Option<search::Session>,
    search_generation: u64,
    document: Option<DocumentPage>,
    test: Value,
    message: String,
    actions: Vec<Value>,
    saved_revision: u64,
    project_epoch: u64,
    processing: Option<ProcessingJob>,
    processing_completion: Option<ProcessingCompletion>,
    processing_targets: Option<ProcessingTargets>,
    processing_retry_error: Option<String>,
    detection_outcome: Value,
    translation_service: translation_job::TranslationService,
    model_job: Option<model_job::ModelJob>,
    model_request_id: u64,
    model_cancelled: bool,
    batch: Option<batch_pipeline::BatchState>,
}

enum ProcessingTargets {
    Detection,
    Ocr(Vec<OcrTarget>),
    Clean,
    StoryRebuild,
    StoryCheckpoint(Box<story_job::Job>),
    Correction(correction::Job),
    Translation {
        source_lang: String,
        target_lang: String,
        automatic: Option<Box<story_job::Settings>>,
    },
    Review(ProcessingStamp),
}

fn renderable_translation(text: &str) -> Result<bool> {
    // SAFETY: Qt's Unicode category check copies a bounded valid UTF8 slice synchronously.
    let result = unsafe { moxzk_editor_renderable(text.as_ptr(), text.len()) };
    ensure!(result >= 0, "invalid translation for cleaning");
    Ok(result == 1)
}
struct OcrTarget {
    index: usize,
    object_id: String,
    xyxy: [i64; 4],
}

fn permits_cpu_retry(
    completion: &ProcessingCompletion,
    current: Option<&ProcessingStamp>,
    ordinal: Option<usize>,
    batch: Option<&batch_pipeline::BatchState>,
    targets: Option<&ProcessingTargets>,
) -> bool {
    let (Some(input), Some(batch)) = (&completion.retry_input, batch) else {
        return false;
    };
    input.use_gpu
        && batch.active
        && batch.use_gpu
        && batch.current_ordinal() == ordinal
        && current == Some(&completion.stamp)
        && input.stamp == completion.stamp
        && completion.result.is_err()
        && !completion.cancelled
        && completion.cancellation_error.is_none()
        && matches!(
            (batch.step, &input.operation, targets),
            (
                batch_pipeline::BatchStep::Detect,
                Operation::Detect { .. },
                Some(ProcessingTargets::Detection)
            ) | (
                batch_pipeline::BatchStep::Ocr,
                Operation::Ocr { .. },
                Some(ProcessingTargets::Ocr(_))
            ) | (
                batch_pipeline::BatchStep::Clean,
                Operation::Clean { .. },
                Some(ProcessingTargets::Clean)
            )
        )
}

fn ocr_edits(result: OcrResult, targets: Vec<OcrTarget>) -> Result<Vec<OcrBlockEdit>> {
    let rows = match result {
        OcrResult::Manga(result) => result
            .blocks
            .into_iter()
            .map(|block| Ok((block.block_id, block.xyxy, block.text, None, None)))
            .collect::<Result<Vec<_>>>()?,
        OcrResult::Paddle(result) => result
            .blocks
            .into_iter()
            .map(|block| {
                Ok((
                    block.block_id,
                    block.xyxy,
                    block.text,
                    Some(block.texts),
                    Some(stored(&serde_json::to_value(block.skipped_small_texts)?)?),
                ))
            })
            .collect::<Result<Vec<_>>>()?,
    };
    ocr_row_edits(rows, targets)
}

type OcrRow = (
    String,
    [i64; 4],
    String,
    Option<Vec<String>>,
    Option<rmpv::Value>,
);

fn oneocr_edits(
    result: Vec<oneocr_job::BlockResult>,
    targets: Vec<OcrTarget>,
) -> Result<Vec<OcrBlockEdit>> {
    let rows = result
        .into_iter()
        .map(|block| {
            let texts = block.text.lines().map(str::to_owned).collect();
            (block.block_id, block.xyxy, block.text, Some(texts), None)
        })
        .collect();
    ocr_row_edits(rows, targets)
}

fn ocr_row_edits(rows: Vec<OcrRow>, targets: Vec<OcrTarget>) -> Result<Vec<OcrBlockEdit>> {
    ensure!(
        rows.len() == targets.len(),
        "OCR result block count changed"
    );
    rows.into_iter()
        .zip(targets)
        .map(|((id, xyxy, text, texts, skipped_small_texts), target)| {
            ensure!(
                id == format!("block-{}", target.index) && xyxy == target.xyxy,
                "OCR result identity or geometry changed"
            );
            Ok(OcrBlockEdit {
                index: target.index,
                expected_object_id: target.object_id,
                text,
                texts,
                skipped_small_texts,
            })
        })
        .collect()
}

fn detection_block(
    block: moxzk_pipeline_spike::TextBlock,
    id: &str,
    source: &str,
    target: &str,
) -> Result<rmpv::Value> {
    let mut value = moxzk_document_spike::new_text_block(id, block.xyxy, source, target)?;
    let rmpv::Value::Map(tag) = &mut value else {
        anyhow::bail!("invalid TextBlock constructor")
    };
    let data = tag
        .iter_mut()
        .find(|(key, _)| key.as_str() == Some("data"))
        .context("missing TextBlock data")?;
    let rmpv::Value::Map(fields) = &mut data.1 else {
        anyhow::bail!("invalid TextBlock data")
    };
    for (key, value) in [
        ("text_class", stored(&json!(block.text_class))?),
        ("bubble_xyxy", stored(&json!(block.bubble_xyxy))?),
        ("font_color", stored(&json!(block.font_color))?),
    ] {
        let field = fields
            .iter_mut()
            .find(|(name, _)| name.as_str() == Some(key))
            .context("missing detection field")?;
        field.1 = value;
    }
    Ok(value)
}

fn page_language(page: &moxzk_storage_spike::PageSnapshot, name: &str) -> String {
    page.row
        .as_map()
        .and_then(|fields| {
            fields
                .iter()
                .find(|(key, _)| key.as_str() == Some("image_state"))
        })
        .and_then(|(_, value)| value.as_map())
        .and_then(|fields| fields.iter().find(|(key, _)| key.as_str() == Some(name)))
        .and_then(|(_, value)| value.as_str())
        .unwrap_or("")
        .to_owned()
}

fn native_uuid() -> Result<String> {
    let mut bytes = [0u8; 32];
    // SAFETY: main-thread Qt call copies exactly32 bytes into this live fixed-size buffer.
    ensure!(
        unsafe { moxzk_editor_uuid(bytes.as_mut_ptr(), bytes.len()) } == 0,
        "native UUID creation failed"
    );
    ensure!(
        bytes.iter().all(u8::is_ascii_hexdigit),
        "invalid native UUID"
    );
    Ok(String::from_utf8(bytes.to_vec())?)
}
fn stored(value: &Value) -> Result<rmpv::Value> {
    Ok(match value {
        Value::Null => rmpv::Value::Nil,
        Value::Bool(v) => (*v).into(),
        Value::Number(v) => {
            if let Some(i) = v.as_i64() {
                i.into()
            } else {
                rmpv::Value::F64(v.as_f64().context("invalid number")?)
            }
        }
        Value::String(v) => v.as_str().into(),
        Value::Array(v) => rmpv::Value::Array(v.iter().map(stored).collect::<Result<_>>()?),
        Value::Object(v) => rmpv::Value::Map(
            v.iter()
                .map(|(k, v)| Ok((k.as_str().into(), stored(v)?)))
                .collect::<Result<_>>()?,
        ),
    })
}
fn stored_outlines(value: &Value) -> Result<rmpv::Value> {
    if value.is_null() {
        return Ok(rmpv::Value::Array(vec![]));
    }
    Ok(rmpv::Value::Array(
        value
            .as_array()
            .context("missing outline state")?
            .iter()
            .map(|outline| {
                let mut outline = outline.clone();
                let already_tagged = outline["color"].is_object()
                    && outline["color"].get("type").and_then(Value::as_str) == Some("qcolor");
                if !already_tagged && !outline["color"].is_null() {
                    let color = outline["color"].clone();
                    outline["color"] = json!({"type":"qcolor","data":color});
                }
                Ok(rmpv::Value::Map(vec![
                    ("type".into(), "selection_outline_info".into()),
                    ("data".into(), stored(&outline)?),
                ]))
            })
            .collect::<Result<_>>()?,
    ))
}
fn should_report_memory_progress(outcome: &Value, message: &str) -> bool {
    outcome["status"].as_str() == Some("applied")
        && (outcome["kind"].as_str() == Some("story_checkpoint")
            || (outcome["kind"].as_str() == Some("translate")
                && message
                    .to_ascii_lowercase()
                    .contains("automatic story memory")))
}
impl App {
    fn is_gpu_enabled(&self, action: Option<&Value>) -> bool {
        if let Some(action) = action
            && let Some(use_gpu) = action.get("use_gpu").and_then(Value::as_bool)
        {
            return use_gpu;
        }
        if let Some(batch) = &self.batch {
            return batch.use_gpu;
        }
        if let Some(use_gpu) = self.test.get("use_gpu").and_then(Value::as_bool) {
            return use_gpu;
        }
        if let Ok(val) = std::env::var("MOXZK_USE_GPU") {
            return val != "0" && val.to_lowercase() != "false";
        }
        true
    }

    fn start_batch(&mut self, action: &Value) -> Result<()> {
        ensure!(!self.busy(), "another processing job is still running");
        ensure!(
            action["options"]["selected_ids"].is_null()
                || action["options"]["selected_ids"] == json!([]),
            "batch cannot use page-local selected regions; translate the current page instead"
        );
        let document = self.document()?;
        let page_count = document.page_count();
        ensure!(page_count > 0, "no pages in project");
        let ordinals: Vec<usize> =
            if let Some(arr) = action.get("ordinals").and_then(Value::as_array) {
                arr.iter()
                    .filter_map(|v| v.as_u64().map(|n| n as usize))
                    .collect()
            } else {
                (0..page_count).collect()
            };
        ensure!(!ordinals.is_empty(), "batch page list is empty");
        let ocr_engine = action["ocr_engine"].as_str().unwrap_or("manga").to_string();
        let cleaner_engine = action["cleaner_engine"]
            .as_str()
            .unwrap_or("lama")
            .to_string();
        let source_lang = if let Some(s) = action["source_lang"].as_str() {
            s.to_string()
        } else {
            let s = page_language(document.page(), "source_lang");
            if s.is_empty() { "Auto".to_string() } else { s }
        };
        let target_lang = if let Some(s) = action["target_lang"].as_str() {
            s.to_string()
        } else {
            let s = page_language(document.page(), "target_lang");
            if s.is_empty() { "Thai".to_string() } else { s }
        };
        let config = action.get("config").cloned().filter(|v| !v.is_null());
        let options = action.get("options").cloned().filter(|v| !v.is_null());
        let use_gpu = action
            .get("use_gpu")
            .and_then(Value::as_bool)
            .unwrap_or_else(|| self.is_gpu_enabled(None));

        let mut state = batch_pipeline::BatchState::new(
            ordinals,
            ocr_engine,
            cleaner_engine,
            source_lang,
            target_lang,
            config,
            options,
            use_gpu,
        );
        state.render_style = action
            .get("render_style")
            .filter(|style| !style.is_null())
            .cloned();
        let start_ordinal = state
            .current_ordinal()
            .context("batch page list is empty")?;
        if document.ordinal() != start_ordinal {
            self.document_mut()?.navigate(start_ordinal)?;
        }
        self.batch = Some(state);
        if let Err(error) = self.start_detection(None) {
            self.batch = None;
            return Err(error);
        }
        Ok(())
    }

    fn step_batch_applied(&mut self) -> Result<()> {
        let Some(batch) = &self.batch else {
            return Ok(());
        };
        match batch.step {
            batch_pipeline::BatchStep::Detect => {
                let views = self.document()?.block_views()?;
                if views.is_empty() {
                    self.advance_batch_page()?;
                } else {
                    if let Some(b) = &mut self.batch {
                        b.step = batch_pipeline::BatchStep::Ocr;
                    }
                    let needs_ocr = views.iter().any(|v| v.text.trim().is_empty());
                    if needs_ocr {
                        let engine = self
                            .batch
                            .as_ref()
                            .map(|b| b.ocr_engine.clone())
                            .unwrap_or_else(|| "manga".into());
                        self.start_ocr(&engine, None)?;
                    } else {
                        self.step_batch_translate()?;
                    }
                }
            }
            batch_pipeline::BatchStep::Ocr => {
                self.step_batch_translate()?;
            }
            batch_pipeline::BatchStep::Translate => {
                self.step_batch_clean()?;
            }
            batch_pipeline::BatchStep::Clean => {
                self.render_batch_page()?;
            }
            batch_pipeline::BatchStep::Render => self.advance_batch_page()?,
            batch_pipeline::BatchStep::StoryTail => self.finish_batch()?,
        }
        Ok(())
    }

    fn step_batch_translate(&mut self) -> Result<()> {
        let Some(batch) = &mut self.batch else {
            return Ok(());
        };
        batch.step = batch_pipeline::BatchStep::Translate;
        if let Some(config) = batch.translation_config.clone() {
            let action = json!({
                "config": config,
                "options": batch.translation_options.clone().unwrap_or(Value::Null),
                "source_lang": batch.source_lang.clone(),
                "target_lang": batch.target_lang.clone(),
            });
            self.start_translation(&action)?;
        } else {
            self.step_batch_clean()?;
        }
        Ok(())
    }

    fn step_batch_clean(&mut self) -> Result<()> {
        let Some(batch) = &mut self.batch else {
            return Ok(());
        };
        batch.step = batch_pipeline::BatchStep::Clean;
        let document = self.document()?;
        let mut has_cleanable = false;
        for view in document.block_views()? {
            if !view.text.trim().is_empty() && renderable_translation(&view.translation)? {
                has_cleanable = true;
                break;
            }
        }
        if has_cleanable {
            let engine = self
                .batch
                .as_ref()
                .map(|b| b.cleaner_engine.clone())
                .unwrap_or_else(|| "lama".into());
            self.start_clean(&engine, None)?;
        } else {
            self.render_batch_page()?;
        }
        Ok(())
    }

    fn render_batch_page(&mut self) -> Result<()> {
        let batch = self.batch.as_mut().context("Missing lettering batch")?;
        batch.step = batch_pipeline::BatchStep::Render;
        let style = batch.render_style.clone();
        let target = batch.target_lang.clone();
        let document = self.document()?;
        let raster = render_project_page(document.project(), document.page(), true)?;
        let mut linked = std::collections::HashSet::new();
        for (index, item) in raster.state["text_items_state"]
            .as_array()
            .context("Missing rendered objects")?
            .iter()
            .enumerate()
        {
            let id = item["object_id"]
                .as_str()
                .context("Missing rendered identity")?;
            let plain = raster.metadata["items"][index]["plain_text"]
                .as_str()
                .context("Missing rendered plain text")?;
            if let Some(index) = document.text_region_index(id, plain)? {
                linked.insert(index);
            }
        }
        let mut rendered = Vec::new();
        for mut block in document.block_views()? {
            if linked.contains(&block.index)
                || block.text.trim().is_empty()
                || !renderable_translation(&block.translation)?
            {
                continue;
            }
            if block.object_id.is_empty() {
                block.object_id = native_uuid()?;
            }
            rendered.push((
                block.index,
                lettering::prepare(
                    &block,
                    style
                        .as_ref()
                        .context("Batch requires typography settings for new lettering")?,
                    &target,
                )?,
            ));
        }
        let count = self.document_mut()?.add_rendered_text(rendered)?;
        if !self.test.is_null() {
            self.actions.push(json!({"action":"batch_render_completed",
                "ordinal":self.document()?.ordinal(),"created_items":count,"render_style":style}));
        }
        self.advance_batch_page()
    }

    fn advance_batch_page(&mut self) -> Result<()> {
        let Some(batch) = &mut self.batch else {
            return Ok(());
        };
        batch.completed_pages += 1;
        if let Some(next_ordinal) = batch.advance_page() {
            self.document_mut()?.navigate(next_ordinal)?;
            self.start_detection(None)?;
        } else {
            batch.step = batch_pipeline::BatchStep::StoryTail;
            let configuration = batch.translation_config.clone();
            let options = batch.translation_options.clone().unwrap_or(Value::Null);
            let target = batch.target_lang.clone();
            if let Some(configuration) = configuration {
                let config = serde_json::from_value(configuration)?;
                let options = if options.is_null() {
                    Default::default()
                } else {
                    serde_json::from_value(options)?
                };
                if let Some(settings) =
                    story_job::Settings::for_translation(&config, &options, &target)
                {
                    let message = self.start_automatic_story(settings, true)?;
                    if self.processing.is_some() {
                        self.message = message;
                        return self.update();
                    }
                }
            }
            self.finish_batch()?;
        }
        Ok(())
    }

    fn finish_batch(&mut self) -> Result<()> {
        let batch = self.batch.take().context("missing completed batch")?;
        let completed = batch.completed_pages;
        self.message =
            format!("Batch run complete: {completed} pages processed / ประมวลผลทั้งเรื่องเสร็จสิ้น");
        if !self.test.is_null() {
            self.actions.push(json!({"action":"batch_completed", "completed_pages":completed, "message":self.message}));
        }
        self.update()
    }

    fn cancel_batch(&mut self) -> Result<()> {
        if let Some(job) = &mut self.processing {
            job.cancel()?;
        }
        if let Some(completion) = &mut self.processing_completion {
            completion.cancelled = true;
        }
        self.batch = None;
        self.message = "Batch cancelled / ยกเลิกการรันทั้งหมด".into();
        if !self.test.is_null() {
            self.actions.push(json!({
                "action": "batch_cancelled",
                "message": &self.message,
            }));
        }
        Ok(())
    }
    fn start_story_rebuild(&mut self, action: &Value) -> Result<()> {
        ensure!(!self.busy(), "another processing job is still running");
        let config: translation_job::Config = serde_json::from_value(action["config"].clone())
            .map_err(|_| anyhow::anyhow!("Invalid story provider configuration"))?;
        let mut options: moxzk_translation_spike::service::TranslationOptions =
            if action["options"].is_null() {
                Default::default()
            } else {
                serde_json::from_value(action["options"].clone())
                    .map_err(|_| anyhow::anyhow!("Invalid story rebuild options"))?
            };
        let document = self.document()?;
        let context = translation_context::snapshot(
            document,
            "",
            options.num_ctx,
            &options.context.continuity,
        )?;
        let first_source = context
            .pages
            .iter()
            .position(|page| {
                page.blocks
                    .iter()
                    .any(|block| !block.source.trim().is_empty())
            })
            .context("No source text to summarize; existing memory was kept")?;
        let mut target = page_language(&document.page_snapshot(first_source)?, "target_lang");
        if target.is_empty() {
            target = page_language(document.page(), "target_lang");
        }
        if target.is_empty() {
            target = "Thai".into();
        }
        options.image_input_enabled = false;
        options.image_context = None;
        self.processing = Some(ProcessingJob::spawn_story_rebuild(
            self.stamp()?,
            context.pages,
            target,
            context.story_notes,
            config,
            options,
            self.translation_service.clone(),
        )?);
        self.processing_targets = Some(ProcessingTargets::StoryRebuild);
        self.detection_outcome = Value::Null;
        self.message = "Rebuilding source-backed story memory / กำลังสร้างความจำเรื่องจากต้นฉบับ".into();
        self.update()
    }

    fn start_review_translations(&mut self, action: &Value) -> Result<()> {
        ensure!(!self.busy(), "another processing job is still running");
        let config: translation_job::Config = serde_json::from_value(action["config"].clone())
            .map_err(|_| anyhow::anyhow!("Invalid review provider configuration"))?;
        let mut options: moxzk_translation_spike::service::TranslationOptions =
            if action["options"].is_null() {
                Default::default()
            } else {
                serde_json::from_value(action["options"].clone())
                    .map_err(|_| anyhow::anyhow!("Invalid review options"))?
            };
        let document = self.document()?;
        let stamp = self.stamp()?;
        let blocks = document.translation_blocks()?;
        let eligible = blocks
            .iter()
            .any(moxzk_translation_spike::review::is_eligible_for_review);
        ensure!(
            eligible,
            "No eligible AI translations to review on this page"
        );

        let story = document.story_context()?;
        let auto_memory = document.automatic_story_memory()?;
        let memory_text = if auto_memory.is_empty() {
            story.notes.clone()
        } else {
            format!("{}\n{}", story.notes, auto_memory)
        };

        let mut target = page_language(document.page(), "target_lang");
        if target.is_empty() {
            target = "Thai".into();
        }

        let request = moxzk_translation_spike::review::ReviewRequest {
            page_id: document.page().key.clone(),
            blocks,
            story_memory: memory_text,
            nearby_sources: String::new(),
            target_lang: target,
        };

        options.image_input_enabled = false;
        options.image_context = None;
        self.processing = Some(ProcessingJob::spawn_review(
            stamp.clone(),
            request,
            config,
            options,
            self.translation_service.clone(),
        )?);
        self.processing_targets = Some(ProcessingTargets::Review(stamp));
        self.detection_outcome = Value::Null;
        self.message = "Reviewing earlier translations / กำลังตรวจสอบคำแปลเดิม".into();
        self.update()
    }

    fn start_ocr_review(&mut self, action: &Value) -> Result<()> {
        ensure!(!self.busy(), "wait for the current processing job");
        let document = self.document()?;
        let stamp = self.stamp()?;
        let existing: Vec<[i32; 4]> = document
            .block_views()?
            .into_iter()
            .filter_map(|b| {
                b.xyxy.map(|box_xyxy| {
                    [
                        box_xyxy[0].round() as i32,
                        box_xyxy[1].round() as i32,
                        box_xyxy[2].round() as i32,
                        box_xyxy[3].round() as i32,
                    ]
                })
            })
            .collect();

        let candidate_boxes = if let Some(arr) = action["candidate_boxes"].as_array() {
            let parsed: Vec<[i32; 4]> = arr
                .iter()
                .filter_map(|v| {
                    let a = v.as_array()?;
                    if a.len() == 4 {
                        Some([
                            a[0].as_i64()? as i32,
                            a[1].as_i64()? as i32,
                            a[2].as_i64()? as i32,
                            a[3].as_i64()? as i32,
                        ])
                    } else {
                        None
                    }
                })
                .collect();
            moxzk_pipeline_spike::detection::filter_missing_candidates(&parsed, &existing)
        } else {
            Vec::new()
        };

        let result = moxzk_translation_spike::review::OcrReviewResult {
            readings: BTreeMap::new(),
            missing: candidate_boxes
                .iter()
                .map(|&b| moxzk_translation_spike::review::MissingTextProposal {
                    text: String::new(),
                    box_xyxy: Some(b),
                })
                .collect(),
            warnings: Vec::new(),
        };

        self.review.set_ocr_review(stamp, candidate_boxes, result);
        self.message = "OCR review complete: candidates found".into();
        self.update()
    }

    fn start_translation(&mut self, action: &Value) -> Result<()> {
        ensure!(!self.busy(), "another processing job is still running");
        let config: translation_job::Config = serde_json::from_value(action["config"].clone())
            .map_err(|_| anyhow::anyhow!("Invalid translation provider configuration"))?;
        let mut options: moxzk_translation_spike::service::TranslationOptions =
            if action["options"].is_null() {
                Default::default()
            } else {
                serde_json::from_value(action["options"].clone())
                    .map_err(|_| anyhow::anyhow!("Invalid translation options"))?
            };
        let document = self.document()?;
        let language = |name: &str| -> Result<String> {
            if let Some(value) = action.get(name) {
                let value = value
                    .as_str()
                    .context("translation language must be text")?;
                ensure!(
                    !value.trim().is_empty() && value.len() <= 64,
                    "invalid translation language"
                );
                Ok(value.to_owned())
            } else {
                let saved = page_language(document.page(), name);
                Ok(if saved.is_empty() {
                    if name == "source_lang" {
                        "Auto".into()
                    } else {
                        "Thai".into()
                    }
                } else {
                    saved
                })
            }
        };
        let source_lang = language("source_lang")?;
        let target_lang = language("target_lang")?;
        let request = document.translation_request(&source_lang, &target_lang)?;
        options.context = translation_context::snapshot(
            document,
            &options.context.general_rules,
            options.num_ctx,
            &options.context.continuity,
        )?;
        let visual = if options.image_input_enabled {
            Some((|| -> Result<_> {
                let image = moxzk_qt_text_spike::page::translation_source_raster(
                    document.project(),
                    document.page(),
                )?;
                let blocks = document
                    .block_views()?
                    .into_iter()
                    .enumerate()
                    .filter_map(|(index, block)| {
                        let key = format!("block-{index}");
                        if options
                            .selected_ids
                            .as_ref()
                            .is_some_and(|ids| !ids.contains(&key))
                        {
                            return None;
                        }
                        let bounds = block.xyxy?;
                        if !bounds.iter().all(|v| v.is_finite()) {
                            return None;
                        }
                        Some((
                            key,
                            request.blocks.get(index)?.source.clone(),
                            bounds.map(|v| v.round_ties_even() as i64),
                        ))
                    })
                    .collect();
                Ok(translation_image::VisualInput {
                    image: image::DynamicImage::ImageRgba8(image).to_rgb8(),
                    blocks,
                })
            })())
        } else {
            None
        };
        let stamp = self.stamp()?;
        let automatic =
            story_job::Settings::for_translation(&config, &options, &target_lang).map(Box::new);
        self.processing = Some(ProcessingJob::spawn_translation(
            stamp,
            request,
            config,
            options,
            self.translation_service.clone(),
            visual,
        )?);
        self.processing_targets = Some(ProcessingTargets::Translation {
            source_lang,
            target_lang,
            automatic,
        });
        self.detection_outcome = Value::Null;
        self.message = "Translating / กำลังแปล".into();
        self.update()
    }

    fn start_automatic_story(
        &mut self,
        settings: story_job::Settings,
        flush: bool,
    ) -> Result<String> {
        match story_job::prepare(self.document()?, settings, flush)? {
            story_job::Plan::Off => Ok("Automatic story memory is off".into()),
            story_job::Plan::Waiting => {
                Ok("Story memory is current or waiting for four source pages".into())
            }
            story_job::Plan::Ready(job) => self.continue_automatic_story(job),
        }
    }

    fn continue_automatic_story(&mut self, mut job: Box<story_job::Job>) -> Result<String> {
        let completed = job.committed_pages;
        if let Some(worker) = job.spawn_next(self.stamp()?, self.translation_service.clone())? {
            self.processing = Some(worker);
            self.processing_targets = Some(ProcessingTargets::StoryCheckpoint(job));
            Ok(format!(
                "Updating automatic story memory; {completed} source pages committed"
            ))
        } else {
            Ok(format!(
                "Automatic story memory updated: {completed} source pages"
            ))
        }
    }

    fn apply_translation(
        &mut self,
        outcome: moxzk_translation_spike::service::TranslationOutcome,
        source: &str,
        target: &str,
    ) -> Result<usize> {
        use moxzk_translation_spike::{PageState, apply_result};
        let document = self.document()?;
        let request = document.translation_request(source, target)?;
        let mut current = PageState {
            page_id: request.page_id.clone(),
            revision: request.revision,
            blocks: request.blocks.clone(),
        };
        let not_cancelled = std::sync::atomic::AtomicBool::new(false);
        apply_result(&mut current, &outcome.result, &not_cancelled)?;
        let raster = render_project_page(document.project(), document.page(), true)?;
        let mut rendered = Vec::new();
        for (i, item) in raster.state["text_items_state"]
            .as_array()
            .context("missing rendered text")?
            .iter()
            .enumerate()
        {
            let id = item["object_id"]
                .as_str()
                .context("missing rendered identity")?;
            let plain = raster.metadata["items"][i]["plain_text"]
                .as_str()
                .context("missing rendered plain text")?;
            let Some(index) = document.text_region_index(id, plain)? else {
                continue;
            };
            if request.blocks[index] == current.blocks[index] {
                continue;
            }
            let translated = &current.blocks[index].translation;
            let thai = target.to_lowercase();
            let tokens = if thai.starts_with("th") || matches!(thai.as_str(), "ไทย" | "ภาษาไทย")
            {
                Some(moxzk_qt_text_spike::thai::paragraphs(translated)?)
            } else {
                None
            };
            let language = match target {
                "Thai" | "ไทย" | "ภาษาไทย" => "th",
                "Japanese" => "ja",
                "Chinese" | "Simplified Chinese" | "Traditional Chinese" => "zh",
                _ => target,
            };
            let bounds = raster.metadata["items"][i]["bounds"]
                .as_array()
                .context("missing translation layout bounds")?;
            ensure!(bounds.len() == 4, "invalid translation layout bounds");
            let mut layout_item = item.clone();
            layout_item["width"] = bounds[2].clone();
            layout_item["height"] = bounds[3].clone();
            let prepared = moxzk_qt_text_spike::translation::prepare(
                &layout_item,
                translated,
                language,
                tokens.as_deref(),
            )?;
            rendered.push(TranslationTextEdit {
                id: id.into(),
                block_index: index,
                previous_plain_text: plain.into(),
                html: prepared["text"]
                    .as_str()
                    .context("missing translation HTML")?
                    .into(),
                selection_outlines: stored_outlines(&prepared["selection_outlines"])?,
                layout_overflow: prepared["layout_overflow"]
                    .as_bool()
                    .context("missing translation overflow status")?,
            });
        }
        let count = self.document_mut()?.apply_translation_with_text(
            &outcome.result,
            rendered,
            &not_cancelled,
        )?;
        if !self.test.is_null() {
            self.actions.push(json!({"action":"translation_stats","from_cache":outcome.from_cache,"request_count":outcome.request_count}));
        }
        Ok(count)
    }
    fn busy(&self) -> bool {
        self.processing.is_some() || self.processing_completion.is_some()
    }
    fn stamp(&self) -> Result<ProcessingStamp> {
        let document = self.document()?;
        Ok(ProcessingStamp {
            project_epoch: self.project_epoch,
            page_key: document.page().key.clone(),
            revision: document.revision(),
        })
    }
    fn start_detection(&mut self, action: Option<&Value>) -> Result<()> {
        ensure!(!self.busy(), "wait for the current processing job");
        let document = self.document()?;
        let image = moxzk_qt_text_spike::page::decode_background(
            &document.project().page_image(document.page())?,
        )?;
        ensure!(
            u64::from(image.width()) * u64::from(image.height()) <= 16 * 1024 * 1024,
            "detection page exceeds16 megapixels"
        );
        let dll = std::env::current_exe()?
            .parent()
            .context("missing executable directory")?
            .join("onnxruntime.dll");
        let model =
            PathBuf::from(std::env::var_os("LOCALAPPDATA").context("LOCALAPPDATA is unavailable")?)
                .join("Moxzk/models/detection/detector-v4-s_int8.onnx");
        ensure!(
            dll.is_file(),
            "native ONNX Runtime is missing beside the executable"
        );
        ensure!(
            model.is_file(),
            "cached detector model is missing; install the retained model first"
        );
        let use_gpu = self.is_gpu_enabled(action);
        self.processing = Some(ProcessingJob::spawn(ProcessingInput {
            stamp: self.stamp()?,
            image: image::DynamicImage::ImageRgba8(image).to_rgb8(),
            dll,
            operation: Operation::Detect { model },
            use_gpu,
        })?);
        self.processing_targets = Some(ProcessingTargets::Detection);
        self.detection_outcome = Value::Null;
        self.message = "Detecting regions / กำลังตรวจหาข้อความ".into();
        self.update()
    }
    fn start_ocr(&mut self, engine: &str, action: Option<&Value>) -> Result<()> {
        ensure!(!self.busy(), "wait for the current processing job");
        ensure!(
            matches!(
                engine,
                "manga"
                    | "oneocr"
                    | "paddle-en"
                    | "paddle-ja"
                    | "paddle-ch"
                    | "paddle-ko"
                    | "paddle-latin"
                    | "paddle-ru"
            ),
            "unknown OCR engine"
        );
        let document = self.document()?;
        let views = document.block_views()?;
        ensure!(
            !views.is_empty(),
            "OCR requires detected or manually added regions"
        );
        let mut targets = Vec::new();
        let mut blocks = Vec::new();
        for view in views.into_iter().filter(|view| view.text.trim().is_empty()) {
            ensure!(
                view.error.is_none(),
                "region {} cannot be read: {}",
                view.index,
                view.error.as_deref().unwrap_or("")
            );
            let xyxy = view
                .xyxy
                .context("region bounds are missing")?
                .map(|v| v as i64);
            targets.push(OcrTarget {
                index: view.index,
                object_id: view.object_id,
                xyxy,
            });
            blocks.push(Block {
                block_id: format!("block-{}", view.index),
                xyxy,
                lines: view.lines.map(|lines| {
                    lines
                        .into_iter()
                        .map(|line| match line {
                            TextLine::Rectangle(rect) => Line::Rectangle(rect),
                            TextLine::Quad(quad) => Line::Quad(quad),
                        })
                        .collect()
                }),
                direction: view.direction,
                source_lang: view.source_lang,
                script: view.script,
            });
        }
        if blocks.is_empty() {
            self.message =
                "OCR skipped: all regions already have source text / ทุกพื้นที่มีต้นฉบับแล้ว".into();
            return self.update();
        }
        ensure!(
            blocks.len() <= 128,
            "OCR supports at most128 empty source regions per request; split larger pages explicitly"
        );
        let image = moxzk_qt_text_spike::page::decode_background(
            &document.project().page_image(document.page())?,
        )?;
        ensure!(
            u64::from(image.width()) * u64::from(image.height()) <= 16 * 1024 * 1024,
            "OCR page exceeds16 megapixels"
        );
        let runtime = std::env::current_exe()?
            .parent()
            .context("missing executable directory")?
            .to_path_buf();
        let dll = runtime.join("onnxruntime.dll");
        ensure!(
            dll.is_file(),
            "native ONNX Runtime is missing beside the executable"
        );
        let mut models =
            PathBuf::from(std::env::var_os("LOCALAPPDATA").context("LOCALAPPDATA is unavailable")?)
                .join("Moxzk/models/ocr");
        if engine == "manga" {
            models.push("manga-ocr-mobile-onnx");
        }
        ensure!(
            engine == "oneocr" || models.is_dir(),
            "cached OCR models are missing; install the retained models first"
        );
        let lapack_dll =
            (!matches!(engine, "manga" | "oneocr")).then(|| runtime.join("moxzk-openblas.dll"));
        let use_gpu = self.is_gpu_enabled(action);
        self.processing = Some(ProcessingJob::spawn(ProcessingInput {
            stamp: self.stamp()?,
            image: image::DynamicImage::ImageRgba8(image).to_rgb8(),
            dll,
            operation: Operation::Ocr {
                engine: engine.to_owned(),
                models,
                blocks,
                lapack_dll,
            },
            use_gpu,
        })?);
        self.processing_targets = Some(ProcessingTargets::Ocr(targets));
        if !self.test.is_null()
            && let Some(ProcessingTargets::Ocr(targets)) = &self.processing_targets
        {
            self.actions.push(json!({"action":"ocr_started","indices":targets.iter().map(|target| target.index).collect::<Vec<_>>()}));
        }
        self.detection_outcome = Value::Null;
        self.message = format!("OCR ({engine}) / กำลังอ่านข้อความ");
        self.update()
    }
    fn start_clean(&mut self, engine: &str, action: Option<&Value>) -> Result<()> {
        ensure!(!self.busy(), "wait for the current processing job");
        ensure!(matches!(engine, "lama" | "aot"), "unknown cleaner engine");
        let document = self.document()?;
        let mut blocks = Vec::new();
        for view in document.block_views()? {
            if view.text.trim().is_empty() || !renderable_translation(&view.translation)? {
                continue;
            }
            ensure!(
                view.error.is_none(),
                "region {} cannot be read: {}",
                view.index,
                view.error.as_deref().unwrap_or("")
            );
            blocks.push(moxzk_pipeline_spike::TextBlock {
                xyxy: view
                    .xyxy
                    .context("missing clean region bounds")?
                    .map(|v| v as i32),
                bubble_xyxy: view.bubble_xyxy.map(|b| b.map(|v| v as i32)),
                text_class: view.text_class,
                font_color: view.font_color,
                text: view.text,
                translation: view.translation,
            });
        }
        ensure!(
            !blocks.is_empty(),
            "Clean requires regions with source text and a renderable translation"
        );
        let underlay = moxzk_qt_text_spike::page::render_project_underlay(
            document.project(),
            document.page(),
        )?;
        ensure!(
            u64::from(underlay.image.width()) * u64::from(underlay.image.height())
                <= 16 * 1024 * 1024,
            "clean page exceeds16 megapixels"
        );
        let dll = std::env::current_exe()?
            .parent()
            .context("missing executable directory")?
            .join("onnxruntime.dll");
        let model =
            PathBuf::from(std::env::var_os("LOCALAPPDATA").context("LOCALAPPDATA is unavailable")?)
                .join("Moxzk/models/inpainting")
                .join(if engine == "lama" {
                    "lama-manga-dynamic.onnx"
                } else {
                    "aot.onnx"
                });
        ensure!(dll.is_file(), "native cleaner runtime is missing");
        let use_gpu = self.is_gpu_enabled(action);
        self.processing = Some(ProcessingJob::spawn(ProcessingInput {
            stamp: self.stamp()?,
            image: image::DynamicImage::ImageRgba8(underlay.image).to_rgb8(),
            dll,
            operation: Operation::Clean {
                engine: engine.to_owned(),
                model,
                blocks,
                config: moxzk_vision_spike::images::HDConfig::default(),
            },
            use_gpu,
        })?);
        self.processing_targets = Some(ProcessingTargets::Clean);
        self.detection_outcome = Value::Null;
        self.message = format!("Cleaning translated regions ({engine}) / กำลังลบข้อความต้นฉบับ");
        self.update()
    }
    fn poll_processing(&mut self, can_apply: bool) -> Result<()> {
        if let Some(completion) = self.processing.as_mut().and_then(ProcessingJob::poll) {
            self.processing_completion = Some(completion);
            self.processing = None;
        }
        if !can_apply {
            return Ok(());
        }
        let Some(mut completion) = self.processing_completion.take() else {
            return Ok(());
        };
        if permits_cpu_retry(
            &completion,
            self.stamp().ok().as_ref(),
            self.document.as_ref().map(DocumentPage::ordinal),
            self.batch.as_ref(),
            self.processing_targets.as_ref(),
        ) {
            let mut input = completion
                .retry_input
                .take()
                .context("missing retry input")?;
            input.use_gpu = false;
            let original = completion
                .result
                .as_ref()
                .err()
                .context("missing GPU failure")?;
            let original = format!("{original:#}");
            match ProcessingJob::spawn(input) {
                Ok(job) => {
                    self.processing = Some(job);
                    self.processing_retry_error = Some(original.clone());
                    self.message = format!(
                        "GPU processing failed; retrying this step once on CPU: {original}"
                    );
                    self.detection_outcome =
                        json!({"status":"retrying","provider":"cpu","message":self.message});
                    if !self.test.is_null() {
                        self.actions.push(json!({"action":"processing_cpu_retry","gpu_error":original,"stamp":{"page_key":completion.stamp.page_key,"revision":completion.stamp.revision,"project_epoch":completion.stamp.project_epoch}}));
                    }
                    self.update()?;
                    return Ok(());
                }
                Err(error) => {
                    completion.result = Err(error.context(format!(
                        "CPU retry could not start; original GPU failure: {original}"
                    )));
                }
            }
        }
        let targets = self
            .processing_targets
            .take()
            .context("missing processing targets")?;
        let is_ocr = matches!(&targets, ProcessingTargets::Ocr(_));
        let is_clean = matches!(&targets, ProcessingTargets::Clean);
        let is_translation = matches!(&targets, ProcessingTargets::Translation { .. });
        let is_story = matches!(&targets, ProcessingTargets::StoryRebuild);
        let is_checkpoint = matches!(&targets, ProcessingTargets::StoryCheckpoint(_));
        let is_correction = matches!(&targets, ProcessingTargets::Correction(_));
        let is_review = matches!(&targets, ProcessingTargets::Review(_));
        let name = if is_ocr {
            "OCR"
        } else if is_clean {
            "Clean"
        } else if is_translation {
            "Translation"
        } else if is_story || is_checkpoint {
            "Story memory"
        } else if is_correction {
            "Correction guideline"
        } else if is_review {
            "Translation review"
        } else {
            "Detection"
        };
        let worker_error = completion
            .result
            .as_ref()
            .err()
            .filter(|error| {
                !error.is::<moxzk_vision_spike::Cancelled>()
                    && !matches!(
                        error.downcast_ref::<moxzk_translation_spike::TranslationError>(),
                        Some(moxzk_translation_spike::TranslationError::Cancelled)
                    )
            })
            .map(|error| format!("{error:#}"));
        let status = if worker_error.is_some() {
            "failed"
        } else if completion.cancelled {
            "cancelled"
        } else if self.stamp().ok().as_ref() != Some(&completion.stamp) {
            "stale"
        } else {
            "applied"
        };
        let mut automatic_status = None;
        let result: Result<usize> = if status == "applied" {
            (|| {
                let output = completion.result?;
                let blocks = match (output, targets) {
                    (
                        ProcessingOutput::CorrectionSuggested(suggestion),
                        ProcessingTargets::Correction(job),
                    ) => {
                        self.complete_correction(job, suggestion)?;
                        return Ok(0);
                    }
                    (
                        ProcessingOutput::ReviewSuggested(proposals),
                        ProcessingTargets::Review(stamp),
                    ) => {
                        let count = proposals.len();
                        self.review.set_translation_review(stamp, proposals);
                        self.message = format!("Translation review complete: {count} proposals");
                        return Ok(count);
                    }
                    (ProcessingOutput::StoryRebuilt(result), ProcessingTargets::StoryRebuild) => {
                        return self.document_mut()?.apply_story_rebuild(&result);
                    }
                    (
                        ProcessingOutput::StoryCheckpoint(records),
                        ProcessingTargets::StoryCheckpoint(mut job),
                    ) => {
                        let count = self.document_mut()?.apply_story_checkpoint(&records)?;
                        job.committed_pages += count;
                        automatic_status = Some(self.continue_automatic_story(job));
                        return Ok(count);
                    }
                    (
                        ProcessingOutput::Translated(outcome),
                        ProcessingTargets::Translation {
                            source_lang,
                            target_lang,
                            automatic,
                        },
                    ) => {
                        let count = self.apply_translation(outcome, &source_lang, &target_lang)?;
                        if let Some(settings) = automatic {
                            automatic_status = Some(self.start_automatic_story(*settings, false));
                        }
                        return Ok(count);
                    }
                    (ProcessingOutput::Recognized(result), ProcessingTargets::Ocr(targets)) => {
                        return self.document_mut()?.apply_ocr(ocr_edits(result, targets)?);
                    }
                    (
                        ProcessingOutput::OneOcrRecognized(result),
                        ProcessingTargets::Ocr(targets),
                    ) => {
                        return self
                            .document_mut()?
                            .apply_ocr(oneocr_edits(result, targets)?);
                    }
                    (ProcessingOutput::Detected(blocks), ProcessingTargets::Detection) => blocks,
                    (ProcessingOutput::Cleaned(result), ProcessingTargets::Clean) => {
                        let mut patches = Vec::new();
                        for patch in result.patches {
                            let image = image::DynamicImage::ImageRgb8(patch.image).to_rgba8();
                            let png = export::encode(&image, "png")?;
                            ensure!(
                                moxzk_qt_text_spike::page::decode_background(&png)? == image,
                                "clean patch PNG roundtrip changed pixels"
                            );
                            patches.push(CleanPatchEdit {
                                bbox: patch.bounds.map(|v| v as i32),
                                png,
                            });
                        }
                        let count = self.document_mut()?.apply_clean_patches(patches)?;
                        if !self.test.is_null() {
                            self.actions
                                .push(json!({"action":"clean_stats","stats":result.stats}));
                        }
                        return Ok(count);
                    }
                    _ => anyhow::bail!("processing output kind changed"),
                };
                ensure!(
                    blocks.len() <= 4096,
                    "detector returned more than4096 regions"
                );
                let document = self.document()?;
                let source = page_language(document.page(), "source_lang");
                let target = page_language(document.page(), "target_lang");
                let blocks = blocks
                    .into_iter()
                    .map(|block| detection_block(block, &native_uuid()?, &source, &target))
                    .collect::<Result<Vec<_>>>()?;
                self.document_mut()?.add_detected_blocks(blocks)
            })()
        } else if let Some(error) = worker_error {
            Err(anyhow::anyhow!(error))
        } else {
            Ok(0)
        };
        let (status, count, message) = match result {
            Ok(count) => (
                status,
                count,
                match status {
                    "cancelled" if is_checkpoint => "Translation kept; automatic story memory cancelled; completed checkpoints kept".into(),
                    "stale" if is_checkpoint => "Translation kept; automatic story memory discarded: project/page changed; completed checkpoints kept".into(),
                    "cancelled" => format!("{name} cancelled"),
                    "stale" => format!("{name} discarded: project/page changed"),
                    _ if is_ocr => format!(
                        "OCR complete: {count} source blocks updated; translations and manual text preserved"
                    ),
                    _ if is_clean => format!(
                        "Clean complete: {count} image patches added; source and translations preserved"
                    ),
                    _ if is_translation => format!(
                        "Translation complete: {count} regions updated; manual translations preserved"
                    ),
                    _ if is_story => format!("Story memory rebuilt from {count} source pages"),
                    _ if is_checkpoint => format!("Translation kept; automatic story memory checkpoint committed: {count} source pages"),
                    _ if is_correction => {
                        "Review correction guideline / ตรวจทานแนวทางจากคำแก้ไข".into()
                    }
                    _ => format!(
                        "Detection complete: {count} new regions; existing regions preserved"
                    ),
                },
            ),
            Err(error) if is_checkpoint => ("failed", 0, format!("Translation kept; automatic story memory failed: {error:#}; completed checkpoints kept; pending source pages will be retried")),
            Err(error) => ("failed", 0, format!("{name} failed: {error:#}")),
        };
        let message = match automatic_status {
            Some(Ok(progress)) => format!("{message}; {progress}"),
            Some(Err(error)) => format!(
                "{message}; automatic story memory failed: {error:#}; completed translations and checkpoints kept; pending source pages will be retried"
            ),
            None => message,
        };
        let message = if let Some(error) = self.processing_retry_error.take() {
            format!("{message}; CPU retry after GPU failure: {error}")
        } else {
            message
        };
        self.message = if let Some(error) = completion.cancellation_error {
            format!("{message}; cancellation error: {error}")
        } else {
            message
        };
        self.detection_outcome = json!({"kind":if is_ocr {"ocr"} else if is_clean {"clean"} else if is_translation {"translate"} else if is_story {"story"} else if is_checkpoint {"story_checkpoint"} else if is_correction {"correction"} else {"detect"},"status":status,"count":count,"message":self.message});
        if !self.test.is_null() {
            self.actions
                .push(json!({"action":if is_ocr {"ocr_completed"} else if is_clean {"clean_completed"} else if is_translation {"translation_completed"} else if is_story {"story_completed"} else if is_checkpoint {"story_checkpoint_completed"} else if is_correction {"correction_completed"} else {"detection_completed"},"outcome":self.detection_outcome}));
        }
        if status == "applied" && self.batch.is_some() {
            if self.processing.is_some() {
                self.update()?;
            } else if let Err(error) = self.step_batch_applied() {
                self.batch = None;
                self.message = format!("Batch stopped: {error:#}");
                self.update()?;
            }
        } else {
            if self.batch.is_some() {
                self.batch = None;
            }
            self.update()?;
        }
        Ok(())
    }
    fn document(&self) -> Result<&DocumentPage> {
        self.document
            .as_ref()
            .context("open or create a project first")
    }
    fn document_mut(&mut self) -> Result<&mut DocumentPage> {
        self.document
            .as_mut()
            .context("open or create a project first")
    }
    fn frame(&self) -> Result<(Vec<u8>, ProjectRaster)> {
        let Some(document) = &self.document else {
            let background = image::RgbaImage::from_pixel(1, 1, image::Rgba([255; 4]));
            let state = json!({"text_items_state":[]});
            let (image, metadata) = moxzk_qt_text_spike::page::compose(&state, &background)?;
            let request = json!({"width":1,"height":1,"items":[],"geometry":[],
                "ordinal":-1,"page_count":0,"undo":0,"redo":0,"dirty":false,
                "revision":0,"project_epoch":self.project_epoch,
                "busy":self.busy(),"regions":[],"text_region_links":[],"patch_count":0,"detection_outcome":self.detection_outcome,
                "self_test":self.test,"status":"Open project or New from images / เปิดโปรเจคหรือสร้างจากภาพ"});
            return Ok((
                serde_json::to_vec(&request)?,
                ProjectRaster {
                    image,
                    metadata,
                    background,
                    state,
                },
            ));
        };
        let raster = render_project_page(document.project(), document.page(), true)?;
        let history = document.history_status();
        let (regions, region_error) = match document.block_views() {
            Ok(views) => (serde_json::to_value(views)?, None),
            Err(error) => (json!([]), Some(format!("{error:#}"))),
        };
        let mut text_region_links = Vec::new();
        let geometry = raster.metadata["items"]
            .as_array()
            .context("missing rendered geometry")?;
        for (i, item) in raster.state["text_items_state"]
            .as_array()
            .context("missing rendered text")?
            .iter()
            .enumerate()
        {
            let id = item["object_id"]
                .as_str()
                .context("missing rendered identity")?;
            let plain = geometry
                .get(i)
                .and_then(|v| v["plain_text"].as_str())
                .context("missing rendered plain text")?;
            text_region_links.push(match document.text_region_index(id, plain) {
                Ok(index) => json!({"id":id,"index":index,"error":null}),
                Err(error) => json!({"id":id,"index":null,"error":format!("{error:#}")}),
            });
        }
        let source_language = page_language(document.page(), "source_lang");
        let target_language = page_language(document.page(), "target_lang");
        let mut story = match document.story_context() {
            Ok(context) => {
                let terms = moxzk_translation_spike::context::parse_glossary(&context.glossary);
                json!({"rules":context.rules,"glossary":context.glossary,"notes":context.notes,"editable":true,
                    "term_count":terms.as_ref().ok().map(Vec::len),"validation":if terms.is_err(){"Invalid glossary: use source -> target and unique source terms"}else{""}})
            }
            Err(error) => json!({"editable":false,"validation":format!("{error:#}")}),
        };
        match document.automatic_story_memory() {
            Ok(memory) => {
                story["automatic_memory"] = memory.into();
                story["memory_valid"] = true.into();
            }
            Err(error) => {
                story["memory_valid"] = false.into();
                story["memory_error"] = format!("{error:#}").into();
            }
        }
        match document.auto_story_memory_enabled() {
            Ok(enabled) => {
                story["auto_enabled"] = enabled.into();
                story["auto_editable"] = true.into();
            }
            Err(error) => {
                story["auto_enabled"] = false.into();
                story["auto_editable"] = false.into();
                story["auto_error"] = format!("{error:#}").into();
            }
        }
        if should_report_memory_progress(&self.detection_outcome, &self.message) {
            story["memory_progress"] = self.message.clone().into();
        }
        let request = json!({"width":raster.image.width(),"height":raster.image.height(),
            "correction":self.correction_frame(&raster)?,
            "review":self.review.frame_data(),
            "story":story,
            "batch": self.batch.as_ref().map(|b| b.frame_data()).unwrap_or(Value::Null),
            "source_lang":if source_language.is_empty(){"Auto"}else{&source_language},
            "target_lang":if target_language.is_empty(){"Thai"}else{&target_language},
            "revision":document.revision(),"project_epoch":self.project_epoch,
            "busy":self.busy(),"regions":regions,"region_error":region_error,"text_region_links":text_region_links,"patch_count":raster.state["patches"].as_array().map_or(0,Vec::len),"detection_outcome":self.detection_outcome,
            "items":raster.state["text_items_state"],"geometry":raster.metadata["items"],
            "ordinal":document.ordinal(),"page_count":document.page_count(),
            "undo":history.undo,"redo":history.redo,"dirty":document.revision()!=self.saved_revision,
            "self_test":self.test,"status":format!("{} | page {} / {} | {} touched page snapshots | {} evicted undo entries",self.message,document.ordinal()+1,document.page_count(),history.dirty_pages,history.evicted)});
        Ok((serde_json::to_vec(&request)?, raster))
    }
    fn update(&self) -> Result<()> {
        let (json, raster) = self.frame()?;
        // SAFETY: synchronous main-thread ABI copies live JSON and RGBA; no pointer survives.
        let status = unsafe {
            moxzk_editor_update(
                json.as_ptr(),
                json.len(),
                raster.image.as_ptr(),
                raster.image.as_raw().len(),
            )
        };
        ensure!(status == 0, "native editor update failed {status}");
        Ok(())
    }
    fn model_status(&mut self, mut status: Value) -> Result<()> {
        status["request_id"] = self.model_request_id.into();
        if !self.test.is_null() && status["busy"] == false {
            self.actions
                .push(json!({"action":"models_completed","outcome":status}));
        }
        let bytes = serde_json::to_vec(&status)?;
        // SAFETY: synchronous UI-thread call copies the bounded credential-free status.
        ensure!(
            unsafe { moxzk_editor_models(bytes.as_ptr(), bytes.len()) } == 0,
            "native model status update failed"
        );
        Ok(())
    }
    fn model_action(&mut self, action: &Value) -> Result<()> {
        use model_job::ModelOutput;
        use moxzk_translation_spike::TranslationError;
        let kind = action["action"].as_str().context("missing model action")?;
        if kind == "models_poll" {
            if let Some(progress) = self
                .model_job
                .as_ref()
                .and_then(model_job::ModelJob::progress)
                && !self.model_cancelled
            {
                self.model_status(json!({"busy":true,"status":"pulling","message":"Pulling model…","completed":progress.completed,"total":progress.total}))?;
            }
            if let Some(result) = self.model_job.as_mut().and_then(model_job::ModelJob::poll) {
                self.model_job = None;
                let status = if self.model_cancelled {
                    json!({"busy":false,"status":"cancelled","message":"Model request cancelled"})
                } else {
                    match result {
                        Ok(ModelOutput::Catalog(catalog)) => {
                            json!({"busy":false,"status":"ready","models":catalog.models,"capabilities":catalog.capabilities,"selected_model":catalog.selected_model})
                        }
                        Ok(ModelOutput::Pulled(catalog)) => {
                            json!({"busy":false,"status":"pulled","message":"Model pull completed","models":catalog.models,"capabilities":catalog.capabilities,"selected_model":catalog.selected_model})
                        }
                        Err(error) => {
                            let message = error
                                .downcast_ref::<TranslationError>()
                                .map_or("Ollama model request failed".into(), ToString::to_string);
                            json!({"busy":false,"status":"failed","message":message})
                        }
                    }
                };
                self.model_status(status)?;
            }
            return Ok(());
        }
        let request_id = action["request_id"]
            .as_u64()
            .context("invalid model request identity")?;
        ensure!(
            (1..=9_007_199_254_740_991).contains(&request_id),
            "invalid model request identity"
        );
        ensure!(
            request_id > self.model_request_id,
            "stale model request identity"
        );
        self.model_request_id = request_id;
        if let Some(job) = &self.model_job {
            job.cancel();
            self.model_cancelled = true;
            return self.model_status(
                json!({"busy":true,"status":"cancelling","message":"Cancelling model request…"}),
            );
        }
        if kind == "models_cancel" {
            return self.model_status(
                json!({"busy":false,"status":"cancelled","message":"Model request cancelled"}),
            );
        }
        let config = serde_json::from_value::<moxzk_translation_spike::OllamaConfig>(
            action["config"].clone(),
        );
        let job = config
            .map_err(|_| anyhow::anyhow!("Invalid Ollama model configuration"))
            .and_then(|config| model_job::ModelJob::spawn(config, kind == "models_pull"));
        match job {
            Ok(job)=>{
                self.model_cancelled=false;
                self.model_job=Some(job);
                self.model_status(json!({"busy":true,"status":if kind=="models_pull" {"pulling"} else {"loading"},"message":"Connecting to Ollama…"}))
            }
            Err(_)=>self.model_status(json!({"busy":false,"status":"failed","message":"Invalid Ollama model configuration or unavailable worker"})),
        }
    }
    fn act(&mut self, action: &Value) -> Result<()> {
        let kind = action["action"].as_str().context("missing editor action")?;
        let id = || {
            action["id"]
                .as_str()
                .context("missing text object identity")
        };
        let path = || {
            action["path"]
                .as_str()
                .map(Path::new)
                .context("missing output path")
        };
        let optional_text = |name: &str| {
            action
                .get(name)
                .filter(|v| !v.is_null())
                .map(|v| v.as_str().with_context(|| format!("{name} must be text")))
                .transpose()
        };
        match kind {
            "preview_text" => {
                let document = self.document()?;
                ensure!(
                    action["project_epoch"].as_u64() == Some(self.project_epoch)
                        && action["revision"].as_u64() == Some(document.revision())
                        && action["ordinal"].as_u64() == Some(document.ordinal() as u64),
                    "stale text preview request"
                );
                let raster = moxzk_qt_text_spike::page::render_project_without_text_item(
                    document.project(),
                    document.page(),
                    id()?,
                )?;
                // SAFETY: synchronous main-thread ABI copies the live RGBA buffer; no pointer survives.
                let status = unsafe {
                    moxzk_editor_preview(
                        raster.image.as_ptr(),
                        raster.image.as_raw().len(),
                        i32::try_from(raster.image.width())?,
                        i32::try_from(raster.image.height())?,
                    )
                };
                ensure!(status == 0, "native editor preview failed {status}");
                return Ok(());
            }
            "correction_suggest" | "correction_accept" | "correction_cancel" => {
                return self.correction_action(kind, action);
            }
            "review_translations" => return self.start_review_translations(action),
            "apply_review_proposals" => {
                let epoch = self.project_epoch;
                let document = self.document.as_mut().context("document not open")?;
                let count = self
                    .review
                    .apply_approved_proposals(document, epoch, action)?;
                self.message = format!("Applied {count} translation review proposals");
                if !self.test.is_null() {
                    self.actions.push(action.clone());
                }
                return self.update();
            }
            "cancel_review_proposals" => {
                self.review.clear_translation_review();
                self.message = "Translation review proposals discarded".into();
                return self.update();
            }
            "ocr_review" => return self.start_ocr_review(action),
            "cancel_ocr_review" => {
                self.review.clear_ocr_review();
                self.message = "OCR review discarded".into();
                return self.update();
            }
            "story_context" => {
                let context: moxzk_document_spike::StoryContext =
                    serde_json::from_value(action["context"].clone())
                        .context("Invalid story context")?;
                self.document_mut()?.edit_story_context(&context)?;
            }
            "story_rebuild" => return self.start_story_rebuild(action),
            "story_auto" => {
                ensure!(!self.busy(), "Wait for the current processing job");
                let enabled = action["enabled"]
                    .as_bool()
                    .context("Automatic story memory toggle must be boolean")?;
                self.document_mut()?
                    .edit_auto_story_memory_enabled(enabled)?;
                self.message = if enabled { "Automatic story memory enabled; source checkpoints follow full-page translation" } else { "Automatic story memory is off" }.into();
            }
            "story_clear" => {
                ensure!(!self.busy(), "wait for the current processing job");
                let count = self.document_mut()?.clear_story_memory()?;
                self.message = format!("Story memory cleared on {count} pages");
                if !self.test.is_null() {
                    self.actions.push(action.clone());
                }
                return self.update();
            }
            "search_query" | "search_navigate" | "search_replace" | "search_replace_all" => {
                return self.search_action(action);
            }
            // Model configurations also carry keys; never copy requests into action traces.
            "models_refresh" | "models_pull" | "models_cancel" | "models_poll" => {
                return self.model_action(action);
            }
            "languages" => {
                let source = action["source_lang"]
                    .as_str()
                    .context("missing source language")?;
                let target = action["target_lang"]
                    .as_str()
                    .context("missing target language")?;
                let all = action["all_pages"]
                    .as_bool()
                    .context("missing language scope")?;
                let count = self.document_mut()?.set_languages(source, target, all)?;
                self.message = format!("Languages updated on {count} pages");
                if !self.test.is_null() {
                    self.actions.push(action.clone());
                }
                return self.update();
            }
            // Configurations can contain keys; never append this action to self-test traces.
            "translate" => return self.start_translation(action),
            "detect" => return self.start_detection(Some(action)),
            "clean" => {
                return self.start_clean(
                    action["engine"]
                        .as_str()
                        .context("missing cleaner engine")?,
                    Some(action),
                );
            }
            "ocr" => {
                return self.start_ocr(
                    action["engine"].as_str().context("missing OCR engine")?,
                    Some(action),
                );
            }
            "poll" => return self.poll_processing(action["can_apply"].as_bool() == Some(true)),
            "start_batch" => return self.start_batch(action),
            "cancel_batch" => {
                self.cancel_batch()?;
                return self.update();
            }
            "cancel" => {
                if let Some(job) = &mut self.processing {
                    job.cancel()?;
                }
                if let Some(completion) = &mut self.processing_completion {
                    completion.cancelled = true;
                }
                self.batch = None;
                self.message = "Cancel requested; waiting for worker completion".into();
                return self.update();
            }
            "add_text" => {
                let raster =
                    render_project_page(self.document()?.project(), self.document()?.page(), true)?;
                ensure!(
                    raster.state["text_items_state"]
                        .as_array()
                        .context("missing text objects")?
                        .len()
                        < 4096,
                    "page text object limit reached"
                );
                let mut item = action["item"].clone();
                ensure!(
                    item.is_object() && item["text"].as_str() == Some(""),
                    "manual text must start as an empty item"
                );
                let bounds = action["bounds"]
                    .as_array()
                    .context("missing manual text bounds")?;
                ensure!(
                    bounds.len() == 4,
                    "manual text bounds need four coordinates"
                );
                let bounds = bounds
                    .iter()
                    .map(|v| {
                        v.as_u64()
                            .filter(|n| *n <= 16384)
                            .context("invalid manual bounds")
                    })
                    .collect::<Result<Vec<_>>>()?;
                ensure!(
                    bounds[0] < bounds[2]
                        && bounds[1] < bounds[3]
                        && bounds[2] <= u64::from(raster.image.width())
                        && bounds[3] <= u64::from(raster.image.height()),
                    "manual bounds outside page"
                );
                let position = item["position"]
                    .as_array()
                    .context("missing manual position")?;
                ensure!(
                    position.len() == 2
                        && position[0].as_f64() == Some(bounds[0] as f64)
                        && position[1].as_f64() == Some(bounds[1] as f64)
                        && item["width"].as_f64() == Some((bounds[2] - bounds[0]) as f64),
                    "manual item and block geometry differ"
                );
                moxzk_qt_text_spike::page::compose(
                    &json!({"text_items_state":[item.clone()]}),
                    &raster.background,
                )?;
                for (key, kind) in [
                    ("position", "tuple"),
                    ("transform_origin", "tuple"),
                    ("alignment", "alignmentflag"),
                    ("direction", "layoutflag"),
                    ("text_color", "qcolor"),
                ] {
                    let value = item[key].take();
                    item[key] = json!({"type":kind,"data":value});
                }
                if let Some(s) = item["outline_color"].as_str() {
                    item["outline_color"] = json!({"type":"qcolor","data":s});
                }
                let block = moxzk_document_spike::new_text_block(
                    item["object_id"]
                        .as_str()
                        .context("missing manual identity")?,
                    [
                        bounds[0] as i32,
                        bounds[1] as i32,
                        bounds[2] as i32,
                        bounds[3] as i32,
                    ],
                    "",
                    "",
                )?;
                self.document_mut()?
                    .add_manual_text(stored(&item)?, block)?;
            }
            "remove_text" => self
                .document_mut()?
                .remove_text(id()?, action["previous_plain_text"].as_str())?,
            "edit_region_text" => {
                self.document_mut()?.edit_region_text(
                    usize::try_from(action["index"].as_u64().context("missing region index")?)?,
                    action["expected_object_id"]
                        .as_str()
                        .context("missing region identity")?,
                    optional_text("source_text")?,
                    optional_text("translation")?,
                )?;
            }
            "import" => {
                let sources = action["images"]
                    .as_array()
                    .context("missing raster selection")?
                    .iter()
                    .map(|value| {
                        value
                            .as_str()
                            .map(PathBuf::from)
                            .context("invalid raster path")
                    })
                    .collect::<Result<Vec<_>>>()?;
                moxzk_storage_spike::create_project_from_rasters(
                    path()?,
                    &sources,
                    "Auto",
                    "Thai",
                    |bytes| {
                        let image = moxzk_qt_text_spike::page::decode_background(bytes)?;
                        Ok(image.dimensions())
                    },
                )?;
                let document = DocumentPage::open(path()?, 0)?;
                render_project_page(document.project(), document.page(), true)?;
                self.saved_revision = document.revision();
                self.document = Some(document);
                self.correction = correction::State::default();
                self.review = review::State::default();
                self.project_epoch = self
                    .project_epoch
                    .checked_add(1)
                    .context("project epoch exhausted")?;
            }
            "open" => {
                let next = DocumentPage::open(path()?, 0)?;
                // Validate compositing before dropping current unsaved edits.
                render_project_page(next.project(), next.page(), true)?;
                self.saved_revision = next.revision();
                self.document = Some(next);
                self.correction = correction::State::default();
                self.review = review::State::default();
                self.project_epoch = self
                    .project_epoch
                    .checked_add(1)
                    .context("project epoch exhausted")?;
            }
            "page" => {
                self.review.clear_translation_review();
                self.review.clear_ocr_review();
                self.document_mut()?.navigate(
                    action["ordinal"].as_u64().context("invalid page ordinal")? as usize,
                )?;
            }
            "format" => {
                let raster =
                    render_project_page(self.document()?.project(), self.document()?.page(), true)?;
                let item = raster.state["text_items_state"]
                    .as_array()
                    .context("missing text objects")?
                    .iter()
                    .find(|item| item["object_id"].as_str() == Some(id().unwrap_or("")))
                    .context("missing formatted object")?;
                let mut formatted = moxzk_qt_text_spike::format::apply_format_json(&json!({
                    "item":item,"changes":action["changes"],"selection_utf16":action["selection_utf16"]
                }))?;
                if action["changes"]
                    .as_array()
                    .is_some_and(|changes| changes.iter().any(|change| change["kind"] == "font"))
                {
                    formatted["font_manual"] = true.into();
                }
                moxzk_qt_text_spike::page::compose(
                    &json!({"text_items_state":[formatted]}),
                    &raster.background,
                )?;
                let fields = [
                    "font_family",
                    "font_size",
                    "bold",
                    "italic",
                    "underline",
                    "text_color",
                    "line_spacing",
                    "alignment",
                    "direction",
                    "font_manual",
                    "outline",
                    "outline_color",
                    "outline_width",
                ]
                .into_iter()
                .filter(|key| formatted[*key] != item[*key])
                .map(|key| (key.to_string(), formatted[key].clone()))
                .collect();
                self.document_mut()?.edit_formatted(
                    id()?,
                    &fields,
                    formatted["text"]
                        .as_str()
                        .context("formatter returned no text")?,
                    stored_outlines(&formatted["selection_outlines"])?,
                )?;
            }
            "edit" => {
                let fields: BTreeMap<String, Value> =
                    serde_json::from_value(action["fields"].clone())?;
                let raster =
                    render_project_page(self.document()?.project(), self.document()?.page(), true)?;
                let mut item = raster.state["text_items_state"]
                    .as_array()
                    .context("missing text objects")?
                    .iter()
                    .find(|v| v["object_id"].as_str() == Some(id().unwrap_or("")))
                    .context("missing edited object")?
                    .clone();
                for (key, value) in &fields {
                    item[key] = value.clone();
                }
                if action["text"].is_string() {
                    item["text"] = action["text"].clone();
                    item["selection_outlines"] = action["selection_outlines"].clone();
                }
                let (_, validated) = moxzk_qt_text_spike::page::compose(
                    &json!({"text_items_state":[item]}),
                    &raster.background,
                )?;
                if let Some(text) = action["text"].as_str() {
                    let outlines = stored_outlines(&action["selection_outlines"])?;
                    let plain_text = optional_text("plain_text")?;
                    let source_text = optional_text("source_text")?;
                    let correction_capture =
                        self.capture_correction_baseline(&raster, id()?, plain_text)?;
                    if let Some(plain) = plain_text {
                        ensure!(
                            validated["items"][0]["plain_text"].as_str() == Some(plain),
                            "rendered HTML and supplied translation differ"
                        );
                    }
                    ensure!(
                        plain_text.is_some() || source_text.is_some(),
                        "text edit needs source or translation content"
                    );
                    self.document_mut()?.edit_text(
                        id()?,
                        &fields,
                        TextContentEdit {
                            html: text,
                            plain_text,
                            source_text,
                            selection_outlines: outlines,
                        },
                        action["previous_plain_text"].as_str(),
                    )?;
                    self.commit_correction_baseline(correction_capture)?;
                } else {
                    ensure!(
                        optional_text("source_text")?.is_none(),
                        "source edit needs original rendered content"
                    );
                    self.document_mut()?.edit(
                        id()?,
                        &fields,
                        action["previous_plain_text"].as_str(),
                    )?;
                }
            }
            "move" => {
                let raster =
                    render_project_page(self.document()?.project(), self.document()?.page(), true)?;
                let item = raster.state["text_items_state"]
                    .as_array()
                    .context("missing rendered objects")?
                    .iter()
                    .find(|v| v["object_id"].as_str() == Some(id().unwrap_or("")))
                    .context("missing moved object")?;
                let position = item["position"]
                    .as_array()
                    .context("invalid saved position")?;
                let delta = action["delta"]
                    .as_array()
                    .context("invalid movement delta")?;
                ensure!(
                    position.len() == 2 && delta.len() == 2,
                    "movement needs pairs"
                );
                self.document_mut()?.edit(
                    id()?,
                    &BTreeMap::from([(
                        "position".into(),
                        json!([
                            position[0].as_f64().context("invalid x")?
                                + delta[0].as_f64().context("invalid dx")?,
                            position[1].as_f64().context("invalid y")?
                                + delta[1].as_f64().context("invalid dy")?
                        ]),
                    )]),
                    action["previous_plain_text"].as_str(),
                )?;
            }
            "undo" => self.document_mut()?.undo()?,
            "redo" => self.document_mut()?.redo()?,
            "save" => {
                self.document()?.save_copy_v3(path()?, true)?;
                self.saved_revision = self.document()?.revision();
            }
            "export_image" | "export_zip" => {
                // Shared exporters consume immutable projects; a temporary full snapshot includes every dirty page.
                let temp = tempfile::tempdir()?;
                let snapshot = temp.path().join("export.mxpr");
                self.document()?.save_copy(&snapshot)?;
                let project = moxzk_storage_spike::Project::open(&snapshot)?;
                if kind == "export_image" {
                    export::image(&project, self.document()?.ordinal(), path()?)?;
                } else {
                    let selected = action["pages"]
                        .as_array()
                        .context("missing export selection")?
                        .iter()
                        .map(|v| {
                            v.as_u64()
                                .map(|v| v as usize)
                                .context("invalid export page")
                        })
                        .collect::<Result<Vec<_>>>()?;
                    let progress = |current, total| -> Result<()> {
                        // SAFETY: synchronous dialog update on the main GUI thread during export.
                        if unsafe { moxzk_editor_export_progress(current, total) } != 0 {
                            anyhow::bail!("export cancelled");
                        }
                        Ok(())
                    };
                    let pages = export::edited_pages_with_progress(
                        &project,
                        &selected,
                        |current, total| progress(current, total * 2),
                    )?;
                    ensure!(
                        !pages.is_empty(),
                        "No edited images in the selected pages / ไม่มีภาพที่แก้ไขในหน้าที่เลือก"
                    );
                    if !self.test.is_null() {
                        self.actions.push(
                            json!({"action":"export_zip_pages","path":path()?,"ordinals":pages}),
                        );
                    }
                    export::archive_with_progress(&project, &pages, path()?, |current, total| {
                        progress(
                            selected.len() + current * selected.len() / total,
                            selected.len() * 2,
                        )
                    })?;
                }
            }
            _ => anyhow::bail!("unsupported editor action {kind}"),
        }
        self.message = format!("{kind} complete");
        if matches!(kind, "open" | "import") {
            self.translation_service = translation_job::TranslationService::default();
        }
        if !self.test.is_null() {
            self.actions.push(action.clone());
        }
        self.update()
    }
}
extern "C" fn callback(context: *mut c_void, bytes: *const u8, length: usize) -> i32 {
    // SAFETY: run retains this exclusive main-thread App for the synchronous UI loop;
    // native actions cannot nest, and bytes are live for the callback duration.
    let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| -> Result<()> {
        ensure!(
            !context.is_null() && !bytes.is_null() && length <= 8 * 1024 * 1024,
            "invalid native action buffer"
        );
        let app = unsafe { &mut *context.cast::<App>() };
        let bytes = unsafe { std::slice::from_raw_parts(bytes, length) };
        app.act(&serde_json::from_slice(bytes)?)
    }));
    match result {
        Ok(Ok(())) => 0,
        error => {
            let message = match error {
                Ok(Err(error)) => format!("{error:#}"),
                _ => "native action panicked; no further action applied".into(),
            };
            eprintln!("{message}");
            // SAFETY: synchronous status copies bounded UTF-8, without keeping a pointer.
            unsafe { moxzk_editor_status(message.as_ptr(), message.len()) };
            1
        }
    }
}
fn main() -> Result<()> {
    let _native = NativeSession;
    let args: Vec<_> = std::env::args().collect();
    ensure!(
        args.len() == 1
            || args.len() == 2
            || (args.len() == 4
                && matches!(
                    args[1].as_str(),
                    "--self-test"
                        | "--self-test-import"
                        | "--self-test-detect"
                        | "--self-test-ocr"
                        | "--self-test-ocr-paddle"
                        | "--self-test-ocr-oneocr"
                        | "--self-test-clean"
                        | "--self-test-clean-aot"
                        | "--self-test-content"
                        | "--self-test-translate"
                        | "--self-test-translate-live"
                        | "--self-test-languages"
                        | "--self-test-settings"
                        | "--self-test-models"
                        | "--self-test-images"
                        | "--self-test-images-live"
                        | "--self-test-search"
                        | "--self-test-story"
                        | "--self-test-story-memory"
                        | "--self-test-story-incremental"
                        | "--self-test-correction"
                        | "--self-test-batch"
                        | "--self-test-chapter"
                        | "--self-test-chapter-live"
                        | "--self-test-canvas"
                )),
        "usage: moxzk-native-app [READ_ONLY.mxpr] | --self-test READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-import INPUT_IMAGE NEW_OUTPUT_DIRECTORY | --self-test-detect INPUT_IMAGE NEW_OUTPUT_DIRECTORY | --self-test-ocr INPUT_IMAGE NEW_OUTPUT_DIRECTORY | --self-test-ocr-paddle INPUT_IMAGE NEW_OUTPUT_DIRECTORY | --self-test-ocr-oneocr INPUT_IMAGE NEW_OUTPUT_DIRECTORY | --self-test-clean READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-clean-aot READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-content READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-translate READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-translate-live READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-languages READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-settings READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-models READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-images READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-batch READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY | --self-test-canvas READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY"
    );
    let hidden = args.len() == 4;
    let canvas_test = hidden && args[1] == "--self-test-canvas";
    let batch_test = hidden && args[1] == "--self-test-batch";
    let chapter_test = hidden
        && matches!(
            args[1].as_str(),
            "--self-test-chapter" | "--self-test-chapter-live"
        );
    let chapter = if chapter_test {
        let manifest = Path::new(&args[2]).canonicalize()?;
        ensure!(
            manifest.starts_with(
                Path::new(env!("CARGO_MANIFEST_DIR"))
                    .join("../../build")
                    .canonicalize()?
            ),
            "chapter manifest must be under build"
        );
        ensure!(
            std::fs::metadata(&manifest)?.len() <= 1024 * 1024,
            "chapter manifest exceeds1MiB"
        );
        let value: Value = serde_json::from_slice(&std::fs::read(manifest)?)?;
        let images = value["images"]
            .as_array()
            .context("chapter images missing")?;
        ensure!(
            !images.is_empty() && images.len() <= 500,
            "invalid chapter image count"
        );
        ensure!(
            value["provider"] == "Ollama" && value["model"] == "gemma4:31b-cloud",
            "chapter model must be Ollama gemma4:31b-cloud"
        );
        Some(value)
    } else {
        None
    };
    let language_test = hidden && args[1] == "--self-test-languages";
    let settings_test = hidden && args[1] == "--self-test-settings";
    let models_test = hidden && args[1] == "--self-test-models";
    let story_memory_test = hidden && args[1] == "--self-test-story-memory";
    let story_incremental_test = hidden && args[1] == "--self-test-story-incremental";
    let correction_test = hidden && args[1] == "--self-test-correction";
    let images_test = hidden
        && matches!(
            args[1].as_str(),
            "--self-test-images" | "--self-test-images-live"
        );
    let translation_test = hidden
        && matches!(
            args[1].as_str(),
            "--self-test-translate"
                | "--self-test-translate-live"
                | "--self-test-settings"
                | "--self-test-models"
                | "--self-test-images"
                | "--self-test-images-live"
                | "--self-test-story"
        );
    let clean_test = hidden
        && matches!(
            args[1].as_str(),
            "--self-test-clean" | "--self-test-clean-aot"
        );
    let detection_test = hidden && args[1] == "--self-test-detect";
    let ocr_test = hidden
        && matches!(
            args[1].as_str(),
            "--self-test-ocr" | "--self-test-ocr-paddle" | "--self-test-ocr-oneocr"
        );
    let import_test =
        hidden && (args[1] == "--self-test-import" || detection_test || ocr_test || chapter_test);
    let document = if args.len() == 1 || import_test {
        None
    } else {
        Some(DocumentPage::open(
            Path::new(if hidden { &args[2] } else { &args[1] }),
            0,
        )?)
    };
    let mut app = App {
        correction: correction::State::default(),
        review: review::State::default(),
        search_session: None,
        search_generation: 0,
        document,
        test: Value::Null,
        message: "Native manual editor".into(),
        actions: vec![],
        saved_revision: 0,
        project_epoch: 0,
        processing: None,
        processing_completion: None,
        processing_targets: None,
        processing_retry_error: None,
        detection_outcome: Value::Null,
        translation_service: translation_job::TranslationService::default(),
        model_job: None,
        model_request_id: 0,
        model_cancelled: false,
        batch: None,
    };
    let output: Option<PathBuf> = if hidden {
        let dir = PathBuf::from(&args[3]);
        ensure!(!dir.exists(), "selftest output already exists");
        std::fs::create_dir_all(&dir)?;
        app.test = json!({"save":dir.join("edited.mxpr"),"image":dir.join("edited.png"),"zip":dir.join("selected.zip"),"snapshot":dir.join("editor.png")});
        if settings_test {
            app.test["settings"] = true.into();
        }
        if models_test {
            app.test["models"] = true.into();
        }
        if images_test {
            app.test["images"] = true.into();
        }
        if args[1] == "--self-test-search" {
            app.test["search"] = true.into();
        }
        if args[1] == "--self-test-story" {
            app.test["story"] = true.into();
        }
        if story_memory_test {
            app.test["story_memory"] = true.into();
        }
        if story_incremental_test {
            app.test["story_incremental"] = true.into();
        }
        if correction_test {
            app.test["correction"] = true.into();
        }
        if batch_test {
            app.test["batch"] = true.into();
        }
        if canvas_test {
            app.test["canvas"] = true.into();
        }
        if translation_test
            || language_test
            || story_memory_test
            || story_incremental_test
            || correction_test
            || batch_test
            || chapter_test
        {
            let live = matches!(
                args[1].as_str(),
                "--self-test-translate-live"
                    | "--self-test-images-live"
                    | "--self-test-chapter-live"
            );
            let config = if live {
                // Hidden proof may observe the exact request through a loopback-only Ollama proxy.
                if let Ok(port) = std::env::var("MOXZK_TRANSLATION_TEST_PORT") {
                    let port = port
                        .parse::<u16>()
                        .context("invalid live proof proxy port")?;
                    ensure!(port != 0, "invalid live proof proxy port");
                    json!({"provider":"Ollama","config":{"mode":"remote","host":format!("http://127.0.0.1:{port}"),"model":"gemma4:31b-cloud","api_key":null,"timeout_seconds":120}})
                } else {
                    json!({"provider":"Ollama","config":{"mode":"local","host":"http://localhost:11434","model":"gemma4:31b-cloud","api_key":null,"timeout_seconds":120}})
                }
            } else {
                let port = std::env::var("MOXZK_TRANSLATION_TEST_PORT")
                    .context("set loopback fixture port")?
                    .parse::<u16>()
                    .context("invalid loopback fixture port")?;
                ensure!(port != 0, "invalid loopback fixture port");
                if images_test {
                    json!({"provider":"Ollama","config":{"mode":"remote","host":format!("http://127.0.0.1:{port}"),"model":"fixture","api_key":null,"timeout_seconds":5}})
                } else {
                    json!({"provider":"Custom","config":{"api_url":format!("http://127.0.0.1:{port}/v1"),"model":"fixture","api_key":"","timeout_seconds":5}})
                }
            };
            app.test[if language_test {
                "languages"
            } else if batch_test {
                "batch"
            } else if chapter_test {
                "chapter"
            } else {
                "translation"
            }] = true.into();
            app.test["translation_live"] = live.into();
            app.test["translation_request"] = json!({"action":"translate","config":config,"source_lang":"English","target_lang":"Thai"});
        }
        if import_test {
            app.test["import"] =
                json!({"action":"import","images":[args[2]],"path":dir.join("imported.mxpr")});
        }
        if let Some(chapter) = &chapter {
            app.test["import"] = json!({"action":"import", "images":chapter["images"], "path":dir.join("imported.mxpr")});
            app.test["chapter_pages"] = chapter["images"]
                .as_array()
                .context("chapter images")?
                .len()
                .into();
            app.test["chapter_source_lang"] = chapter["source_lang"].clone();
            app.test["chapter_target_lang"] = chapter["target_lang"].clone();
        }
        if detection_test {
            app.test["detection"] = true.into();
        }
        if clean_test {
            app.test["clean"] = true.into();
            app.test["clean_engine"] = if args[1] == "--self-test-clean-aot" {
                "aot"
            } else {
                "lama"
            }
            .into();
        }
        if args[1] == "--self-test-content" {
            app.test["content"] = true.into();
        }
        if ocr_test {
            app.test["ocr"] = true.into();
            app.test["ocr_engine"] = if args[1] == "--self-test-ocr-paddle" {
                "paddle-en"
            } else if args[1] == "--self-test-ocr-oneocr" {
                "oneocr"
            } else {
                "manga"
            }
            .into();
        }
        Some(dir)
    } else {
        None
    };
    let (json, raster) = app.frame()?;
    if hidden && args[1] == "--self-test-search" {
        let checks = search_checks::run()?;
        std::fs::write(
            output
                .as_ref()
                .context("missing search proof output")?
                .join("search-cases.json"),
            serde_json::to_vec_pretty(&checks)?,
        )?;
    }
    // SAFETY: stack App and initial buffers outlive the synchronous main-thread UI loop.
    let status = unsafe {
        moxzk_editor_run(
            json.as_ptr(),
            json.len(),
            raster.image.as_ptr(),
            raster.image.as_raw().len(),
            callback,
            (&mut app as *mut App).cast(),
            i32::from(hidden),
        )
    };
    ensure!(status == 0, "native editor failed {status}");
    if let Some(output) = output {
        let uniform = image::RgbaImage::from_pixel(64, 64, image::Rgba([255; 4]));
        let png = export::encode(&uniform, "png")?;
        ensure!(
            png.len() < 1024,
            "uniform PNG patch was stored without useful compression"
        );
        ensure!(
            moxzk_qt_text_spike::page::decode_background(&png)? == uniform,
            "PNG patch pixels changed"
        );
        let saved = moxzk_storage_spike::Project::open(&output.join("edited.mxpr"))?;
        let reopened = render_project_page(&saved, &saved.page(0)?, true)?;
        let expected =
            render_project_page(app.document()?.project(), app.document()?.page(), true)?;
        ensure!(
            reopened.image == expected.image,
            "save/reopen rendered pixels changed"
        );
        ensure!(
            export::encode(&expected.image, "png")? == std::fs::read(output.join("edited.png"))?,
            "export pixels differ from editor compositor"
        );
        let mut chapter_evidence = json!({});
        if chapter_test {
            ensure!(
                saved.inspect()?.pages == app.document()?.page_count(),
                "chapter page count changed"
            );
            let manual: Value =
                serde_json::from_slice(&std::fs::read(output.join("manual-edit.json"))?)?;
            let manual_ordinal =
                manual["ordinal"].as_u64().context("manual edit ordinal")? as usize;
            for ordinal in 0..app.document()?.page_count() {
                let current = app.document()?.page_snapshot(ordinal)?;
                let original = render_project_page(app.document()?.project(), &current, true)?;
                let reopened = render_project_page(&saved, &saved.page(ordinal)?, true)?;
                ensure!(
                    original.image == reopened.image,
                    "chapter saved pixels differ on page{}",
                    ordinal + 1
                );
                if ordinal == manual_ordinal {
                    let index = reopened.state["text_items_state"]
                        .as_array()
                        .context("saved items")?
                        .iter()
                        .position(|item| item["object_id"] == manual["object_id"])
                        .context("manual item missing")?;
                    ensure!(
                        reopened.metadata["items"][index]["plain_text"] == manual["plain_text"],
                        "saved manual translation changed"
                    );
                }
            }
            let checkpoints: Vec<_> = app
                .actions
                .iter()
                .filter(|action| {
                    action["action"] == "story_checkpoint_completed"
                        && action["outcome"]["status"] == "applied"
                })
                .collect();
            let source_pages: u64 = checkpoints
                .iter()
                .filter_map(|action| action["outcome"]["count"].as_u64())
                .sum();
            chapter_evidence = json!({"chapter":true,"chapter_pages":app.document()?.page_count(),"all_page_save_reopen_pixel_equal":true,"manual_edit_save_reopen_preserved":true,"manual_edit":manual,"story_checkpoint_count":checkpoints.len(),"story_source_pages":source_pages,"story_tail_flushed":true});
        }
        let mut evidence = json!({"actions":app.actions,"history":app.document()?.history_status(),"startup_import":import_test,"content_test":args[1]=="--self-test-content","canvas_test":canvas_test,"save_reopen_pixel_equal":true,"export_equal":true,"visible_window":false,"physical_ime":"not tested"});
        evidence.as_object_mut().context("result object")?.extend(
            chapter_evidence
                .as_object()
                .context("chapter object")?
                .clone(),
        );
        std::fs::write(
            output.join("result.json"),
            serde_json::to_vec_pretty(&evidence)?,
        )?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn oneocr_source_edits_replace_line_metadata_and_guard_identity() -> Result<()> {
        let result = vec![oneocr_job::BlockResult {
            block_id: "block-3".into(),
            xyxy: [1, 2, 30, 40],
            text: "สวัสดี\nNext line 😀".into(),
        }];
        let targets = vec![OcrTarget {
            index: 3,
            object_id: "owner-region".into(),
            xyxy: [1, 2, 30, 40],
        }];
        let edits = oneocr_edits(result, targets)?;
        assert_eq!(edits[0].expected_object_id, "owner-region");
        assert_eq!(edits[0].text, "สวัสดี\nNext line 😀");
        assert_eq!(
            edits[0].texts,
            Some(vec!["สวัสดี".into(), "Next line 😀".into()])
        );
        assert!(edits[0].skipped_small_texts.is_none());
        let result = vec![oneocr_job::BlockResult {
            block_id: "block-4".into(),
            xyxy: [1, 2, 30, 40],
            text: "different identity".into(),
        }];
        assert!(
            oneocr_edits(
                result,
                vec![OcrTarget {
                    index: 3,
                    object_id: "owner-region".into(),
                    xyxy: [1, 2, 30, 40]
                }]
            )
            .is_err()
        );
        Ok(())
    }
    #[test]
    fn story_rebuild_without_source_keeps_document_and_starts_no_worker() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let image = directory.path().join("page.png");
        std::fs::write(&image, b"\x89PNG\r\n\x1a\nsource")?;
        let source = directory.path().join("source.mxpr");
        moxzk_storage_spike::create_project_from_rasters(
            &source,
            &[image],
            "English",
            "Thai",
            |_| Ok((2, 3)),
        )?;
        let original = std::fs::read(&source)?;
        let document = DocumentPage::open(&source, 0)?;
        let manifest = document.manifest().clone();
        let page = document.page().row.clone();
        let mut app = App {
            correction: correction::State::default(),
            review: review::State::default(),
            search_session: None,
            search_generation: 0,
            document: Some(document),
            test: Value::Null,
            message: String::new(),
            actions: Vec::new(),
            saved_revision: 0,
            project_epoch: 0,
            processing: None,
            processing_completion: None,
            processing_targets: None,
            processing_retry_error: None,
            detection_outcome: Value::Null,
            translation_service: translation_job::TranslationService::default(),
            model_job: None,
            model_request_id: 0,
            model_cancelled: false,
            batch: None,
        };
        for stamp in [
            json!({}),
            json!({"project_epoch":1,"revision":0,"ordinal":0}),
            json!({"project_epoch":0,"revision":1,"ordinal":0}),
            json!({"project_epoch":0,"revision":0,"ordinal":1}),
        ] {
            let mut action = stamp;
            action["action"] = "preview_text".into();
            action["id"] = "missing".into();
            let error = app.act(&action).err().context("stale preview accepted")?;
            assert!(error.to_string().contains("stale text preview request"));
            assert!(app.actions.is_empty());
            assert!(app.message.is_empty());
            assert_eq!(app.document()?.revision(), 0);
        }
        let error = app
            .start_story_rebuild(&json!({"config":{"provider":"Custom","config":{
                "api_url":"http://127.0.0.1:1/v1","model":"fixture","api_key":"","timeout_seconds":1
            }}}))
            .err()
            .context("empty source unexpectedly started a rebuild")?;
        assert!(error.to_string().contains("No source text to summarize"));
        assert!(!app.busy());
        assert_eq!(app.document()?.revision(), 0);
        assert_eq!(app.document()?.manifest(), &manifest);
        assert_eq!(app.document()?.page().row, page);
        assert_eq!(std::fs::read(&source)?, original);
        Ok(())
    }

    #[test]
    fn clean_translation_gate_matches_source_letters_numbers_and_thai_marks() -> Result<()> {
        for value in ["", "!?...", "ั", "😀", "\u{0345}"] {
            assert!(!renderable_translation(value)?);
        }
        for value in ["ก", "何", "5", "²", "𐐀", "กั"] {
            assert!(renderable_translation(value)?);
        }
        Ok(())
    }

    fn manga_result(id: &str, bounds: [i64; 4]) -> OcrResult {
        OcrResult::Manga(moxzk_ocr_spike::Response {
            blocks: vec![moxzk_ocr_spike::BlockResult {
                block_id: id.into(),
                xyxy: bounds,
                valid_crop: true,
                text: "source".into(),
                token_ids: vec![1],
                ended: true,
                preprocessing_file: None,
            }],
            runtime_info: String::new(),
            inference_ms: 0.0,
        })
    }
    fn target() -> OcrTarget {
        OcrTarget {
            index: 3,
            object_id: String::new(),
            xyxy: [1, 2, 3, 4],
        }
    }
    #[test]
    fn ocr_mapping_keeps_legacy_identity_and_absent_manga_metadata() -> Result<()> {
        let edits = ocr_edits(manga_result("block-3", [1, 2, 3, 4]), vec![target()])?;
        assert_eq!(edits.len(), 1);
        assert_eq!(edits[0].index, 3);
        assert!(edits[0].expected_object_id.is_empty());
        assert_eq!(edits[0].text, "source");
        assert!(edits[0].texts.is_none() && edits[0].skipped_small_texts.is_none());
        Ok(())
    }
    #[test]
    fn ocr_mapping_rejects_wrong_index_geometry_or_count_before_apply() {
        assert!(ocr_edits(manga_result("wrong", [1, 2, 3, 4]), vec![target()]).is_err());
        assert!(ocr_edits(manga_result("block-3", [0, 2, 3, 4]), vec![target()]).is_err());
        assert!(ocr_edits(manga_result("block-3", [1, 2, 3, 4]), vec![]).is_err());
    }

    #[test]
    fn paddle_mapping_supplies_owned_line_metadata() -> Result<()> {
        let result = OcrResult::Paddle(moxzk_ocr_spike::paddle::Response {
            engine: "paddle-en".into(),
            blocks: vec![moxzk_ocr_spike::paddle::BlockResult {
                block_id: "block-3".into(),
                xyxy: [1, 2, 3, 4],
                text: "source".into(),
                texts: vec!["source".into()],
                skipped_small_texts: vec![],
                lines: vec![],
            }],
            runtime_info: String::new(),
            inference_ms: 0.0,
            lapack: None,
            detector: None,
            detections: vec![],
        });
        let edits = ocr_edits(result, vec![target()])?;
        assert_eq!(edits[0].texts, Some(vec!["source".into()]));
        assert_eq!(
            edits[0].skipped_small_texts,
            Some(rmpv::Value::Array(vec![]))
        );
        Ok(())
    }

    #[test]
    fn processing_uses_saved_page_languages() {
        let page = moxzk_storage_spike::PageSnapshot {
            key: "page".into(),
            row: rmpv::Value::Map(vec![(
                "image_state".into(),
                rmpv::Value::Map(vec![
                    ("source_lang".into(), "Auto".into()),
                    ("target_lang".into(), "Thai".into()),
                ]),
            )]),
        };
        assert_eq!(page_language(&page, "source_lang"), "Auto");
        assert_eq!(page_language(&page, "target_lang"), "Thai");
    }

    #[test]
    fn memory_progress_only_reports_applied_checkpoints_or_automatic_translations() {
        assert!(should_report_memory_progress(
            &json!({"kind": "story_checkpoint", "status": "applied"}),
            "Translation kept; automatic story memory checkpoint committed: 4 source pages"
        ));
        assert!(!should_report_memory_progress(
            &json!({"kind": "story_checkpoint", "status": "stale"}),
            "Translation kept; automatic story memory discarded: project/page changed; completed checkpoints kept"
        ));
        assert!(!should_report_memory_progress(
            &json!({"kind": "story_checkpoint", "status": "cancelled"}),
            "Translation kept; automatic story memory cancelled; completed checkpoints kept"
        ));
        assert!(!should_report_memory_progress(
            &json!({"kind": "story_checkpoint", "status": "failed"}),
            "Translation kept; automatic story memory failed: error"
        ));
        assert!(should_report_memory_progress(
            &json!({"kind": "translate", "status": "applied"}),
            "Translation complete: 1 regions updated; manual translations preserved; Automatic story memory updated: 4 source pages"
        ));
        assert!(should_report_memory_progress(
            &json!({"kind": "translate", "status": "applied"}),
            "Translation complete: 1 regions updated; manual translations preserved; Updating automatic story memory; 4 source pages committed"
        ));
        assert!(!should_report_memory_progress(
            &json!({"kind": "translate", "status": "applied"}),
            "Translation complete: 1 regions updated; manual translations preserved"
        ));
        assert!(!should_report_memory_progress(
            &json!({"kind": "translate", "status": "stale"}),
            "Translation discarded: project/page changed"
        ));
        assert!(!should_report_memory_progress(
            &json!({"kind": "translate", "status": "cancelled"}),
            "Translation cancelled"
        ));
    }

    #[test]
    fn batch_requires_open_project_with_pages() {
        let mut app = App {
            correction: correction::State::default(),
            review: review::State::default(),
            search_session: None,
            search_generation: 0,
            document: None,
            test: Value::Null,
            message: String::new(),
            actions: Vec::new(),
            saved_revision: 0,
            project_epoch: 0,
            processing: None,
            processing_completion: None,
            processing_targets: None,
            processing_retry_error: None,
            detection_outcome: Value::Null,
            translation_service: translation_job::TranslationService::default(),
            model_job: None,
            model_request_id: 0,
            model_cancelled: false,
            batch: None,
        };
        let Err(err) = app.start_batch(&json!({})) else {
            panic!("expected error");
        };
        assert!(err.to_string().contains("open or create a project first"));
        let Err(error) = app.start_batch(&json!({"options":{"selected_ids":["block-2"]}})) else {
            panic!("expected page-local selection rejection");
        };
        assert!(error.to_string().contains("page-local selected regions"));
        assert!(app.batch.is_none());
        let Err(error) = app.start_batch(&json!({"options":{"selected_ids":[]}})) else {
            panic!("expected missing project error");
        };
        assert!(error.to_string().contains("open or create a project first"));
    }

    #[test]
    fn cpu_retry_requires_current_uncancelled_batch_stage_and_original_input() -> Result<()> {
        let stamp = ProcessingStamp {
            project_epoch: 4,
            page_key: "page-a".into(),
            revision: 9,
        };
        let mut completion = ProcessingCompletion {
            stamp: stamp.clone(),
            result: Err(anyhow::anyhow!("classified GPU failure")),
            cancelled: false,
            cancellation_error: None,
            retry_input: Some(ProcessingInput {
                stamp: stamp.clone(),
                image: image::RgbImage::new(1, 1),
                dll: "runtime.dll".into(),
                use_gpu: true,
                operation: Operation::Detect {
                    model: "detector.onnx".into(),
                },
            }),
        };
        let mut batch = batch_pipeline::BatchState::new(
            vec![0, 1],
            "manga".into(),
            "lama".into(),
            "Auto".into(),
            "Thai".into(),
            None,
            None,
            true,
        );
        let targets = ProcessingTargets::Detection;
        let allowed = |completion: &ProcessingCompletion,
                       current: &ProcessingStamp,
                       batch: &batch_pipeline::BatchState| {
            permits_cpu_retry(
                completion,
                Some(current),
                Some(0),
                Some(batch),
                Some(&targets),
            )
        };
        assert!(allowed(&completion, &stamp, &batch));
        for current in [
            ProcessingStamp {
                revision: 10,
                ..stamp.clone()
            },
            ProcessingStamp {
                project_epoch: 5,
                ..stamp.clone()
            },
            ProcessingStamp {
                page_key: "page-b".into(),
                ..stamp.clone()
            },
        ] {
            assert!(!allowed(&completion, &current, &batch));
        }
        assert!(!permits_cpu_retry(
            &completion,
            Some(&stamp),
            Some(1),
            Some(&batch),
            Some(&targets)
        ));
        assert!(!permits_cpu_retry(
            &completion,
            Some(&stamp),
            Some(0),
            None,
            Some(&targets)
        ));
        assert!(!permits_cpu_retry(
            &completion,
            Some(&stamp),
            Some(0),
            Some(&batch),
            Some(&ProcessingTargets::Clean)
        ));
        batch.step = batch_pipeline::BatchStep::Translate;
        assert!(!allowed(&completion, &stamp, &batch));
        for (step, operation, target) in [
            (
                batch_pipeline::BatchStep::Ocr,
                Operation::Ocr {
                    engine: "manga".into(),
                    models: "models".into(),
                    blocks: vec![],
                    lapack_dll: None,
                },
                ProcessingTargets::Ocr(vec![]),
            ),
            (
                batch_pipeline::BatchStep::Clean,
                Operation::Clean {
                    engine: "lama".into(),
                    model: "lama.onnx".into(),
                    blocks: vec![],
                    config: moxzk_vision_spike::images::HDConfig::default(),
                },
                ProcessingTargets::Clean,
            ),
        ] {
            batch.step = step;
            completion
                .retry_input
                .as_mut()
                .context("owned input")?
                .operation = operation;
            assert!(permits_cpu_retry(
                &completion,
                Some(&stamp),
                Some(0),
                Some(&batch),
                Some(&target)
            ));
        }
        completion
            .retry_input
            .as_mut()
            .context("owned input")?
            .operation = Operation::Detect {
            model: "detector.onnx".into(),
        };
        batch.step = batch_pipeline::BatchStep::Detect;
        completion.cancelled = true;
        assert!(!allowed(&completion, &stamp, &batch));
        completion.cancelled = false;
        completion.cancellation_error = Some("terminate failed".into());
        assert!(!allowed(&completion, &stamp, &batch));
        completion.cancellation_error = None;
        let mut retry = completion.retry_input.take().context("owned input")?;
        assert!(!allowed(&completion, &stamp, &batch));
        retry.use_gpu = false;
        completion.retry_input = Some(retry);
        assert!(!allowed(&completion, &stamp, &batch));
        assert!(batch.use_gpu);
        assert_eq!(batch.advance_page(), Some(1));
        assert!(
            batch.use_gpu,
            "CPU retry must not change next-page preference"
        );
        Ok(())
    }

    #[test]
    fn batch_cancel_clears_active_batch() {
        let mut app = App {
            correction: correction::State::default(),
            review: review::State::default(),
            search_session: None,
            search_generation: 0,
            document: None,
            test: Value::Null,
            message: String::new(),
            actions: Vec::new(),
            saved_revision: 0,
            project_epoch: 0,
            processing: None,
            processing_completion: None,
            processing_targets: None,
            processing_retry_error: None,
            detection_outcome: Value::Null,
            translation_service: translation_job::TranslationService::default(),
            model_job: None,
            model_request_id: 0,
            model_cancelled: false,
            batch: Some(batch_pipeline::BatchState::new(
                vec![0, 1],
                "manga".into(),
                "lama".into(),
                "Auto".into(),
                "Thai".into(),
                None,
                None,
                true,
            )),
        };
        assert!(app.batch.is_some());
        let res = app.cancel_batch();
        assert!(res.is_ok());
        assert!(app.batch.is_none());
        assert_eq!(app.message, "Batch cancelled / ยกเลิกการรันทั้งหมด");
    }
}
