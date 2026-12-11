use super::{
    Editor, Lettering, ObjectChange, ObjectSelection,
    automatic_lettering::{self, Appearance},
    background,
    document::{self, PixelRect, RegionKind, Result},
    google::{
        self, CHUNK_CHARACTERS, CHUNK_FRAMES, Dialogue, Google, TranslationImage,
        TranslationRequest,
    },
    google_image,
    google_preferences::{self as prefs, Preferences},
    project,
    story::{self, Memory, Reference, Story},
    take_result,
};
use eframe::egui;
use std::{
    collections::{HashMap, HashSet},
    ops::Range,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
    time::Duration,
};
use uuid::Uuid;

const MAX_PAGE_OUTPUT: usize = 200_000;

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum Scope {
    Selected(Uuid),
    Page,
    Retranslate,
}

#[derive(PartialEq, Eq)]
struct Frame {
    dialogue: Dialogue,
    lettering: Option<Uuid>,
    image_bounds: Option<PixelRect>,
}

pub(super) struct Target {
    pub page: Uuid,
    scope: Scope,
    frames: Vec<Frame>,
    image: Option<([u8; 32], (u32, u32))>,
    story: Arc<Story>,
    predecessor_order: Option<[u8; 32]>,
    pub(super) guided: bool,
}

pub(super) enum CaptureError {
    NoInput(&'static str),
    Failed(String),
}

impl From<CaptureError> for Box<dyn std::error::Error> {
    fn from(error: CaptureError) -> Self {
        match error {
            CaptureError::NoInput(message) => message.into(),
            CaptureError::Failed(message) => message.into(),
        }
    }
}

impl Target {
    pub(super) fn capture(
        editor: &Editor,
        page: Uuid,
        scope: Scope,
        with_image: bool,
    ) -> Result<Self> {
        Self::capture_classified(editor, page, scope, with_image).map_err(Into::into)
    }

    pub(super) fn capture_classified(
        editor: &Editor,
        page: Uuid,
        scope: Scope,
        with_image: bool,
    ) -> std::result::Result<Self, CaptureError> {
        let regions = editor
            .page_regions(page)
            .ok_or_else(|| CaptureError::Failed("หน้าที่เลือกไม่อยู่ในโปรเจกต์แล้ว".into()))?;
        let lettering = editor
            .page_lettering(page)
            .ok_or_else(|| CaptureError::Failed("หน้าที่เลือกไม่อยู่ในโปรเจกต์แล้ว".into()))?;
        let by_id: HashMap<_, _> = lettering.iter().map(|frame| (frame.id, frame)).collect();
        let links: HashSet<_> = regions
            .iter()
            .filter_map(|region| region.lettering_id)
            .collect();
        let mut standalone: Vec<_> = lettering
            .iter()
            .filter(|frame| !links.contains(&frame.id) && !frame.source.trim().is_empty())
            .collect();
        standalone.sort_unstable_by_key(|frame| (frame.y, frame.x, frame.id));

        let make_frame = |id, source: &str, output: Option<&Lettering>, kind, bounds| {
            let text = output.map_or("", |frame| frame.text.as_str());
            let can_create = kind != RegionKind::BackgroundText;
            let translate = match scope {
                Scope::Selected(selected) => id == selected,
                Scope::Page => (output.is_some() || can_create) && text.trim().is_empty(),
                Scope::Retranslate => output.is_some() || can_create,
            };
            Frame {
                dialogue: Dialogue {
                    id,
                    source: source.to_owned(),
                    existing_translation: text.to_owned(),
                    translate,
                    kind,
                },
                lettering: output.map(|frame| frame.id),
                image_bounds: (with_image && translate).then_some(bounds),
            }
        };
        let frames: Vec<_> = regions
            .iter()
            .filter(|region| !region.source.trim().is_empty())
            .map(|region| {
                let output = region.lettering_id.and_then(|id| by_id.get(&id).copied());
                let kind = region
                    .detection
                    .map_or(RegionKind::Unknown, |info| info.kind);
                make_frame(region.id, &region.source, output, kind, region.bounds())
            })
            .chain(standalone.into_iter().map(|frame| {
                make_frame(
                    frame.id,
                    &frame.source,
                    Some(frame),
                    RegionKind::Unknown,
                    PixelRect {
                        x: frame.x,
                        y: frame.y,
                        width: frame.width,
                        height: frame.height,
                    },
                )
            }))
            .collect();
        if !frames.iter().any(|frame| frame.dialogue.translate) {
            return Err(CaptureError::NoInput(match scope {
                Scope::Selected(_) => "ใส่ข้อความต้นฉบับให้กรอบที่เลือกก่อนแปล",
                Scope::Page => "หน้านี้ไม่มีต้นฉบับที่ยังไม่ได้แปล",
                Scope::Retranslate => "หน้านี้ไม่มีกรอบต้นฉบับพร้อมแปล",
            }));
        }
        let creating = frames
            .iter()
            .filter(|frame| frame.dialogue.translate && frame.lettering.is_none())
            .count();
        if lettering.len() + creating > document::MAX_LETTERING_PER_PAGE {
            return Err(CaptureError::Failed(
                "จำนวนกล่องข้อความเกินพื้นที่ที่เหลือในหน้านี้".into(),
            ));
        }
        let image = if with_image {
            let original = editor
                .pages
                .iter()
                .find(|entry| entry.id == page)
                .ok_or_else(|| CaptureError::Failed("ไม่พบภาพต้นฉบับของหน้า".into()))?;
            Some((original.artwork_identity(), original.dimensions()))
        } else {
            None
        };
        Ok(Self {
            page,
            scope,
            frames,
            image,
            story: Arc::clone(&editor.story),
            predecessor_order: editor
                .story
                .accumulate
                .then(|| story::order_stamp(editor, page)),
            guided: false,
        })
    }

    pub(super) fn to_draft(&self) -> crate::workflow_cache::TranslateTargetDraft {
        use crate::workflow_cache::{
            TranslateFrameDraft, TranslateScopeDraft, TranslateTargetDraft,
        };
        TranslateTargetDraft {
            page: self.page,
            scope: match self.scope {
                Scope::Selected(id) => TranslateScopeDraft::Selected(id),
                Scope::Page => TranslateScopeDraft::Page,
                Scope::Retranslate => TranslateScopeDraft::Retranslate,
            },
            frames: self
                .frames
                .iter()
                .map(|frame| TranslateFrameDraft {
                    id: frame.dialogue.id,
                    source: frame.dialogue.source.clone(),
                    existing_translation: frame.dialogue.existing_translation.clone(),
                    translate: frame.dialogue.translate,
                    kind: frame.dialogue.kind,
                    lettering: frame.lettering,
                    image_bounds: frame.image_bounds,
                })
                .collect(),
            image: self.image,
            owner_notes: self.story.notes.clone(),
            owner_glossary: self.story.glossary.clone(),
            owner_accumulate: self.story.accumulate,
            predecessor_order: self.predecessor_order,
            guided: self.guided,
        }
    }

    pub(super) fn from_draft(
        draft: crate::workflow_cache::TranslateTargetDraft,
        story: Arc<Story>,
    ) -> Result<Self> {
        use crate::workflow_cache::TranslateScopeDraft;
        let target = Self {
            page: draft.page,
            scope: match draft.scope {
                TranslateScopeDraft::Selected(id) => Scope::Selected(id),
                TranslateScopeDraft::Page => Scope::Page,
                TranslateScopeDraft::Retranslate => Scope::Retranslate,
            },
            frames: draft
                .frames
                .into_iter()
                .map(|frame| Frame {
                    dialogue: Dialogue {
                        id: frame.id,
                        source: frame.source,
                        existing_translation: frame.existing_translation,
                        translate: frame.translate,
                        kind: frame.kind,
                    },
                    lettering: frame.lettering,
                    image_bounds: frame.image_bounds,
                })
                .collect(),
            image: draft.image,
            story: Arc::new(Story {
                notes: draft.owner_notes,
                glossary: draft.owner_glossary,
                accumulate: draft.owner_accumulate,
                memories: Arc::clone(&story.memories),
            }),
            predecessor_order: draft.predecessor_order,
            guided: draft.guided,
        };
        target.story.validate()?;
        target.chunks()?;
        Ok(target)
    }

    pub(super) fn is_current(&self, editor: &Editor) -> bool {
        Self::capture(editor, self.page, self.scope, self.image.is_some()).is_ok_and(|current| {
            current.frames == self.frames
                && current.image == self.image
                && current.predecessor_order == self.predecessor_order
        })
    }

    fn image_layout(&self, dimensions: (u32, u32)) -> Result<String> {
        let (width, height) = dimensions;
        let normalized = |value: u32, extent: u32| {
            (f64::from(value) / f64::from(extent) * 100_000.0).round_ties_even() / 100_000.0
        };
        let mut layout = Vec::new();
        for frame in &self.frames {
            if let Some(rect) = frame.image_bounds {
                if !rect.within(width, height) {
                    return Err("กรอบสำหรับแปลด้วยภาพต้องอยู่ภายในหน้าต้นฉบับ".into());
                }
                layout.push(serde_json::json!({
                    "id":frame.dialogue.id,"x":normalized(rect.x, width),"y":normalized(rect.y, height),
                    "width":normalized(rect.width, width),"height":normalized(rect.height, height),
                }));
            }
        }
        Ok(serde_json::to_string(&layout)?)
    }

    pub(super) fn translates(&self, id: Uuid) -> bool {
        self.frames
            .iter()
            .any(|frame| frame.dialogue.id == id && frame.dialogue.translate)
    }

    pub(super) fn chunks(&self) -> Result<Vec<Chunk>> {
        let sizes: Vec<_> = self
            .frames
            .iter()
            .map(|frame| {
                frame.dialogue.source.encode_utf16().count()
                    + frame.dialogue.existing_translation.encode_utf16().count()
            })
            .collect();
        if sizes.iter().any(|&size| size > CHUNK_CHARACTERS) {
            return Err("กรอบหนึ่งยาวเกิน 20,000 ตัวอักษร · ย่อหรือแยกข้อความก่อนแปล".into());
        }
        Ok(chunk_ranges(&sizes)
            .into_iter()
            .filter(|chunk| {
                self.frames[chunk.writable.clone()]
                    .iter()
                    .any(|frame| frame.dialogue.translate)
            })
            .collect())
    }

    fn request_frames(&self, chunk: &Chunk) -> Vec<Dialogue> {
        chunk
            .context
            .clone()
            .map(|index| {
                let mut frame = self.frames[index].dialogue.clone();
                frame.translate &= chunk.writable.contains(&index);
                frame
            })
            .collect()
    }
}

pub(super) struct Chunk {
    writable: Range<usize>,
    context: Range<usize>,
}

fn chunk_ranges(sizes: &[usize]) -> Vec<Chunk> {
    let mut chunks = Vec::new();
    let mut start = 0;
    let mut used = 0;
    for end in 0..=sizes.len() {
        let next = sizes.get(end).copied();
        if let Some(size) = next
            && end - start < CHUNK_FRAMES
            && used + size <= CHUNK_CHARACTERS
        {
            used += size;
            continue;
        }
        if start < end {
            let mut context = start..end;
            if start > 0
                && context.len() < CHUNK_FRAMES
                && used + sizes[start - 1] <= CHUNK_CHARACTERS
            {
                context.start -= 1;
                used += sizes[start - 1];
            }
            if let Some(size) = next
                && context.len() < CHUNK_FRAMES
                && used + size <= CHUNK_CHARACTERS
            {
                context.end += 1;
            }
            chunks.push(Chunk {
                writable: start..end,
                context,
            });
        }
        start = end;
        used = next.unwrap_or(0);
    }
    chunks
}

#[derive(Default)]
pub(super) struct Staged {
    next_chunk: usize,
    outputs: Vec<google::Translated>,
    output_size: usize,
    reference: Option<Arc<Reference>>,
    memory: Option<Memory>,
    memory_missing: bool,
    collect_memory: bool,
}

impl Staged {
    pub fn context_is_current(&self, editor: &Editor, page: Uuid) -> bool {
        self.reference
            .as_ref()
            .is_none_or(|reference| reference.is_current(editor, page))
    }

    pub(super) fn to_draft(&self) -> crate::workflow_cache::TranslateStagedDraft {
        use crate::workflow_cache::{TranslateStagedDraft, TranslatedOutputDraft};
        TranslateStagedDraft {
            next_chunk: self.next_chunk,
            outputs: self
                .outputs
                .iter()
                .map(|item| TranslatedOutputDraft {
                    id: item.id,
                    text: item.text.clone(),
                    kind: item.kind,
                })
                .collect(),
            output_size: self.output_size,
            reference: self.reference.as_deref().map(reference_to_draft),
            memory: self.memory.clone(),
            memory_missing: self.memory_missing,
            collect_memory: self.collect_memory,
        }
    }

    pub(super) fn from_draft(draft: crate::workflow_cache::TranslateStagedDraft) -> Result<Self> {
        if draft.next_chunk > 4096 || draft.output_size > MAX_PAGE_OUTPUT {
            return Err("สถานะส่วนที่แปลแล้วในแคชไม่ถูกต้อง".into());
        }
        Ok(Self {
            next_chunk: draft.next_chunk,
            outputs: draft
                .outputs
                .into_iter()
                .map(|item| google::Translated {
                    id: item.id,
                    text: item.text,
                    kind: item.kind,
                })
                .collect(),
            output_size: draft.output_size,
            reference: draft
                .reference
                .map(reference_from_draft)
                .transpose()?
                .map(Arc::new),
            memory: draft.memory,
            memory_missing: draft.memory_missing,
            collect_memory: draft.collect_memory,
        })
    }
}

fn reference_to_draft(reference: &Reference) -> crate::workflow_cache::ReferenceDraft {
    crate::workflow_cache::ReferenceDraft {
        summary: reference.automatic.summary.clone(),
        terms: reference.automatic.terms.clone(),
        neighboring_dialogue: reference.automatic.neighboring_dialogue.clone(),
        owner_stamp: reference.owner_stamp.clone(),
        prefix_stamp: reference.prefix_stamp.clone(),
    }
}

fn reference_from_draft(draft: crate::workflow_cache::ReferenceDraft) -> Result<Reference> {
    let valid_stamp =
        |stamp: &str| stamp.len() == 64 && stamp.bytes().all(|byte| byte.is_ascii_hexdigit());
    if !valid_stamp(&draft.owner_stamp) || !valid_stamp(&draft.prefix_stamp) {
        return Err("ข้อมูลอ้างอิงบริบทในแคชไม่ถูกต้อง".into());
    }
    Ok(Reference {
        automatic: story::AutomaticReference {
            summary: draft.summary,
            terms: draft.terms,
            neighboring_dialogue: draft.neighboring_dialogue,
        },
        owner_stamp: draft.owner_stamp,
        prefix_stamp: draft.prefix_stamp,
    })
}

pub(super) struct Attempt {
    pub staged: Staged,
    pub error: Option<String>,
    appearance: HashMap<Uuid, Appearance>,
}

#[derive(Default)]
pub(super) struct PreparedTranslation {
    outputs: Vec<google::Translated>,
    appearance: HashMap<Uuid, Appearance>,
    reference: Option<Arc<Reference>>,
    memory: Option<Memory>,
    collect_memory: bool,
}

impl PreparedTranslation {
    pub(super) fn is_current(&self, target: &Target, editor: &Editor) -> bool {
        target.is_current(editor)
            && self
                .reference
                .as_ref()
                .is_none_or(|reference| reference.is_current(editor, target.page))
    }

    pub(super) fn review_text(&self) -> impl Iterator<Item = &str> {
        self.outputs.iter().map(|frame| frame.text.as_str())
    }

    pub(super) fn to_draft(&self) -> crate::workflow_cache::TranslatePreparedDraft {
        use crate::workflow_cache::{TranslatePreparedDraft, TranslatedOutputDraft};
        TranslatePreparedDraft {
            outputs: self
                .outputs
                .iter()
                .map(|item| TranslatedOutputDraft {
                    id: item.id,
                    text: item.text.clone(),
                    kind: item.kind,
                })
                .collect(),
            appearance: self
                .appearance
                .iter()
                .map(|(&id, appearance)| (id, appearance.to_draft()))
                .collect(),
            reference: self.reference.as_deref().map(reference_to_draft),
            memory: self.memory.clone(),
            collect_memory: self.collect_memory,
        }
    }

    pub(super) fn from_draft(draft: crate::workflow_cache::TranslatePreparedDraft) -> Result<Self> {
        Ok(Self {
            outputs: draft
                .outputs
                .into_iter()
                .map(|item| google::Translated {
                    id: item.id,
                    text: item.text,
                    kind: item.kind,
                })
                .collect(),
            appearance: draft
                .appearance
                .into_iter()
                .map(|(id, appearance)| (id, Appearance::from_draft(appearance)))
                .collect(),
            reference: draft
                .reference
                .map(reference_from_draft)
                .transpose()?
                .map(Arc::new),
            memory: draft.memory,
            collect_memory: draft.collect_memory,
        })
    }
}

impl Attempt {
    pub fn finish(self) -> std::result::Result<PreparedTranslation, String> {
        match self.error {
            Some(error) => Err(error),
            None => Ok(PreparedTranslation {
                outputs: self.staged.outputs,
                appearance: self.appearance,
                reference: self.staged.reference,
                memory: (!self.staged.memory_missing)
                    .then_some(self.staged.memory)
                    .flatten(),
                collect_memory: self.staged.collect_memory,
            }),
        }
    }
}

pub(super) struct Job {
    pub target: Arc<Target>,
    reference: Option<Arc<Reference>>,
    result: Receiver<std::result::Result<Attempt, String>>,
    cancel: Arc<AtomicBool>,
}

impl Job {
    pub(super) fn launch(
        editor: &Editor,
        ctx: &egui::Context,
        target: Arc<Target>,
        chunks: Vec<Chunk>,
        prefs: Preferences,
        client: Google,
        mut staged: Staged,
    ) -> Self {
        let snapshot = Arc::clone(&target);
        if target.story.accumulate && staged.reference.is_none() {
            staged.reference = Some(Arc::new(Reference::capture(
                editor,
                target.page,
                &target.story,
                prefs.language,
            )));
            staged.collect_memory = !matches!(target.scope, Scope::Selected(_))
                && editor.story.has_room_for(target.page);
        }
        let reference = staged.reference.clone();
        let new_boxes: HashSet<_> = target
            .frames
            .iter()
            .filter(|frame| frame.dialogue.translate && frame.lettering.is_none())
            .map(|frame| frame.dialogue.id)
            .collect();
        let regions: Vec<_> = editor
            .page_regions(target.page)
            .into_iter()
            .flatten()
            .filter(|region| new_boxes.contains(&region.id))
            .cloned()
            .collect();
        let source = if target.image.is_some() || !regions.is_empty() {
            editor
                .pages
                .iter()
                .find(|page| page.id == target.page)
                .map(|page| (page.clone(), editor.artwork_source().cloned()))
        } else {
            None
        };
        let original = editor
            .page
            .as_ref()
            .filter(|page| !regions.is_empty() && page.id == target.page)
            .map(|page| Arc::clone(&page.artwork));
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        let result = background(ctx, move || {
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()?;
            let outcome: Result<()> = runtime.block_on(async {
                let visual = if let Some((hash, dimensions)) = snapshot.image
                    && staged.next_chunk < chunks.len()
                {
                    let (page, saved) = source.as_ref().ok_or("ไม่พบภาพต้นฉบับสำหรับแปล")?;
                    if page.artwork_identity() != hash {
                        return Err("ภาพต้นฉบับเปลี่ยนไประหว่างรอ".into());
                    }
                    let layout = snapshot.image_layout(dimensions)?;
                    let story_reserve = google::story_image_reserve(
                        &snapshot.story,
                        staged
                            .reference
                            .as_ref()
                            .map(|reference| &reference.automatic),
                        staged.collect_memory && chunks.len() > 1,
                    )?;
                    let bytes = project::original_bytes(page, saved.as_ref())?;
                    let png = google_image::prepare_translation_page(
                        bytes,
                        dimensions,
                        prefs.image_request_mib,
                        layout.len() + story_reserve,
                        &token,
                    )?;
                    Some((png, layout))
                } else {
                    None
                };
                for (index, chunk) in chunks.iter().enumerate().skip(staged.next_chunk) {
                    let frames = snapshot.request_frames(chunk);
                    let image = visual.as_ref().map(|(png, layout)| TranslationImage {
                        png,
                        layout,
                        maximum_mib: prefs.image_request_mib,
                    });
                    let automatic = staged.reference.as_ref().map(|reference| {
                        let mut automatic = reference.automatic.clone();
                        if let Some(draft) = &staged.memory {
                            automatic.summary = story::summaries(
                                [automatic.summary.as_str(), draft.summary.as_str()],
                                story::REFERENCE_SUMMARY,
                            );
                            automatic.terms.clone_from(&draft.terms);
                        }
                        automatic
                    });
                    let replies = client
                        .translate(
                            TranslationRequest {
                                model: &prefs.model,
                                thinking: &prefs.thinking,
                                language: prefs.language,
                                frames: &frames,
                                timeout: Duration::from_secs(prefs.timeout_seconds),
                                story: &snapshot.story,
                                automatic: automatic.as_ref(),
                                collect_memory: staged.collect_memory,
                                image,
                            },
                            &token,
                        )
                        .await
                        .map_err(|error| format!("ชุด {}/{} · {error}", index + 1, chunks.len()))?;
                    if token.load(Ordering::Relaxed) {
                        return Err("หยุดแปลแล้ว".into());
                    }
                    if replies
                        .outputs
                        .iter()
                        .any(|reply| reply.text.chars().count() > document::MAX_TEXT)
                    {
                        return Err(format!(
                            "ชุด {}/{} · คำแปลยาวเกินขนาดกล่อง",
                            index + 1,
                            chunks.len()
                        )
                        .into());
                    }
                    let size = replies
                        .outputs
                        .iter()
                        .map(|reply| reply.text.encode_utf16().count())
                        .sum::<usize>();
                    if staged.output_size + size > MAX_PAGE_OUTPUT {
                        return Err("ผลแปลหนึ่งหน้าใหญ่เกินกำหนด".into());
                    }
                    staged.output_size += size;
                    staged.outputs.extend(replies.outputs);
                    if let Some(mut memory) = replies.memory {
                        if let Some(draft) = &staged.memory {
                            memory.summary = story::summaries(
                                [draft.summary.as_str(), memory.summary.as_str()],
                                story::MAX_SUMMARY,
                            );
                        }
                        staged.memory = Some(memory);
                    } else if staged.collect_memory {
                        staged.memory_missing = true;
                    }
                    staged.next_chunk += 1;
                }
                Ok(())
            });
            let appearance = match (&source, outcome.is_ok()) {
                (Some((page, saved)), true) => automatic_lettering::prepare(
                    page,
                    saved.as_ref(),
                    original.as_deref(),
                    &regions,
                    &staged.outputs,
                    &token,
                ),
                _ => HashMap::new(),
            };
            Ok(Attempt {
                staged,
                error: outcome.err().map(|error| error.to_string()),
                appearance,
            })
        });
        Self {
            target,
            reference,
            result,
            cancel,
        }
    }

    pub(super) fn is_current(&self, editor: &Editor) -> bool {
        self.target.is_current(editor)
            && self
                .reference
                .as_ref()
                .is_none_or(|reference| reference.is_current(editor, self.target.page))
    }

    pub(super) fn poll(&self) -> Option<std::result::Result<Attempt, String>> {
        take_result(&self.result)
    }

    pub(super) fn can_stop(&self) -> bool {
        !self.cancel.load(Ordering::Relaxed)
    }

    pub(super) fn stop(&self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

impl Drop for Job {
    fn drop(&mut self) {
        self.stop();
    }
}

impl Editor {
    fn selected_source_for_translation(&self) -> Option<(Uuid, &str)> {
        if let Some(region) = self.selected_region.and_then(|id| self.region_index(id)) {
            let region = &self.regions[region];
            return Some((region.id, &region.source));
        }
        let id = self.single_selection()?;
        if let Some(region) = self.linked_region(id) {
            return Some((region.id, &region.source));
        }
        self.lettering_index(id)
            .map(|index| (id, self.lettering[index].source.as_str()))
    }

    pub(super) fn translation_available(&self) -> bool {
        self.translation.is_none()
            && !self.file_operation_running()
            && !self.batch_running()
            && self.ocr.is_none()
            && self.detection.is_none()
            && !self.google_settings.open
    }

    pub(super) fn translate_selected_button(&mut self, ui: &mut egui::Ui, icon: bool) {
        let name = "แปลกรอบที่เลือก";
        let button = if icon {
            super::icon_action(egui::include_image!("../assets/translate.svg"), name)
        } else {
            egui::Button::new("แปลกรอบนี้ · Google")
        };
        let selected = self
            .selected_source_for_translation()
            .and_then(|(id, source)| (!source.trim().is_empty()).then_some(id));
        if ui
            .add_enabled(self.translation_available() && selected.is_some(), button)
            .on_hover_text("ส่งข้อความจากหน้านี้ไป Google · แนบภาพเต็มหน้าเฉพาะเมื่อเปิดในตั้งค่า")
            .clicked()
        {
            self.begin_translation(ui.ctx(), Scope::Selected(selected.unwrap()));
        }
    }

    #[allow(dead_code)]
    pub(super) fn translate_page_button(&mut self, ui: &mut egui::Ui) {
        if ui
            .add_enabled(
                self.translation_available() && self.current_page().is_some(),
                egui::Button::new("แปลหน้านี้ · Google"),
            )
            .on_hover_text("แปลกรอบที่ยังว่าง · แนบภาพเต็มหน้าเฉพาะเมื่อเปิดในตั้งค่า")
            .clicked()
        {
            self.begin_translation(ui.ctx(), Scope::Page);
        }
    }

    fn begin_translation(&mut self, ctx: &egui::Context, scope: Scope) {
        if self.guided_run_locked() || !self.translation_available() {
            return;
        }
        self.cancel_drag();
        self.end_edit();
        let Some(page) = self.current_page() else {
            return;
        };
        let prepared = (|| -> Result<_> {
            let Some((prefs, client)) = prefs::saved_translation()? else {
                Target::capture(self, page, scope, false)?.chunks()?;
                return Ok(None);
            };
            let target = Target::capture(self, page, scope, prefs.translate_page_image)?;
            let chunks = target.chunks()?;
            Ok(Some((target, chunks, prefs, client)))
        })();
        match prepared {
            Ok(Some((target, chunks, prefs, client))) => {
                self.launch_translation(ctx, target, chunks, prefs, client)
            }
            Ok(None) => self.open_google_settings(),
            Err(error) => self.message(format!("เริ่มแปลไม่ได้ · {error}"), true),
        }
    }

    fn launch_translation(
        &mut self,
        ctx: &egui::Context,
        target: Target,
        chunks: Vec<Chunk>,
        prefs: Preferences,
        client: Google,
    ) {
        let status = match target.scope {
            Scope::Selected(_) => "กำลังแปลกรอบที่เลือก · แก้ข้อความหรือเปลี่ยนหน้าได้",
            Scope::Page | Scope::Retranslate => "กำลังแปลหน้านี้ · ผลจะถูกใช้เมื่อครบทั้งหน้า",
        };
        self.translation = Some(Job::launch(
            self,
            ctx,
            Arc::new(target),
            chunks,
            prefs,
            client,
            Staged::default(),
        ));
        self.message(status, false);
    }

    pub(super) fn stop_translation(&mut self) {
        if let Some(job) = &self.translation {
            job.stop();
            self.message("กำลังหยุดแปล…", false);
        }
    }

    pub(super) fn poll_translation(&mut self) {
        let Some(job) = &self.translation else { return };
        if !self.pages.iter().any(|page| page.id == job.target.page) {
            self.translation = None;
            self.message("หน้าที่ขอแปลถูกนำออกจากโปรเจกต์แล้ว", true);
            return;
        }
        if job.can_stop()
            && (self.drag.is_some() || self.file_operation_running() || self.google_settings.open)
        {
            return;
        }
        let Some(result) = job.poll() else {
            return;
        };
        let job = self.translation.take().unwrap();
        if !job.can_stop() {
            self.message("หยุดแปลแล้ว", false);
            return;
        }
        let result = result.and_then(Attempt::finish).and_then(|replies| {
            self.accept_translation(&job.target, replies)
                .map_err(|error| error.to_string())
        });
        match result {
            Ok(false) => self.message(
                match job.target.scope {
                    Scope::Selected(_) => "แปลกรอบที่เลือกแล้ว · Ctrl+Z เพื่อเลิกทำ",
                    Scope::Page | Scope::Retranslate => "แปลครบหน้านี้แล้ว · Ctrl+Z เพื่อเลิกทำ",
                },
                false,
            ),
            Ok(true) => self.message("แปลแล้ว แต่บางข้อความล้นกรอบ · ขยายกรอบหรือปรับขนาดอักษร", true),
            Err(error) => self.message(format!("ไม่ได้ใช้ผลแปล · {error}"), true),
        }
    }

    pub(super) fn accept_translation(
        &mut self,
        target: &Target,
        prepared: PreparedTranslation,
    ) -> Result<bool> {
        if !prepared.is_current(target, self) {
            return Err("ต้นฉบับ บริบท หรือคำแปลเดิมเปลี่ยนไประหว่างรอ".into());
        }
        let memory = if prepared.collect_memory && self.story.has_room_for(target.page) {
            prepared.reference.map(|reference| {
                let memory = prepared.memory.unwrap_or_else(|| {
                    story::fallback(
                        target
                            .frames
                            .iter()
                            .map(|frame| frame.dialogue.source.as_str()),
                    )
                });
                (reference, memory)
            })
        } else {
            None
        };
        let mut outputs = HashMap::new();
        let mut output_size = 0;
        for reply in prepared.outputs {
            output_size += reply.text.encode_utf16().count();
            if reply.text.trim().is_empty()
                || reply.text.chars().count() > document::MAX_TEXT
                || output_size > MAX_PAGE_OUTPUT
                || outputs.insert(reply.id, reply).is_some()
            {
                return Err("คำแปลว่าง ยาวเกินขนาด หรือมีกรอบซ้ำ".into());
            }
        }
        let writable: Vec<_> = target
            .frames
            .iter()
            .filter(|frame| frame.dialogue.translate)
            .collect();
        if outputs.len() != writable.len()
            || writable
                .iter()
                .any(|frame| !outputs.contains_key(&frame.dialogue.id))
        {
            return Err("คำตอบไม่ครบหรือมีผลสำหรับกรอบนอกขอบเขต".into());
        }

        let page = self
            .pages
            .iter()
            .find(|page| page.id == target.page)
            .unwrap();
        let (width, height) = page.dimensions();
        let active = self.current_page() == Some(target.page);
        let mut selection = if active {
            self.selection()
        } else {
            self.histories
                .get(&target.page)
                .map(|history| history.selection.clone())
                .unwrap_or_default()
        };
        let lettering = if active {
            &self.lettering
        } else {
            &page.lettering
        };
        let regions = if active { &self.regions } else { &page.regions };
        let by_lettering: HashMap<_, _> = lettering
            .iter()
            .enumerate()
            .map(|(i, frame)| (frame.id, (i, frame)))
            .collect();
        let by_region: HashMap<_, _> = regions
            .iter()
            .enumerate()
            .map(|(i, region)| (region.id, (i, region)))
            .collect();
        let mut replace_lettering = Vec::new();
        let mut add_lettering = Vec::new();
        let mut replace_regions = Vec::new();
        let mut overflow = false;
        for frame in writable {
            let output = outputs.remove(&frame.dialogue.id).unwrap();
            let text = output.text;
            if let Some(id) = frame.lettering {
                let &(index, before) = by_lettering.get(&id).ok_or("กล่องคำแปลเดิมถูกนำออกแล้ว")?;
                let mut next = before.clone();
                if next.text == text {
                    overflow |= self.renderer.overflows(&next);
                    continue;
                }
                next.text = text;
                overflow |= self.renderer.overflows(&next);
                replace_lettering.push((index, next));
            } else {
                let &(index, region) = by_region
                    .get(&frame.dialogue.id)
                    .ok_or("กรอบต้นฉบับถูกนำออกแล้ว")?;
                let mut region = region.clone();
                if target.guided
                    && output.kind == Some(RegionKind::BackgroundText)
                    && let Some(info) = &mut region.detection
                    && info.kind == RegionKind::FreeText
                {
                    info.kind = RegionKind::BackgroundText;
                    replace_regions.push((index, region));
                    continue;
                }
                let mut next = Lettering::at(width, height, region.x, region.y);
                (next.width, next.height) = (region.width, region.height);
                next.text = text;
                if let Some(appearance) = prepared.appearance.get(&region.id) {
                    appearance.apply(&mut next);
                }
                if let Some(info) = &mut region.detection
                    && info.kind == RegionKind::FreeText
                    && let Some(kind @ (RegionKind::SoundEffect | RegionKind::Aside)) = output.kind
                {
                    info.kind = kind;
                }
                overflow |= if target.guided {
                    self.renderer.overflows(&next)
                } else {
                    !self.renderer.fit(&mut next)
                };
                region.lettering_id = Some(next.id);
                if selection.region == Some(region.id) && matches!(target.scope, Scope::Selected(_))
                {
                    selection = ObjectSelection::lettering(next.id);
                }
                add_lettering.push((lettering.len() + add_lettering.len(), next));
                replace_regions.push((index, region));
            }
        }
        let lettering_change = match (replace_lettering.is_empty(), add_lettering.is_empty()) {
            (true, true) if memory.is_none() && replace_regions.is_empty() => return Ok(overflow),
            (true, true) => ObjectChange::Unchanged,
            (true, false) => ObjectChange::Insert(add_lettering),
            (false, true) => ObjectChange::Replace(replace_lettering),
            (false, false) => ObjectChange::Sequence(vec![
                ObjectChange::Replace(replace_lettering),
                ObjectChange::Insert(add_lettering),
            ]),
        };
        let region_change = if replace_regions.is_empty() {
            ObjectChange::Unchanged
        } else {
            ObjectChange::Replace(replace_regions)
        };
        self.commit_objects_on(
            target.page,
            lettering_change,
            region_change,
            selection,
            memory,
        );
        Ok(overflow)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{ProjectPage, ocr, project};
    use google::tests::{mock_key, owner_reference, replay_client, server};
    use image::{Rgba, RgbaImage};
    use serde_json::{Value, json};
    use std::{path::Path, thread, time::Instant};

    fn import(editor: &mut Editor, path: &Path) -> Result<Uuid> {
        let page = ProjectPage::import(path)?;
        let id = page.id;
        editor.pages.push(page);
        Ok(id)
    }

    fn show(ctx: &egui::Context, editor: &mut Editor, index: usize) -> Result<()> {
        let page = &editor.pages[index];
        let id = page.id;
        let artwork = project::load_page(page, None)?;
        editor.show_page(ctx, id, artwork);
        Ok(())
    }

    fn reply(id: Uuid, text: &str) -> String {
        let translated = json!({"translations":[{"id":id,"text":text}]});
        json!({"status":"completed","steps":[{"type":"model_output",
            "content":[{"type":"text","text":translated.to_string()}]}]})
        .to_string()
    }

    fn poll_until_done(editor: &mut Editor) {
        let deadline = Instant::now() + Duration::from_secs(8);
        while editor.translation.is_some() {
            assert!(Instant::now() < deadline, "translation did not finish");
            editor.poll_translation();
            thread::sleep(Duration::from_millis(5));
        }
    }

    #[test]
    fn replays_selected_translation_across_pages_and_preserves_style_on_retranslation() -> Result<()>
    {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fixture.png");
        RgbaImage::from_pixel(240, 200, Rgba([224, 218, 211, 255])).save(&input)?;
        let page = import(&mut editor, &input)?;
        let other = import(&mut editor, &input)?;
        show(&ctx, &mut editor, 0)?;
        editor.add_region([5, 10, 110, 68]);
        editor.regions[0].source = "Context from this page".into();
        let context = editor.regions[0].id;
        editor.add_region([18, 90, 140, 80]);
        editor.regions[1].source = "Translate me".into();
        let selected = editor.regions[1].id;
        let initial_story = Story {
            notes: "ใช้สรรพนาม \"ฉัน\"\nน้ำเสียงอบอุ่น".into(),
            glossary: "Robin → โรบิน\nB → บี".into(),
            ..Story::default()
        };
        editor.edit_story(initial_story.clone());
        editor.end_edit();
        let later_story = Story {
            notes: "แก้เป็นกันเองหลังเริ่มแปล".into(),
            glossary: initial_story.glossary.clone(),
            ..Story::default()
        };
        let expected_first = json!({"notes":initial_story.notes,"glossary":initial_story.glossary});
        let expected_later = json!({"notes":later_story.notes,"glossary":later_story.glossary});

        let (base, handle) = server(vec![
            Box::new(move |headers, body| {
                mock_key(headers);
                let request: Value = serde_json::from_slice(body).unwrap();
                assert_eq!(request["model"], "gemini-3.8-flash");
                assert_eq!(request["store"], false);
                assert_eq!(owner_reference(&request), expected_first);
                let input: Value =
                    serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
                assert_eq!(input["frames"][0]["id"], context.to_string());
                assert_eq!(input["frames"][0]["source"], "Context from this page");
                assert_eq!(input["frames"][0]["translate"], false);
                assert_eq!(input["frames"][1]["id"], selected.to_string());
                assert_eq!(input["frames"][1]["source"], "Translate me");
                assert_eq!(input["frames"][1]["translate"], true);
                assert_eq!(input["frames"].as_array().unwrap().len(), 2);
                assert_eq!(input["outsideBalloon"], json!([selected]));
                assert!(google::tests::automatic_reference(&request).is_some());
                assert_eq!(
                    request["response_format"]["schema"]["required"],
                    json!(["translations"])
                );
                let translated = json!({"translations":[{"id":selected, "text":"ลองแปลดู", "kind":"sound_effect"}],"memory":{"summary":"ignore a selected-frame summary","terms":[]}});
                (200, json!({"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":translated.to_string()}]}]}).to_string())
            }),
            Box::new(move |_, body| {
                let request: Value = serde_json::from_slice(body).unwrap();
                assert_eq!(owner_reference(&request), expected_later);
                let input: Value =
                    serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
                assert_eq!(input["frames"][1]["id"], selected.to_string());
                assert_eq!(input["frames"][1]["existingTranslation"], "ลองแปลดู");
                assert_eq!(input["outsideBalloon"], json!([]));
                (200, reply(selected, "คำแปลรอบสอง"))
            }),
        ])?;
        editor.regions[1].detection = Some(document::DetectionInfo {
            kind: RegionKind::FreeText,
            confidence: 0.9,
            balloon: None,
            text_shape: None,
        });
        let cleaned = RgbaImage::from_pixel(140, 80, Rgba([0, 0, 0, 255]));
        let png = google_image::encode_png(&cleaned, 65_536, &AtomicBool::new(false))?;
        editor.pages[0].clean_patches.push(crate::CleanPatch::stage(
            PixelRect {
                x: 18,
                y: 90,
                width: 140,
                height: 80,
            },
            &png,
            &vec![255; 140 * 80],
        )?);

        let target = Target::capture(&editor, page, Scope::Selected(selected), false)?;
        let chunks = target.chunks()?;
        editor.launch_translation(&ctx, target, chunks, prefs.clone(), replay_client(&base)?);
        show(&ctx, &mut editor, 1)?;
        editor.edit_story(later_story.clone());
        editor.add_region([4, 4, 45, 20]);
        editor.regions[0].source = "Private other page".into();
        let unrelated = editor.regions[0].clone();
        poll_until_done(&mut editor);
        assert_eq!(editor.current_page(), Some(other));
        assert_eq!(*editor.story, later_story);
        assert_eq!(editor.regions.as_slice(), std::slice::from_ref(&unrelated));
        assert!(editor.lettering.is_empty());
        show(&ctx, &mut editor, 0)?;
        assert!(editor.regions[0].lettering_id.is_none());
        assert_eq!(editor.regions[1].lettering_id, editor.single_selection());
        let first = editor.lettering[0].clone();
        assert_eq!(first.text, "ลองแปลดู");
        assert_eq!(first.fill_color, [255; 4]);
        assert_eq!(first.outline_color, [0, 0, 0, 255]);
        assert_eq!(first.outline, 4.0);
        assert!(first.bold);
        assert_eq!(
            editor.regions[1].detection.unwrap().kind,
            RegionKind::SoundEffect
        );
        assert_eq!(
            (first.x, first.y, first.width, first.height),
            (18, 90, 140, 80)
        );
        editor.undo();
        assert!(editor.lettering.is_empty() && editor.regions[1].lettering_id.is_none());
        assert_eq!(*editor.story, later_story);
        editor.redo();

        editor.lettering[0].fill_color = [22, 130, 120, 255];
        editor.lettering[0].outline = 2.0;
        editor.lettering[0].bold = false;
        editor.lettering[0].size = 17;
        editor.lettering[0].x = 21;
        editor.lettering.push(Lettering::at(240, 200, 4, 10));
        let before = editor.lettering.clone();
        let target = Target::capture(&editor, page, Scope::Selected(selected), false)?;
        let chunks = target.chunks()?;
        editor.launch_translation(&ctx, target, chunks, prefs, replay_client(&base)?);
        poll_until_done(&mut editor);
        handle.join().unwrap();
        let mut after = before.clone();
        after[0].text = "คำแปลรอบสอง".into();
        assert_eq!(editor.lettering, after);
        editor.undo();
        assert_eq!(editor.lettering, before);
        editor.redo();
        editor.remember_edits();
        let output = directory.path().join("translated.mzk");
        project::save_new(&output, &editor.pages, ocr::Reader::default(), None)?;
        let (saved, _) = project::open(&output)?;
        assert_eq!(saved[0].lettering, after);
        assert_eq!(saved[0].regions[1].lettering_id, Some(first.id));
        assert_eq!(saved[1].regions, [unrelated]);
        Ok(())
    }

    #[test]
    fn visual_translation_uses_original_page_and_rejects_moved_targets() -> Result<()> {
        use base64::{Engine as _, engine::general_purpose::STANDARD};

        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let folder = tempfile::tempdir()?;
        let file = folder.path().join("original.png");
        let original = RgbaImage::from_fn(160, 100, |x, y| Rgba([x as u8, y as u8, 90, 255]));
        original.save(&file)?;
        let bytes = std::fs::read(&file)?;
        let page = import(&mut editor, &file)?;
        let patch = RgbaImage::from_pixel(40, 20, Rgba([255, 234, 221, 255]));
        let patch_png = google_image::encode_png(&patch, 65_536, &AtomicBool::new(false))?;
        editor.pages[0].clean_patches.push(crate::CleanPatch::stage(
            PixelRect {
                x: 20,
                y: 10,
                width: 40,
                height: 20,
            },
            &patch_png,
            &[255; 40 * 20],
        )?);
        show(&ctx, &mut editor, 0)?;
        editor.add_region([4, 3, 12, 10]);
        editor.regions[0].source = "reference".into();
        editor.add_region([20, 10, 40, 20]);
        editor.regions[1].source = "translate me".into();
        let id = editor.regions[1].id;
        let scope = Scope::Selected(id);
        let check = move |headers: &str, body: &[u8], x: f64| {
            mock_key(headers);
            let request: Value = serde_json::from_slice(body).unwrap();
            let inputs = request["input"].as_array().unwrap();
            assert_eq!(inputs.len(), 4);
            let input: Value = serde_json::from_str(inputs[0]["text"].as_str().unwrap()).unwrap();
            assert_eq!(input["frames"].as_array().unwrap().len(), 2);
            assert_eq!(input["frames"][0]["translate"], false);
            assert_eq!(input["frames"][1]["id"], id.to_string());
            let layout = inputs[1]["text"]
                .as_str()
                .unwrap()
                .split_once(": ")
                .unwrap()
                .1;
            let bounds: Value = serde_json::from_str(layout).unwrap();
            assert_eq!(
                bounds,
                json!([{"id":id,"x":x,"y":0.1,"width":0.25,"height":0.2}])
            );
            assert_eq!(inputs[2]["text"], "Original page overview, context only.");
            assert_eq!(inputs[3]["mime_type"], "image/png");
            assert_eq!(
                STANDARD
                    .decode(inputs[3]["data"].as_str().unwrap())
                    .unwrap(),
                bytes
            );
            assert!(
                request["system_instruction"]
                    .as_str()
                    .unwrap()
                    .contains("Do not transcribe the page again")
            );
        };
        let check_previous = check.clone();
        let (base, handle) = server(vec![
            Box::new(move |headers, body| {
                check_previous(headers, body, 0.125);
                (200, reply(id, "ผลเก่า"))
            }),
            Box::new(move |headers, body| {
                check(headers, body, 0.25);
                (200, reply(id, "ผลใหม่"))
            }),
        ])?;
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        prefs.translate_page_image = true;
        assert!(!prefs.read_overview);

        let target = Target::capture(&editor, page, scope, true)?;
        let chunks = target.chunks()?;
        editor.launch_translation(&ctx, target, chunks, prefs.clone(), replay_client(&base)?);
        editor.regions[1].x = 40;
        poll_until_done(&mut editor);
        assert!(editor.problem && editor.lettering.is_empty());

        let target = Target::capture(&editor, page, scope, true)?;
        let chunks = target.chunks()?;
        editor.launch_translation(&ctx, target, chunks, prefs, replay_client(&base)?);
        poll_until_done(&mut editor);
        handle.join().unwrap();
        assert_eq!(editor.lettering[0].text, "ผลใหม่");
        assert_eq!(editor.lettering[0].x, 40);
        assert_eq!(editor.pages[0].clean_patches.len(), 1);
        editor.undo();
        assert!(editor.lettering.is_empty());
        Ok(())
    }

    #[test]
    fn leaves_manual_edits_and_discarded_jobs_untouched() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fixture.png");
        RgbaImage::new(160, 120).save(&input)?;
        let page = import(&mut editor, &input)?;
        show(&ctx, &mut editor, 0)?;
        let mut frame = Lettering::at(160, 120, 10, 10);
        frame.source = "Original text".into();
        frame.text = "Old text".into();
        let id = frame.id;
        editor.lettering.push(frame);

        let send = |editor: &mut Editor| -> Result<_> {
            let (sender, result) = std::sync::mpsc::channel();
            editor.translation = Some(Job {
                target: Arc::new(Target::capture(editor, page, Scope::Selected(id), false)?),
                reference: None,
                result,
                cancel: Arc::new(AtomicBool::new(false)),
            });
            Ok(sender)
        };
        let completed = |text: &str| {
            Ok(Attempt {
                staged: Staged {
                    next_chunk: 1,
                    outputs: vec![google::Translated {
                        id,
                        text: text.into(),
                        kind: None,
                    }],
                    output_size: text.len(),
                    ..Default::default()
                },
                error: None,
                appearance: HashMap::new(),
            })
        };

        let late = send(&mut editor)?;
        editor.lettering[0].text = "Kept manual text".into();
        late.send(completed("Late translation"))?;
        editor.poll_translation();
        assert_eq!(editor.lettering[0].text, "Kept manual text");
        assert!(editor.problem && editor.undo.is_empty());

        let late = send(&mut editor)?;
        editor.lettering[0].source = "Changed source".into();
        late.send(completed("Wrong source"))?;
        editor.poll_translation();
        assert_eq!(editor.lettering[0].text, "Kept manual text");

        let late = send(&mut editor)?;
        editor.edit_story(Story {
            accumulate: false,
            ..Story::default()
        });
        late.send(completed("Cancelled"))?;
        editor.poll_translation();
        assert_eq!(editor.lettering[0].text, "Kept manual text");
        assert_eq!(editor.status, "หยุดแปลแล้ว");
        assert!(editor.story.memories.is_empty());
        editor.end_edit();

        let target = Target::capture(&editor, page, Scope::Selected(id), false)?;
        let prepared = |text| PreparedTranslation {
            outputs: vec![google::Translated {
                id,
                text,
                kind: None,
            }],
            ..Default::default()
        };
        assert!(
            editor
                .accept_translation(&target, prepared("x".repeat(document::MAX_TEXT + 1)))
                .is_err()
        );
        assert!(editor.undo.is_empty());
        editor.accept_translation(&target, prepared("New standalone translation".into()))?;
        assert_eq!(editor.lettering[0].id, id);
        assert_eq!(editor.lettering[0].source, "Changed source");
        editor.undo();
        assert_eq!(editor.lettering[0].text, "Kept manual text");

        let late = send(&mut editor)?;
        let cancel = Arc::clone(&editor.translation.as_ref().unwrap().cancel);
        editor.clear_document();
        assert!(cancel.load(Ordering::Relaxed));
        assert!(late.send(completed("Old project")).is_err());
        Ok(())
    }

    #[test]
    fn page_translation_waits_for_every_chunk_and_commits_one_undo() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fixture.png");
        RgbaImage::from_pixel(200, 160, Rgba([240, 240, 240, 255])).save(&input)?;
        let page = import(&mut editor, &input)?;
        show(&ctx, &mut editor, 0)?;
        for index in 0..67 {
            editor.add_region([5, 10, 140, 60]);
            editor.regions[index].source = format!("Original {index}");
        }
        editor.regions[66].detection = Some(document::DetectionInfo {
            kind: document::RegionKind::BackgroundText,
            confidence: 0.90,
            balloon: None,
            text_shape: None,
        });
        editor.select_region(editor.regions[0].id, false);
        editor.add_linked_lettering();
        editor.lettering[0].text = "คำแปลเดิม".into();
        editor.select_region(editor.regions[1].id, false);
        editor.add_linked_lettering();
        editor.lettering[1].fill_color = [20, 40, 60, 255];
        editor.lettering[1].x = 15;
        let before_regions = editor.regions.clone();
        let before_lettering = editor.lettering.clone();
        let before_undo = editor.undo.len();
        let targets: Vec<_> = editor.regions.iter().map(|region| region.id).collect();

        let read_request = |body: &[u8]| -> Vec<Value> {
            let request: Value = serde_json::from_slice(body).unwrap();
            let input: Value = serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
            input["frames"].as_array().unwrap().clone()
        };
        let valid_reply = |frames: &[Value]| -> String {
            let items: Vec<_> = frames
                .iter()
                .filter(|frame| frame["translate"] == true)
                .map(|frame| json!({"id":frame["id"], "text":"แปลแล้ว"}))
                .collect();
            let output = json!({"translations":items,"memory":{"summary":"unsupported term","terms":[{"source":"completely unrelated","translation":"ชื่อแต่ง"}]}}).to_string();
            json!({"status":"completed","steps":[{"type":"model_output",
                "content":[{"type":"text","text":output}]}]})
            .to_string()
        };
        let previous = targets[0].to_string();
        let boundary = targets[63].to_string();
        let background = targets[66].to_string();
        let first_chunk = move |headers: &str, body: &[u8]| -> (u16, String) {
            mock_key(headers);
            let frames = read_request(body);
            assert_eq!(frames.len(), CHUNK_FRAMES);
            assert_eq!(frames[0]["id"], previous);
            assert_eq!(frames[0]["existingTranslation"], "คำแปลเดิม");
            assert_eq!(frames[0]["translate"], false);
            assert!(frames[1..].iter().all(|frame| frame["translate"] == true));
            (200, valid_reply(&frames))
        };
        let (reached, second_request) = std::sync::mpsc::channel();
        let (release, wait) = std::sync::mpsc::channel();
        let (base, handle) = server(vec![
            Box::new(first_chunk.clone()),
            Box::new(move |_, _| {
                reached.send(()).unwrap();
                wait.recv_timeout(Duration::from_secs(8)).unwrap();
                (200, reply(Uuid::new_v4(), "Unexpected ID"))
            }),
            Box::new(first_chunk),
            Box::new(move |headers, body| {
                mock_key(headers);
                let frames = read_request(body);
                assert_eq!(frames.len(), 4);
                assert_eq!(frames[0]["id"], boundary);
                assert_eq!(frames[0]["translate"], false);
                assert_eq!(frames[1]["translate"], true);
                assert_eq!(frames[2]["translate"], true);
                assert_eq!(frames[3]["id"], background);
                assert_eq!(frames[3]["translate"], false);
                (200, valid_reply(&frames))
            }),
        ])?;

        let target = Target::capture(&editor, page, Scope::Page, false)?;
        let chunks = target.chunks()?;
        editor.launch_translation(&ctx, target, chunks, prefs.clone(), replay_client(&base)?);
        second_request.recv_timeout(Duration::from_secs(8))?;
        editor.poll_translation();
        assert!(editor.translation.is_some());
        assert_eq!(editor.lettering, before_lettering);
        assert_eq!(editor.regions, before_regions);
        release.send(())?;
        poll_until_done(&mut editor);
        assert!(editor.problem && editor.status.contains("ชุด 2/2"));
        assert_eq!(editor.lettering, before_lettering);
        assert_eq!(editor.regions, before_regions);
        assert_eq!(editor.undo.len(), before_undo);

        let target = Target::capture(&editor, page, Scope::Page, false)?;
        let chunks = target.chunks()?;
        editor.launch_translation(&ctx, target, chunks, prefs, replay_client(&base)?);
        poll_until_done(&mut editor);
        handle.join().unwrap();
        assert!(!editor.problem, "{}", editor.status);
        assert_eq!(editor.undo.len(), before_undo + 1);
        assert_eq!(editor.lettering.len(), 66);
        assert_eq!(editor.lettering[0], before_lettering[0]);
        let mut filled = before_lettering[1].clone();
        filled.text = "แปลแล้ว".into();
        assert_eq!(editor.lettering[1], filled);
        assert!(
            editor.lettering[2..]
                .iter()
                .all(|frame| frame.text == "แปลแล้ว")
        );
        assert!(editor.regions[66].lettering_id.is_none());
        assert!(Target::capture(&editor, page, Scope::Page, false).is_err());
        let after = editor.lettering.clone();
        let after_regions = editor.regions.clone();
        let record = editor.story.memories[&page].clone();
        assert!(record.memory.summary.starts_with("อ้างอิงต้นฉบับ"));
        assert_eq!(record.source_stamp, story::source_stamp(&editor, page));
        editor.undo();
        assert!(!editor.story.memories.contains_key(&page));
        assert_eq!(editor.lettering, before_lettering);
        assert_eq!(editor.regions, before_regions);
        editor.redo();
        assert_eq!(editor.lettering, after);
        assert_eq!(editor.regions, after_regions);
        editor.remember_edits();
        assert_eq!(editor.story.memories[&page], record);
        let output = directory.path().join("translated-page.mzk");
        project::save_new(
            &output,
            &editor.pages,
            (ocr::Reader::default(), &editor.story),
            None,
        )?;
        let (saved, metadata) = project::open(&output)?;
        assert_eq!(metadata.story.memories[&page], record);
        assert_eq!(saved[0].lettering, after);
        assert_eq!(saved[0].regions, after_regions);
        Ok(())
    }

    #[test]
    fn guided_translation_preserves_artwork_text_and_leaves_fit_for_its_own_step() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("chapter.png");
        RgbaImage::new(640, 300).save(&path)?;
        let page = import(&mut editor, &path)?;
        show(&ctx, &mut editor, 0)?;
        editor.add_region([5, 5, 90, 30]);
        editor.regions[0].source = "Shop sign".into();
        editor.regions[0].detection = Some(document::DetectionInfo {
            kind: RegionKind::FreeText,
            confidence: 0.9,
            balloon: None,
            text_shape: None,
        });
        editor.add_region([5, 55, 90, 30]);
        editor.regions[1].source = "Long dialogue".into();
        let mut target = Target::capture(&editor, page, Scope::Page, false)?;
        target.guided = true;
        let prepared = PreparedTranslation {
            outputs: vec![
                google::Translated {
                    id: editor.regions[0].id,
                    text: "ป้ายร้าน".into(),
                    kind: Some(RegionKind::BackgroundText),
                },
                google::Translated {
                    id: editor.regions[1].id,
                    text: "สักสองหรือสามเดือนก่อนมั้ง? ".repeat(8),
                    kind: None,
                },
            ],
            ..Default::default()
        };
        assert!(editor.accept_translation(&target, prepared)?);
        assert_eq!(
            editor.regions[0].detection.as_ref().unwrap().kind,
            RegionKind::BackgroundText
        );
        assert!(editor.regions[0].lettering_id.is_none());
        assert_eq!(editor.lettering.len(), 1);
        assert_eq!(
            editor.lettering[0].size,
            Lettering::at(640, 300, 5, 55).size
        );
        editor.undo();
        assert!(editor.lettering.is_empty());
        assert_eq!(
            editor.regions[0].detection.as_ref().unwrap().kind,
            RegionKind::FreeText
        );
        Ok(())
    }

    #[test]
    fn chunks_keep_reference_neighbors_when_limits_allow() {
        let contexts = |sizes: &[usize]| {
            chunk_ranges(sizes)
                .into_iter()
                .map(|chunk| chunk.context)
                .collect::<Vec<_>>()
        };
        assert_eq!(contexts(&[100, 19_900, 90, 12]), [0..2, 2..4]);
        assert_eq!(contexts(&[1, 19_990, 9, 20]), [0..3, 2..4]);
        assert_eq!(contexts(&[1; 65]), [0..64, 63..65]);
    }
}
