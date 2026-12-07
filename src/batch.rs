use super::ProjectPage;
use eframe::egui;
use std::{
    collections::HashSet,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
};
use uuid::Uuid;

pub(super) struct Active<T> {
    pub index: usize,
    pub result: Receiver<Result<T, String>>,
    pub cancel: Arc<AtomicBool>,
}

impl<T> Drop for Active<T> {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

pub(super) fn choose_pages(
    ctx: &egui::Context,
    title: &str,
    action: &str,
    pages: &[ProjectPage],
    pending: &mut Option<HashSet<Uuid>>,
) -> Option<HashSet<Uuid>> {
    let mut chosen = pending.take()?;
    let mut start = false;
    let mut close = false;
    let modal = egui::Modal::new(egui::Id::unique(title)).show(ctx, |ui| {
        ui.set_width(360.0);
        ui.heading(title);
        ui.horizontal(|ui| {
            if ui.button("เลือกทุกหน้า").clicked() {
                chosen = pages.iter().map(|page| page.id).collect();
            }
            if ui.button("ล้างที่เลือก").clicked() {
                chosen.clear();
            }
        });
        let row_height = ui.spacing().interact_size.y;
        egui::ScrollArea::vertical().max_height(290.0).show_rows(
            ui,
            row_height,
            pages.len(),
            |ui, rows| {
                for index in rows {
                    let page = &pages[index];
                    let mut included = chosen.contains(&page.id);
                    if ui
                        .checkbox(&mut included, format!("หน้า {} · {}", index + 1, page.name))
                        .changed()
                    {
                        if included {
                            chosen.insert(page.id);
                        } else {
                            chosen.remove(&page.id);
                        }
                    }
                }
            },
        );
        ui.horizontal(|ui| {
            start = ui
                .add_enabled(
                    !chosen.is_empty(),
                    egui::Button::new(format!("{action} {} หน้า", chosen.len())),
                )
                .clicked();
            close = ui.button("ยกเลิก").clicked();
        });
    });
    if start {
        return Some(chosen);
    }
    if !close && !modal.should_close() {
        *pending = Some(chosen);
    }
    None
}
