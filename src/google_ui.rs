use super::{Editor, background, document, google, google_credential as credential, take_result};
use eframe::egui;
use serde::{Deserialize, Serialize};
use std::{
    fs::{self, File},
    io::{self, Read, Write},
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
    time::Duration,
};

#[derive(Clone, Serialize, Deserialize)]
#[serde(default, deny_unknown_fields)]
struct Preferences {
    model: String,
    thinking: String,
    timeout_seconds: u64,
}

impl Default for Preferences {
    fn default() -> Self {
        Self {
            model: String::new(),
            thinking: "low".into(),
            timeout_seconds: 300,
        }
    }
}

impl Preferences {
    fn check(&self) -> document::Result<()> {
        if !(30..=600).contains(&self.timeout_seconds)
            || if self.model.is_empty() {
                !matches!(self.thinking.as_str(), "low" | "default")
            } else {
                !google::valid_model(&self.model)
                    || !google::thinking_levels(&self.model).contains(&self.thinking.as_str())
            }
        {
            return Err("เลือกโมเดล ระดับความคิด และเวลารอที่รองรับ".into());
        }
        Ok(())
    }

    fn select_model(&mut self, model: String) {
        self.model = model;
        self.adjust_thinking();
    }

    fn adjust_thinking(&mut self) {
        if self.model.is_empty() {
            return;
        }
        let options = google::thinking_levels(&self.model);
        if !options.contains(&self.thinking.as_str()) {
            self.thinking = if options.contains(&"low") {
                "low"
            } else {
                "default"
            }
            .into();
        }
    }
}

fn preferences_path() -> Option<PathBuf> {
    std::env::var_os("LOCALAPPDATA")
        .filter(|p| !p.is_empty())
        .map(|p| {
            PathBuf::from(p)
                .join("Moxzk")
                .join("Rust")
                .join("google.json")
        })
}

fn read_preferences(path: &Path) -> document::Result<Preferences> {
    let file = match File::open(path) {
        Ok(file) => file,
        Err(error) if error.kind() == io::ErrorKind::NotFound => return Ok(Preferences::default()),
        Err(error) => return Err(error.into()),
    };
    let mut bytes = Vec::new();
    file.take(4097).read_to_end(&mut bytes)?;
    if bytes.len() > 4096 {
        return Err("ไฟล์ตั้งค่า Google มีขนาดเกินขอบเขต".into());
    }
    let prefs: Preferences = serde_json::from_slice(&bytes)?;
    prefs.check()?;
    Ok(prefs)
}

fn save_preferences(
    path: &Path,
    prefs: &Preferences,
    target: &str,
    key: &str,
) -> document::Result<()> {
    prefs.check()?;
    if !key.is_empty() && !google::valid_key(key) {
        return Err("Google API key มีรูปแบบไม่ถูกต้อง".into());
    }
    let directory = path.parent().ok_or("ไม่พบโฟลเดอร์ตั้งค่า Google")?;
    fs::create_dir_all(directory)?;
    let mut staged = tempfile::NamedTempFile::new_in(directory)?;
    serde_json::to_writer(&mut staged, prefs)?;
    staged.flush()?;
    staged.as_file().sync_all()?;
    let before = credential::read(target)?;
    let after = (!key.is_empty()).then_some(key);
    let edited = before.as_deref() != after;
    if edited {
        credential::write(target, after)?;
    }
    if let Err(error) = staged.persist(path) {
        if edited && credential::write(target, before.as_deref()).is_err() {
            return Err("บันทึกการตั้งค่าไม่สำเร็จและคืน API key เดิมไม่ได้ · ตรวจ Credential Manager".into());
        }
        return Err(error.into());
    }
    Ok(())
}

#[derive(Default)]
pub(super) struct GoogleSettings {
    pub open: bool,
    prefs: Preferences,
    key: String,
    models: Vec<String>,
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
}

enum Output {
    Models(Vec<String>),
    Translation(String),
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

    fn start(&mut self, ctx: &egui::Context, action: Action) {
        if self.job.is_some() {
            return;
        }
        let prefs = self.prefs.clone();
        let key = self.key.trim().to_owned();
        if !google::valid_key(&key) {
            self.error = true;
            self.status = "ใส่ Google API key ก่อนทำรายการ".into();
            return;
        }
        if matches!(action, Action::Test) && (prefs.model.is_empty() || prefs.check().is_err()) {
            self.error = true;
            self.status = "เลือกโมเดลและระดับความคิดก่อนทดสอบ".into();
            return;
        }
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        self.error = false;
        self.status = match action {
            Action::List => "กำลังโหลดรายชื่อโมเดลจาก Google…".into(),
            Action::Test => "กำลังทดสอบด้วยข้อความตัวอย่าง…".into(),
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
                                Duration::from_secs(prefs.timeout_seconds),
                                &token,
                            )
                            .await?,
                    )),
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
        let result = (|| -> document::Result<()> {
            if let Some(path) = preferences_path() {
                self.google_settings.prefs = read_preferences(&path)?;
            }
            self.google_settings.key = credential::read(credential::GOOGLE)?.unwrap_or_default();
            Ok(())
        })();
        if let Err(error) = result {
            self.google_settings.error = true;
            self.google_settings.status = error.to_string();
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
                settings.models = names;
            }
            Ok(Output::Translation(text)) => {
                let preview: String = text.chars().take(512).collect();
                settings.status = format!("ทดสอบแปลสำเร็จ\n{preview}");
            }
            Err(error) => {
                settings.error = true;
                settings.status = error;
            }
        }
    }

    pub(super) fn google_settings_dialog(&mut self, ctx: &egui::Context) {
        let settings = &mut self.google_settings;
        if !settings.open {
            return;
        }
        let busy = settings.busy();
        let mut close = false;
        let mut save = false;
        let mut action = None;
        let modal = egui::Modal::new(egui::Id::unique("google-settings")).show(ctx, |ui| {
            ui.set_min_width(430.0);
            ui.heading("ตั้งค่า Google API");
            ui.add_enabled_ui(!busy, |ui| {
                let label = ui.label("Google API key");
                ui.add(
                    egui::TextEdit::singleline(&mut settings.key)
                        .password(true)
                        .char_limit(1024),
                )
                .labelled_by(label.id);
                let label = ui.label("โมเดลแปล");
                let model_edit = ui
                    .add(egui::TextEdit::singleline(&mut settings.prefs.model).char_limit(256))
                    .labelled_by(label.id);
                if model_edit.lost_focus() {
                    settings.prefs.model = settings.prefs.model.trim().to_owned();
                    settings.prefs.adjust_thinking();
                }
                ui.horizontal(|ui| {
                    if ui.button("โหลดรายชื่อโมเดล").clicked() {
                        action = Some(Action::List);
                    }
                    if !settings.models.is_empty() {
                        egui::ComboBox::from_id_salt("google-loaded-models")
                            .selected_text("เลือกจากรายชื่อ")
                            .show_ui(ui, |ui| {
                                for name in &settings.models {
                                    if ui
                                        .selectable_label(settings.prefs.model == *name, name)
                                        .clicked()
                                    {
                                        settings.prefs.select_model(name.clone());
                                    }
                                }
                            });
                    }
                });
                egui::ComboBox::from_label("ระดับความคิด")
                    .selected_text(&settings.prefs.thinking)
                    .show_ui(ui, |ui| {
                        for &level in google::thinking_levels(&settings.prefs.model) {
                            ui.selectable_value(&mut settings.prefs.thinking, level.into(), level);
                        }
                    });
                ui.add(
                    egui::Slider::new(&mut settings.prefs.timeout_seconds, 30..=600)
                        .text("เวลารอ (วินาที)"),
                );
                ui.label("ปุ่มทดสอบส่งเฉพาะประโยคตัวอย่างเพื่อแปลเป็นภาษาไทย");
            });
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
            ui.horizontal(|ui| {
                if busy {
                    ui.spinner();
                    close = ui.button("หยุดคำขอ").clicked();
                } else {
                    if ui.button("ทดสอบข้อความ").clicked() {
                        action = Some(Action::Test);
                    }
                    save = ui.button("บันทึกการตั้งค่า").clicked();
                    close = ui.button("ยกเลิก").clicked();
                }
            });
        });
        if save {
            let saved = (|| {
                let path = preferences_path().ok_or("ไม่พบโฟลเดอร์ตั้งค่า Google")?;
                save_preferences(
                    &path,
                    &settings.prefs,
                    credential::GOOGLE,
                    settings.key.trim(),
                )
            })();
            match saved {
                Ok(()) => {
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
            settings.start(ctx, action);
        }
    }
}

#[cfg(all(windows, test))]
mod tests {
    use super::*;

    #[test]
    fn preferences_store_no_key_and_restore_it_when_publish_fails() -> document::Result<()> {
        let temp = tempfile::tempdir()?;
        let path = temp.path().join("google.json");
        let blocked = temp.path().join("blocked.json");
        fs::create_dir(&blocked)?;
        let target = format!("{}.Test.{}", credential::GOOGLE, uuid::Uuid::new_v4());
        let mut prefs = Preferences::default();
        assert!(prefs.model.is_empty());
        assert_eq!(prefs.timeout_seconds, 300);
        prefs.select_model("gemini-3.8-flash".into());
        let result = (|| -> document::Result<()> {
            save_preferences(&path, &prefs, &target, "fixture-secret")?;
            let serialized = fs::read_to_string(&path)?;
            assert!(!serialized.contains("fixture-secret") && !serialized.contains("key"));
            assert_eq!(read_preferences(&path)?.model, "gemini-3.8-flash");
            assert!(save_preferences(&blocked, &prefs, &target, "new-fixture-secret").is_err());
            if credential::read(&target)?.as_deref() != Some("fixture-secret") {
                return Err("cannot restore previous test key".into());
            }
            Ok(())
        })();
        credential::write(&target, None)?;
        result
    }
}
