use super::{Editor, background, batch, egui, take_result};
use crate::document::{Lettering, TextRenderer};
use std::{
    collections::HashSet,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
};
use uuid::Uuid;

#[derive(Default)]
struct Sizes {
    changed: Vec<(Uuid, u32)>,
    failed: usize,
}

pub(super) struct SelectedFit {
    page: Uuid,
    order: u64,
    selected: HashSet<Uuid>,
    obsolete: bool,
    work: batch::Active<Sizes>,
}

fn measure(renderer: &mut TextRenderer, frames: Vec<Lettering>, cancel: &AtomicBool) -> Sizes {
    let mut result = Sizes::default();
    for mut frame in frames {
        if cancel.load(Ordering::Relaxed) {
            return Sizes::default();
        }
        let original = frame.size;
        if !renderer.fit(&mut frame) {
            result.failed += 1;
        } else if frame.size != original {
            result.changed.push((frame.id, frame.size));
        }
    }
    result
}

impl Editor {
    pub(super) fn selected_fit_button(&mut self, ui: &mut egui::Ui) {
        let running = self.selected_fit.is_some();
        let label = if running {
            "หยุดจัดข้อความ"
        } else {
            "จัดข้อความให้พอดี"
        };
        let response = ui.add_enabled(
            running || !self.file_operation_running() && !self.guided_fit_running(),
            egui::Button::new(label),
        );
        if self.focus_fit.is_some()
            && self.focus_fit == self.current_page().zip(self.single_selection())
        {
            response.request_focus();
            response.scroll_to_me(Some(egui::Align::Center));
            self.focus_fit = None;
        }
        if response.clicked() {
            if running {
                self.stop_selected_fit(false);
            } else {
                self.start_selected_fit(ui.ctx());
            }
        }
    }

    pub(super) fn start_selected_fit(&mut self, ctx: &egui::Context) {
        if self.selected_fit.is_some() || self.file_operation_running() || self.guided_fit_running()
        {
            return;
        }
        self.cancel_drag();
        self.end_edit();
        let Some(page) = self.current_page() else {
            return;
        };
        let frames: Vec<_> = self
            .selected_frames()
            .map(|(_, frame)| frame.clone())
            .collect();
        if frames.is_empty() {
            return;
        }
        let count = frames.len();
        let cancel = Arc::new(AtomicBool::new(false));
        let signal = Arc::clone(&cancel);
        self.selected_fit = Some(SelectedFit {
            page,
            order: self.history_order,
            selected: self.selected.clone(),
            obsolete: false,
            work: batch::Active {
                index: 0,
                cancel,
                result: background(ctx, move || {
                    Ok(measure(&mut TextRenderer::new(), frames, &signal))
                }),
            },
        });
        self.message(format!("กำลังจัดข้อความให้พอดี {count} กรอบ"), false);
    }

    pub(super) fn stop_selected_fit(&mut self, obsolete: bool) {
        if let Some(job) = &mut self.selected_fit {
            job.obsolete |= obsolete;
            job.work.cancel.store(true, Ordering::Relaxed);
        }
    }

    pub(super) fn poll_selected_fit(&mut self) {
        let Some(job) = &self.selected_fit else {
            return;
        };
        let stale = self.current_page() != Some(job.page)
            || self.selected != job.selected
            || self.history_order != job.order
            || self.drag.is_some()
            || self.pending_edit.is_some()
            || self.opening.is_some();
        if stale {
            self.stop_selected_fit(true);
        }
        let Some(result) = self
            .selected_fit
            .as_ref()
            .and_then(|job| take_result(&job.work.result))
        else {
            return;
        };
        let job = self.selected_fit.take().unwrap();
        if job.obsolete {
            self.message("ไม่ได้ใช้ผลจัดข้อความ · งานหรือกรอบที่เลือกเปลี่ยนแล้ว", false);
            return;
        }
        if job.work.cancel.load(Ordering::Relaxed) {
            self.message("หยุดจัดข้อความแล้ว", false);
            return;
        }
        match result {
            Ok(result) => self.apply_selected_sizes(result),
            Err(error) => self.message(format!("จัดข้อความไม่สำเร็จ · {error}"), true),
        }
    }

    fn apply_selected_sizes(&mut self, result: Sizes) {
        let mut before = Vec::new();
        for (id, size) in result.changed {
            if let Some(index) = self.lettering_index(id) {
                let frame = &mut self.lettering[index];
                if frame.size != size {
                    before.push((index, frame.clone()));
                    frame.size = size;
                }
            }
        }
        let changed = before.len();
        self.record_frame_changes(before);
        if result.failed > 0 {
            self.message(
                format!("ย่ออักษร {changed} กรอบ · ยังไม่พอดี {} กรอบ", result.failed),
                true,
            );
        } else if changed > 0 {
            self.message(
                format!("จัดข้อความให้พอดีแล้ว {changed} กรอบ · Ctrl+Z ย้อนทั้งชุด"),
                false,
            );
        } else {
            self.message("ทุกกรอบพอดีแล้ว", false);
        }
    }

    // The screenshot probe needs synchronous setup before its first frame.
    pub(super) fn fit_probe_text(&mut self) {
        let frames = self
            .selected_frames()
            .map(|(_, frame)| frame.clone())
            .collect();
        let result = measure(&mut self.renderer, frames, &AtomicBool::new(false));
        self.apply_selected_sizes(result);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{ProjectPage, document::Result, project};
    use std::time::{Duration, Instant};

    fn wait_for_fit(editor: &mut Editor) {
        let deadline = Instant::now() + Duration::from_secs(10);
        while editor.selected_fit.is_some() {
            editor.poll_selected_fit();
            assert!(Instant::now() < deadline);
            std::thread::sleep(Duration::from_millis(2));
        }
    }

    #[test]
    fn selected_fit_keeps_unfit_frames_and_rejects_cancelled_or_stale_work() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fit.png");
        image::RgbaImage::new(500, 400).save(&input)?;
        let mut page = ProjectPage::import(&input)?;
        let mut fit = Lettering::at(500, 400, 20, 20);
        fit.text = "ภาษาไทย หลายคำในกรอบ".into();
        fit.size = 100;
        fit.width = 180;
        fit.height = 75;
        let mut unfit = Lettering::at(500, 400, 20, 120);
        unfit.text = "ล้น".into();
        unfit.size = 80;
        unfit.width = 2;
        unfit.height = 2;
        let original = vec![fit.clone(), unfit.clone()];
        page.lettering = original.clone();
        let id = page.id;
        let artwork = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.select_all_lettering();
        editor.start_selected_fit(&ctx);
        wait_for_fit(&mut editor);
        assert!(editor.lettering[0].size < fit.size);
        assert!(!editor.renderer.overflows(&editor.lettering[0]));
        assert_eq!(editor.lettering[1], unfit);
        assert!(editor.renderer.overflows(&editor.lettering[1]));
        assert!(editor.problem);
        assert_eq!(editor.undo.len(), 1);
        editor.undo();
        assert_eq!(editor.lettering, original);

        editor.start_selected_fit(&ctx);
        editor.stop_selected_fit(false);
        wait_for_fit(&mut editor);
        assert_eq!(editor.lettering, original);
        assert!(editor.undo.is_empty());

        editor.start_selected_fit(&ctx);
        editor.select_lettering(Some(unfit.id), false);
        editor.select_all_lettering();
        wait_for_fit(&mut editor);
        assert_eq!(editor.lettering, original);
        assert!(editor.undo.is_empty());
        Ok(())
    }
}
