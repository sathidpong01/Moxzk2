use super::{
    Editor, Lettering, ObjectChange, ObjectSelection, background,
    document::{self, Result},
    google::{self, CHUNK_CHARACTERS, CHUNK_FRAMES, Dialogue, Google},
    google_preferences::{self as prefs, Preferences},
    take_result,
};
use eframe::egui;
use std::{
    collections::{HashMap, HashSet},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
    time::Duration,
};
use uuid::Uuid;

#[derive(PartialEq, Eq)]
struct Target {
    page: Uuid,
    id: Uuid,
    lettering: Option<Uuid>,
    dialogue: Vec<Dialogue>,
}

impl Target {
    fn capture(editor: &Editor, page: Uuid, id: Uuid) -> Result<Self> {
        let regions = editor
            .page_regions(page)
            .ok_or("หน้าที่เลือกไม่อยู่ในโปรเจกต์แล้ว")?;
        let lettering = editor
            .page_lettering(page)
            .ok_or("หน้าที่เลือกไม่อยู่ในโปรเจกต์แล้ว")?;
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

        let frames: Vec<_> = regions
            .iter()
            .filter(|region| !region.source.trim().is_empty())
            .map(|region| {
                let output = region.lettering_id.and_then(|id| by_id.get(&id));
                (
                    region.id,
                    region.source.as_str(),
                    output.map_or("", |frame| frame.text.as_str()),
                    region.lettering_id,
                )
            })
            .chain(standalone.into_iter().map(|frame| {
                (
                    frame.id,
                    frame.source.as_str(),
                    frame.text.as_str(),
                    Some(frame.id),
                )
            }))
            .collect();
        let selected = frames
            .iter()
            .position(|frame| frame.0 == id)
            .ok_or("ใส่ข้อความต้นฉบับให้กรอบที่เลือกก่อนแปล")?;
        let sizes: Vec<_> = frames
            .iter()
            .map(|(_, source, text, _)| source.encode_utf16().count() + text.encode_utf16().count())
            .collect();
        if sizes.iter().any(|&size| size > CHUNK_CHARACTERS) {
            return Err("กรอบหนึ่งยาวเกิน 20,000 ตัวอักษร · ย่อหรือแยกข้อความก่อนแปล".into());
        }
        let range = selected_chunk(&sizes, selected);
        let dialogue = frames[range]
            .iter()
            .map(|&(frame, source, existing, _)| Dialogue {
                id: frame,
                source: source.to_owned(),
                existing_translation: existing.to_owned(),
                translate: frame == id,
            })
            .collect();
        Ok(Self {
            page,
            id,
            lettering: frames[selected].3,
            dialogue,
        })
    }
}

fn selected_chunk(sizes: &[usize], selected: usize) -> std::ops::Range<usize> {
    let mut start = 0;
    let mut end = sizes.len();
    let mut used = 0;
    for (index, &size) in sizes.iter().enumerate() {
        if index - start == CHUNK_FRAMES || used + size > CHUNK_CHARACTERS {
            if selected < index {
                end = index;
                break;
            }
            start = index;
            used = 0;
        }
        used += size;
    }
    if start > 0 && end - start < CHUNK_FRAMES && used + sizes[start - 1] <= CHUNK_CHARACTERS {
        start -= 1;
        used += sizes[start];
    }
    if end < sizes.len() && end - start < CHUNK_FRAMES && used + sizes[end] <= CHUNK_CHARACTERS {
        end += 1;
    }
    start..end
}

pub(super) struct Job {
    target: Target,
    result: Receiver<std::result::Result<Vec<google::Translated>, String>>,
    cancel: Arc<AtomicBool>,
}

impl Job {
    pub(super) fn can_stop(&self) -> bool {
        !self.cancel.load(Ordering::Relaxed)
    }
}

impl Drop for Job {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

impl Editor {
    fn page_lettering(&self, page: Uuid) -> Option<&[Lettering]> {
        if self.current_page() == Some(page) {
            Some(&self.lettering)
        } else {
            self.pages
                .iter()
                .find(|item| item.id == page)
                .map(|item| item.lettering.as_slice())
        }
    }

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

    fn can_translate_selected(&self) -> bool {
        self.translation.is_none()
            && !self.file_operation_running()
            && !self.batch_running()
            && self.ocr.is_none()
            && self.detection.is_none()
            && !self.google_settings.open
            && self
                .selected_source_for_translation()
                .is_some_and(|(_, source)| !source.trim().is_empty())
    }

    pub(super) fn translate_selected_button(&mut self, ui: &mut egui::Ui, icon: bool) {
        let name = "แปลกรอบที่เลือก";
        let button = if icon {
            super::icon_action(egui::include_image!("../assets/translate.svg"), name)
        } else {
            egui::Button::new("แปลกรอบนี้ · Google")
        };
        if ui
            .add_enabled(self.can_translate_selected(), button)
            .on_hover_text("ส่งต้นฉบับและบทสนทนาอ้างอิงจากหน้านี้ไป Google Gemini API")
            .clicked()
        {
            self.begin_selected_translation(ui.ctx());
        }
    }

    fn begin_selected_translation(&mut self, ctx: &egui::Context) {
        if !self.can_translate_selected() {
            return;
        }
        self.finish_drag();
        self.end_edit();
        let Some((page, (id, _))) = self
            .current_page()
            .zip(self.selected_source_for_translation())
        else {
            return;
        };
        let prepared = Target::capture(self, page, id).and_then(|target| {
            Ok(prefs::saved_translation()?.map(|(prefs, client)| (target, prefs, client)))
        });
        match prepared {
            Ok(Some((target, prefs, client))) => {
                self.launch_translation(ctx, target, prefs, client)
            }
            Ok(None) => self.open_google_settings(),
            Err(error) => self.message(format!("เริ่มแปลไม่ได้ · {error}"), true),
        }
    }

    fn launch_translation(
        &mut self,
        ctx: &egui::Context,
        target: Target,
        prefs: Preferences,
        client: Google,
    ) {
        let dialogue = target.dialogue.clone();
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        let result = background(ctx, move || {
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()?;
            runtime.block_on(client.translate(
                &prefs.model,
                &prefs.thinking,
                prefs.language,
                &dialogue,
                Duration::from_secs(prefs.timeout_seconds),
                &token,
            ))
        });
        self.translation = Some(Job {
            target,
            result,
            cancel,
        });
        self.message("กำลังแปลกรอบที่เลือก · แก้ข้อความหรือเปลี่ยนหน้าได้", false);
    }

    pub(super) fn stop_translation(&mut self) {
        if let Some(job) = &self.translation {
            job.cancel.store(true, Ordering::Relaxed);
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
        let Some(result) = take_result(&job.result) else {
            return;
        };
        let job = self.translation.take().unwrap();
        if !job.can_stop() {
            self.message("หยุดแปลแล้ว", false);
            return;
        }
        let result = result.and_then(|mut replies| {
            if replies.len() != 1 || replies[0].id != job.target.id {
                return Err("คำตอบไม่มีผลสำหรับกรอบที่เลือก".into());
            }
            self.accept_translation(&job.target, replies.remove(0).text)
                .map_err(|error| error.to_string())
        });
        match result {
            Ok(false) => self.message("แปลกรอบที่เลือกแล้ว · Ctrl+Z เพื่อเลิกทำ", false),
            Ok(true) => self.message("แปลแล้ว แต่ข้อความล้นกรอบ · ขยายกรอบหรือปรับขนาดอักษร", true),
            Err(error) => self.message(format!("ไม่ได้ใช้ผลแปล · {error}"), true),
        }
    }

    fn accept_translation(&mut self, target: &Target, text: String) -> Result<bool> {
        if Target::capture(self, target.page, target.id).as_ref().ok() != Some(target) {
            return Err("ต้นฉบับ บริบท หรือคำแปลเดิมเปลี่ยนไประหว่างรอ".into());
        }
        if text.trim().is_empty() || text.chars().count() > document::MAX_TEXT {
            return Err("คำแปลว่างหรือยาวเกินขนาดที่กล่องรองรับ".into());
        }

        let page = self
            .pages
            .iter()
            .find(|page| page.id == target.page)
            .unwrap();
        let active = self.current_page() == Some(target.page);
        let selection = if active {
            self.selection()
        } else {
            self.histories
                .get(&target.page)
                .map(|history| history.selection.clone())
                .unwrap_or_default()
        };
        let lettering = self.page_lettering(target.page).unwrap();
        if let Some(id) = target.lettering {
            let (index, before) = lettering
                .iter()
                .enumerate()
                .find(|(_, frame)| frame.id == id)
                .ok_or("กล่องคำแปลเดิมถูกนำออกแล้ว")?;
            let mut frame = before.clone();
            if frame.text == text {
                return Ok(self.renderer.overflows(&frame));
            }
            frame.text = text;
            let overflow = self.renderer.overflows(&frame);
            self.commit_objects_on(
                target.page,
                ObjectChange::Replace(vec![(index, frame)]),
                ObjectChange::Unchanged,
                selection,
            );
            return Ok(overflow);
        }
        let count = lettering.len();
        if count >= document::MAX_LETTERING_PER_PAGE {
            return Err("จำนวนกล่องข้อความในหน้านี้เต็มแล้ว".into());
        }
        let (index, region) = self
            .page_regions(target.page)
            .unwrap()
            .iter()
            .enumerate()
            .find(|(_, region)| region.id == target.id)
            .ok_or("กรอบต้นฉบับถูกนำออกแล้ว")?;
        let mut region = region.clone();
        let (width, height) = page.dimensions();
        let mut frame = Lettering::at(width, height, region.x, region.y);
        (frame.width, frame.height) = (region.width, region.height);
        frame.text = text;
        let overflow = !self.renderer.fit(&mut frame);
        region.lettering_id = Some(frame.id);
        let selection = if selection.region == Some(region.id) {
            ObjectSelection::lettering(frame.id)
        } else {
            selection
        };
        self.commit_objects_on(
            target.page,
            ObjectChange::Insert(vec![(count, frame)]),
            ObjectChange::Replace(vec![(index, region)]),
            selection,
        );
        Ok(overflow)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{ProjectPage, ocr, project};
    use google::tests::{mock_key, replay_client, server};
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

        let (base, handle) = server(vec![
            Box::new(move |headers, body| {
                mock_key(headers);
                let request: Value = serde_json::from_slice(body).unwrap();
                assert_eq!(request["model"], "gemini-3.8-flash");
                assert_eq!(request["store"], false);
                let input: Value =
                    serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
                assert_eq!(input["frames"][0]["id"], context.to_string());
                assert_eq!(input["frames"][0]["source"], "Context from this page");
                assert_eq!(input["frames"][0]["translate"], false);
                assert_eq!(input["frames"][1]["id"], selected.to_string());
                assert_eq!(input["frames"][1]["source"], "Translate me");
                assert_eq!(input["frames"][1]["translate"], true);
                assert_eq!(input["frames"].as_array().unwrap().len(), 2);
                (200, reply(selected, "ลองแปลดู"))
            }),
            Box::new(move |_, body| {
                let request: Value = serde_json::from_slice(body).unwrap();
                let input: Value =
                    serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
                assert_eq!(input["frames"][1]["id"], selected.to_string());
                assert_eq!(input["frames"][1]["existingTranslation"], "ลองแปลดู");
                (200, reply(selected, "คำแปลรอบสอง"))
            }),
        ])?;
        let target = Target::capture(&editor, page, selected)?;
        editor.launch_translation(&ctx, target, prefs.clone(), replay_client(&base)?);
        show(&ctx, &mut editor, 1)?;
        editor.add_region([4, 4, 45, 20]);
        editor.regions[0].source = "Private other page".into();
        let unrelated = editor.regions[0].clone();
        poll_until_done(&mut editor);
        assert_eq!(editor.current_page(), Some(other));
        assert_eq!(editor.regions.as_slice(), std::slice::from_ref(&unrelated));
        assert!(editor.lettering.is_empty());
        show(&ctx, &mut editor, 0)?;
        assert!(editor.regions[0].lettering_id.is_none());
        assert_eq!(editor.regions[1].lettering_id, editor.single_selection());
        let first = editor.lettering[0].clone();
        assert_eq!(first.text, "ลองแปลดู");
        assert_eq!(
            (first.x, first.y, first.width, first.height),
            (18, 90, 140, 80)
        );
        editor.undo();
        assert!(editor.lettering.is_empty() && editor.regions[1].lettering_id.is_none());
        editor.redo();

        editor.lettering[0].fill_color = [22, 130, 120, 255];
        editor.lettering[0].outline = 2;
        editor.lettering[0].size = 17;
        editor.lettering[0].x = 21;
        editor.lettering.push(Lettering::at(240, 200, 4, 10));
        let before = editor.lettering.clone();
        let target = Target::capture(&editor, page, selected)?;
        editor.launch_translation(&ctx, target, prefs, replay_client(&base)?);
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
                target: Target::capture(editor, page, id)?,
                result,
                cancel: Arc::new(AtomicBool::new(false)),
            });
            Ok(sender)
        };
        let late = send(&mut editor)?;
        editor.lettering[0].text = "Kept manual text".into();
        late.send(Ok(vec![google::Translated {
            id,
            text: "Late translation".into(),
        }]))?;
        editor.poll_translation();
        assert_eq!(editor.lettering[0].text, "Kept manual text");
        assert!(editor.problem && editor.undo.is_empty());

        let late = send(&mut editor)?;
        editor.lettering[0].source = "Changed source".into();
        late.send(Ok(vec![google::Translated {
            id,
            text: "Wrong source".into(),
        }]))?;
        editor.poll_translation();
        assert_eq!(editor.lettering[0].text, "Kept manual text");

        let late = send(&mut editor)?;
        editor.stop_translation();
        late.send(Ok(vec![google::Translated {
            id,
            text: "Cancelled".into(),
        }]))?;
        editor.poll_translation();
        assert_eq!(editor.lettering[0].text, "Kept manual text");
        assert_eq!(editor.status, "หยุดแปลแล้ว");

        let target = Target::capture(&editor, page, id)?;
        assert!(
            editor
                .accept_translation(&target, "x".repeat(document::MAX_TEXT + 1))
                .is_err()
        );
        assert!(editor.undo.is_empty());
        editor.accept_translation(&target, "New standalone translation".into())?;
        assert_eq!(editor.lettering[0].id, id);
        assert_eq!(editor.lettering[0].source, "Changed source");
        editor.undo();
        assert_eq!(editor.lettering[0].text, "Kept manual text");

        let late = send(&mut editor)?;
        let cancel = Arc::clone(&editor.translation.as_ref().unwrap().cancel);
        editor.clear_document();
        assert!(cancel.load(Ordering::Relaxed));
        assert!(
            late.send(Ok(vec![google::Translated {
                id,
                text: "Old project".into()
            }]))
            .is_err()
        );
        Ok(())
    }

    #[test]
    fn selected_chunk_keeps_reference_neighbors_when_limits_allow() {
        assert_eq!(selected_chunk(&[100, 19_900, 90, 12], 1), 0..2);
        assert_eq!(selected_chunk(&[100, 19_900, 90, 12], 2), 2..4);
        assert_eq!(selected_chunk(&[1, 19_990, 9, 20], 3), 2..4);
        assert_eq!(selected_chunk(&[1; 65], 63), 0..64);
        assert_eq!(selected_chunk(&[1; 65], 64), 63..65);
    }
}
