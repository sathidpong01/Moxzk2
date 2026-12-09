use super::google_ocr::CropInput;
use super::{
    Editor, background, document, google, google_credential as credential,
    google_preferences::{self as prefs, Preferences, Profile},
    take_result,
};
use eframe::egui;
use std::{
    collections::BTreeMap,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
    time::Duration,
};
use uuid::Uuid;

#[derive(Default)]
pub(super) struct GoogleSettings {
    pub open: bool,
    saved: Option<Preferences>,
    prefs: Preferences,
    key: String,
    keys: BTreeMap<Uuid, Option<String>>,
    has_saved_key: bool,
    models: BTreeMap<Uuid, Vec<String>>,
    confirmation: Option<Delete>,
    job: Option<Job>,
    status: String,
    error: bool,
}

struct Job {
    result: Receiver<Result<Output, String>>,
    cancel: Arc<AtomicBool>,
}

impl Drop for Job {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

#[derive(Clone, Copy)]
enum Action {
    List,
    Test,
    Image,
}

#[derive(Clone, Copy)]
enum Delete {
    Key,
    Profile,
}

enum Output {
    Models(Vec<String>),
    Translation(String),
    Reading(String),
}

impl GoogleSettings {
    pub(super) fn busy(&self) -> bool {
        self.job.is_some()
    }

    pub(super) fn stop_or_close(&mut self) {
        if let Some(job) = &self.job {
            job.cancel.store(true, Ordering::Relaxed);
            self.status = "กำลังหยุดคำขอ Google…".into();
        } else {
            *self = Self::default();
        }
    }

    fn selected_profile(&self) -> &Profile {
        self.prefs
            .profiles
            .iter()
            .find(|p| p.id == self.prefs.active_profile)
            .expect("settings always have a selected profile")
    }

    fn select_profile(&mut self, id: Uuid) {
        self.prefs.active_profile = id;
        self.confirmation = None;
        self.key = self
            .keys
            .get(&id)
            .and_then(|key| key.clone())
            .unwrap_or_default();
        let target = prefs::credential_target(credential::GOOGLE, id);
        self.has_saved_key = false;
        self.error = false;
        self.status.clear();
        match credential::read(&target) {
            Ok(key) => self.has_saved_key = key.is_some(),
            Err(error) => self.show_error(&error),
        }
    }

    fn show_error(&mut self, error: &dyn std::fmt::Display) {
        self.error = true;
        self.status = error.to_string();
    }

    fn add_profile(&mut self) {
        let id = Uuid::new_v4();
        let name = (self.prefs.profiles.len() + 1..)
            .map(|number| format!("โปรไฟล์ {number}"))
            .find(|name| {
                !self
                    .prefs
                    .profiles
                    .iter()
                    .any(|profile| profile.name.trim() == name)
            })
            .expect("bounded profile count");
        self.prefs.profiles.push(Profile { id, name });
        self.select_profile(id);
    }

    fn edit_key(&mut self) {
        let id = self.prefs.active_profile;
        self.models.remove(&id);
        if !self.key.trim().is_empty() {
            self.keys.insert(id, Some(self.key.trim().into()));
        } else if self.keys.get(&id).is_some_and(Option::is_some) {
            self.keys.remove(&id);
        }
    }

    fn confirm_delete(&mut self, kind: Delete) {
        let id = self.prefs.active_profile;
        self.confirmation = None;
        self.key.clear();
        self.models.remove(&id);
        match kind {
            Delete::Key => {
                self.keys.insert(id, None);
            }
            Delete::Profile => {
                self.keys.remove(&id);
                self.prefs.profiles.retain(|p| p.id != id);
                self.select_profile(self.prefs.profiles[0].id);
            }
        }
        self.error = false;
        self.status = "จะลบเมื่อกดบันทึกการตั้งค่า".into();
    }

    fn draft_key(&self, prefix: &str) -> document::Result<Option<String>> {
        let id = self.prefs.active_profile;
        match self.keys.get(&id) {
            Some(key) => Ok(key.clone()),
            None => credential::read(&prefs::credential_target(prefix, id)),
        }
    }

    fn start(&mut self, ctx: &egui::Context, action: Action, crop: Option<CropInput>) {
        if self.job.is_some() {
            return;
        }
        let prefs = self.prefs.clone();
        let key = match self.draft_key(credential::GOOGLE) {
            Ok(Some(key)) if google::valid_key(&key) => key,
            Ok(_) => {
                self.show_error(&"ใส่ Google API key ที่ถูกต้องให้โปรไฟล์นี้ก่อนทำรายการ");
                return;
            }
            Err(error) => {
                self.show_error(&error);
                return;
            }
        };
        let ready = match action {
            Action::List => true,
            Action::Test => !prefs.model.is_empty() && prefs.check().is_ok(),
            Action::Image => {
                !prefs.reader().0.is_empty() && prefs.check().is_ok() && crop.is_some()
            }
        };
        if !ready {
            let message = match action {
                Action::Image => "เลือกกรอบต้นฉบับ โมเดลอ่านภาพ และระดับความคิดก่อนทดสอบ",
                _ => "เลือกโมเดลและระดับความคิดก่อนทดสอบ",
            };
            self.show_error(&message);
            return;
        }
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        self.error = false;
        self.status = match action {
            Action::List => "กำลังโหลดรายชื่อโมเดลจาก Google…".into(),
            Action::Test => "กำลังทดสอบด้วยข้อความตัวอย่าง…".into(),
            Action::Image => "กำลังทดสอบอ่านภาพต้นฉบับ…".into(),
        };
        let result = background(ctx, move || {
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()?;
            runtime.block_on(async {
                let client = google::Google::new(&key)?;
                match action {
                    Action::List => Ok(Output::Models(client.models(&token).await?)),
                    Action::Test => Ok(Output::Translation(
                        client
                            .test_text(
                                &prefs.model,
                                &prefs.thinking,
                                prefs.language,
                                Duration::from_secs(prefs.timeout_seconds),
                                &token,
                            )
                            .await?,
                    )),
                    Action::Image => {
                        let input = crop.ok_or("ไม่พบกรอบต้นฉบับสำหรับทดสอบ")?;
                        let draft = input.read(&prefs, &client, &token).await?;
                        Ok(Output::Reading(draft.text))
                    }
                }
            })
        });
        self.job = Some(Job { result, cancel });
    }
}

impl Editor {
    pub(super) fn open_google_settings(&mut self) {
        if self.file_operation_running() || self.batch_running() {
            return;
        }
        self.google_settings = GoogleSettings {
            open: true,
            ..Default::default()
        };
        match prefs::preferences_path().and_then(|path| prefs::read_preferences(&path)) {
            Ok(preferences) => {
                let id = preferences.active_profile;
                self.google_settings.prefs = preferences.clone();
                self.google_settings.saved = Some(preferences);
                self.google_settings.select_profile(id);
            }
            Err(error) => self.google_settings.show_error(&error),
        }
    }

    pub(super) fn poll_google_settings(&mut self) {
        let settings = &mut self.google_settings;
        let Some(job) = &settings.job else { return };
        let Some(result) = take_result(&job.result) else {
            return;
        };
        let cancelled = job.cancel.load(Ordering::Relaxed);
        settings.job = None;
        if cancelled {
            settings.status = "หยุดคำขอ Google แล้ว".into();
            return;
        }
        match result {
            Ok(Output::Models(names)) => {
                settings.status = format!("โหลดรายชื่อแล้ว {} โมเดล", names.len());
                settings.models.insert(settings.prefs.active_profile, names);
            }
            Ok(Output::Translation(text)) => {
                let preview: String = text.chars().take(512).collect();
                settings.status = format!("ทดสอบแปลสำเร็จ\n{preview}");
            }
            Ok(Output::Reading(text)) => {
                let preview: String = text.chars().take(512).collect();
                settings.status = if preview.is_empty() {
                    "ทดสอบอ่านภาพเสร็จแล้ว · ไม่พบข้อความที่อ่านได้".into()
                } else {
                    format!("ทดสอบอ่านภาพสำเร็จ\n{preview}")
                };
            }
            Err(error) => {
                settings.error = true;
                settings.status = error;
            }
        }
    }

    pub(super) fn google_settings_dialog(&mut self, ctx: &egui::Context) {
        if !self.google_settings.open {
            return;
        }
        let crop_index = self.google_crop_target();
        let settings = &mut self.google_settings;
        let busy = settings.busy();
        let mut close = false;
        let mut save = false;
        let mut action = None;
        let modal = egui::Modal::new(egui::Id::unique("google-settings")).show(ctx, |ui| {
            ui.set_width((ctx.content_rect().width() - 64.0).clamp(300.0, 510.0));
            ui.heading("ตั้งค่า Google API");
            egui::ScrollArea::vertical()
                .max_height((ctx.content_rect().height() - 120.0).max(140.0))
                .show(ui, |ui| {
                    ui.add_enabled_ui(
                        !busy && settings.saved.is_some() && settings.confirmation.is_none(),
                        |ui| {
                            let mut selected = settings.prefs.active_profile;
                            ui.horizontal(|ui| {
                                egui::ComboBox::from_label("โปรไฟล์ API")
                                    .selected_text(&settings.selected_profile().name)
                                    .show_ui(ui, |ui| {
                                        for profile in &settings.prefs.profiles {
                                            ui.selectable_value(
                                                &mut selected,
                                                profile.id,
                                                &profile.name,
                                            );
                                        }
                                    });
                                if ui
                                    .add_enabled(
                                        settings.prefs.profiles.len() < prefs::MAX_PROFILES,
                                        egui::Button::new("เพิ่มโปรไฟล์"),
                                    )
                                    .clicked()
                                {
                                    settings.add_profile();
                                    selected = settings.prefs.active_profile;
                                }
                                if ui
                                    .add_enabled(
                                        settings.prefs.profiles.len() > 1,
                                        egui::Button::new("ลบโปรไฟล์…"),
                                    )
                                    .clicked()
                                {
                                    settings.confirmation = Some(Delete::Profile);
                                }
                            });
                            if selected != settings.prefs.active_profile {
                                settings.select_profile(selected);
                            }
                            let name = &mut settings
                                .prefs
                                .profiles
                                .iter_mut()
                                .find(|p| p.id == selected)
                                .unwrap()
                                .name;
                            ui.horizontal(|ui| {
                                let label = ui.label("ชื่อโปรไฟล์");
                                ui.add(
                                    egui::TextEdit::singleline(name)
                                        .id_salt(("google-profile-name", selected))
                                        .char_limit(prefs::MAX_PROFILE_NAME),
                                )
                                .labelled_by(label.id);
                            });
                            ui.horizontal(|ui| {
                                let label = ui.label("Google API key");
                                let pending_delete =
                                    settings.keys.get(&selected).is_some_and(Option::is_none);
                                let hint = if pending_delete {
                                    "รอลบเมื่อบันทึก"
                                } else if settings.has_saved_key {
                                    "มีคีย์ที่บันทึกไว้"
                                } else {
                                    "วาง Google API key"
                                };
                                let mut edit = egui::TextEdit::singleline(&mut settings.key)
                                    .id_salt(("google-profile-key", selected))
                                    .password(true)
                                    .char_limit(1024)
                                    .hint_text(hint)
                                    .show(ui);
                                // Keep key drafts out of the widget's persisted undo history.
                                edit.state.clear_undoer();
                                edit.state.store(ui.ctx(), edit.response.id);
                                if edit.response.response.labelled_by(label.id).changed() {
                                    settings.edit_key();
                                }
                                if ui
                                    .add_enabled(
                                        settings.has_saved_key && !pending_delete,
                                        egui::Button::new("ลบคีย์…"),
                                    )
                                    .clicked()
                                {
                                    settings.confirmation = Some(Delete::Key);
                                }
                            });
                            ui.separator();
                            let models = settings
                                .models
                                .get(&selected)
                                .map_or(&[][..], Vec::as_slice);
                            let (translation_changed, reading_changed) = (
                                model_picker(
                                    ui,
                                    "โมเดลแปล",
                                    "google-translation-model",
                                    &mut settings.prefs.model,
                                    models,
                                    "",
                                ),
                                model_picker(
                                    ui,
                                    "โมเดลอ่านภาพ",
                                    "google-reading-model",
                                    &mut settings.prefs.reading_model,
                                    models,
                                    "ใช้โมเดลแปล",
                                ),
                            );
                            if translation_changed || reading_changed {
                                settings.prefs.adjust_thinking();
                            }
                            thinking_picker(
                                ui,
                                "ระดับความคิดสำหรับแปล",
                                &settings.prefs.model,
                                &mut settings.prefs.thinking,
                            );
                            let (reading_model, level) = settings.prefs.reader();
                            let mut reading_level = level.to_owned();
                            thinking_picker(
                                ui,
                                "ระดับความคิดสำหรับอ่านภาพ",
                                reading_model,
                                &mut reading_level,
                            );
                            if reading_level != level {
                                settings.prefs.reading_thinking = Some(reading_level);
                            }
                            ui.horizontal(|ui| {
                                if ui.button("โหลดรายชื่อโมเดล").clicked()
                                {
                                    action = Some(Action::List);
                                }
                                egui::ComboBox::from_label("ภาษาคำแปล")
                                    .selected_text(settings.prefs.language.name())
                                    .show_ui(ui, |ui| {
                                        for language in google::Language::ALL {
                                            ui.selectable_value(
                                                &mut settings.prefs.language,
                                                language,
                                                language.name(),
                                            );
                                        }
                                    });
                            });
                            ui.add(
                                egui::Slider::new(&mut settings.prefs.timeout_seconds, 30..=600)
                                    .text("เวลารอ (วินาที)"),
                            );
                            ui.collapsing(
                                "การส่งภาพขั้นสูง",
                                |ui| {
                                    ui.checkbox(
                                        &mut settings.prefs.read_overview,
                                        "แนบภาพรวมหน้าต้นฉบับเมื่ออ่านด้วย Google",
                                    );
                                    ui.checkbox(
                                        &mut settings.prefs.translate_page_image,
                                        "ส่งภาพต้นฉบับเต็มหน้าไป Google เวลาแปล",
                                    );
                                    ui.add(
                                        egui::Slider::new(
                                            &mut settings.prefs.image_request_mib,
                                            1..=16,
                                        )
                                        .text("ขนาดสูงสุดต่อคำขอ (MiB)"),
                                    );
                                    ui.add(
                                        egui::Slider::new(
                                            &mut settings.prefs.crops_per_request,
                                            1..=8,
                                        )
                                        .text("จำนวนภาพครอปต่อคำขอ"),
                                    );
                                },
                            );
                        },
                    );
                    if let Some(kind) = settings.confirmation {
                        let item = match kind {
                            Delete::Key => "API key ของโปรไฟล์",
                            Delete::Profile => "โปรไฟล์และ API key ของ",
                        };
                        ui.label(format!(
                            "ลบ{item} “{}” เมื่อบันทึกหรือไม่?",
                            settings.selected_profile().name
                        ));
                        ui.horizontal(|ui| {
                            if ui.button("ยืนยันการลบ").clicked() {
                                settings.confirm_delete(kind);
                            }
                            if ui.button("เก็บไว้").clicked() {
                                settings.confirmation = None;
                            }
                        });
                    }
                    if !settings.status.is_empty() {
                        ui.colored_label(
                            if settings.error {
                                super::ORANGE
                            } else {
                                ui.visuals().text_color()
                            },
                            &settings.status,
                        );
                    }
                });
            ui.horizontal(|ui| {
                if busy {
                    ui.spinner();
                    close = ui.button("หยุดคำขอ").clicked();
                } else {
                    ui.add_enabled_ui(
                        settings.saved.is_some() && settings.confirmation.is_none(),
                        |ui| {
                            if ui
                                .button("ทดสอบข้อความ")
                                .on_hover_text("ส่งเพียงประโยคภาษาอังกฤษตัวอย่าง")
                                .clicked()
                            {
                                action = Some(Action::Test);
                            }
                            if ui
                                .add_enabled(crop_index.is_some(), egui::Button::new("ทดสอบอ่านภาพ"))
                                .on_hover_text("ส่งครอปต้นฉบับของกรอบที่เลือก · ใช้ภาพรวมเมื่อเปิดตัวเลือก")
                                .on_disabled_hover_text("เลือกกรอบต้นฉบับก่อนเปิดการตั้งค่า")
                                .clicked()
                            {
                                action = Some(Action::Image);
                            }
                            save = ui.button("บันทึกการตั้งค่า").clicked();
                        },
                    );
                    close = ui.button("ยกเลิก").clicked();
                }
            });
        });
        if save {
            let saved = (|| {
                let path = prefs::preferences_path()?;
                let before = settings.saved.as_ref().ok_or("อ่านการตั้งค่า Google ไม่สำเร็จ")?;
                for profile in &mut settings.prefs.profiles {
                    profile.name = profile.name.trim().to_owned();
                }
                prefs::save_preferences(
                    &path,
                    before,
                    &settings.prefs,
                    credential::GOOGLE,
                    &settings.keys,
                )
            })();
            match saved {
                Ok(()) => {
                    self.story_language = settings.prefs.language;
                    *settings = GoogleSettings::default();
                    self.message("บันทึกการตั้งค่า Google แล้ว", false);
                }
                Err(error) => {
                    settings.error = true;
                    settings.status = error.to_string();
                }
            }
        } else if close || modal.should_close() {
            settings.stop_or_close();
        } else if let Some(action) = action {
            let crop = if matches!(action, Action::Image) {
                crop_index.and_then(|index| self.capture_google_crop(index))
            } else {
                None
            };
            self.google_settings.start(ctx, action, crop);
        }
    }
}

fn model_picker(
    ui: &mut egui::Ui,
    label: &str,
    id: &str,
    model: &mut String,
    models: &[String],
    fallback: &str,
) -> bool {
    ui.horizontal(|ui| {
        let label = ui.label(label);
        let edited = ui
            .add(
                egui::TextEdit::singleline(model)
                    .char_limit(256)
                    .hint_text(fallback),
            )
            .labelled_by(label.id);
        let mut changed = edited.changed();
        if edited.lost_focus() {
            *model = model.trim().to_owned();
            changed = true;
        }
        if !models.is_empty() || !fallback.is_empty() {
            egui::ComboBox::from_id_salt(id)
                .selected_text("เลือกโมเดล")
                .show_ui(ui, |ui| {
                    if !fallback.is_empty() {
                        changed |= ui
                            .selectable_value(model, String::new(), fallback)
                            .changed();
                    }
                    for name in models {
                        changed |= ui.selectable_value(model, name.clone(), name).changed();
                    }
                });
        }
        changed
    })
    .inner
}

fn thinking_picker(ui: &mut egui::Ui, label: &str, model: &str, level: &mut String) {
    egui::ComboBox::from_label(label)
        .selected_text(level.as_str())
        .show_ui(ui, |ui| {
            for &choice in prefs::levels(model) {
                ui.selectable_value(level, choice.into(), choice);
            }
        });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cancelling_settings_discards_profile_key_drafts_and_staged_deletion() -> document::Result<()>
    {
        let id = Uuid::new_v4();
        let prefix = format!("Moxzk.Rust.Test.{}", Uuid::new_v4());
        let mut settings = GoogleSettings {
            open: true,
            ..Default::default()
        };
        settings.prefs.profiles.push(Profile {
            id,
            name: "Draft".into(),
        });
        settings.prefs.active_profile = id;
        settings.key = "  fixture-only  ".into();
        settings.edit_key();
        assert!(settings.draft_key(&prefix)?.as_deref() == Some("fixture-only"));
        settings.confirm_delete(Delete::Key);
        assert!(settings.draft_key(&prefix)?.is_none());
        assert!(settings.keys.contains_key(&id));
        settings.stop_or_close();
        assert!(!settings.open && settings.keys.is_empty());
        assert_eq!(settings.prefs.profiles.len(), 1);
        assert!(credential::read(&prefs::credential_target(&prefix, id))?.is_none());
        Ok(())
    }
}
