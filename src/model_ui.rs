use super::{Editor, background, document, take_result, worker};
use eframe::egui;
use serde::{Deserialize, Serialize};
use std::{
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
};

#[derive(Clone, Copy, Debug, Deserialize, PartialEq, Eq, Hash, Serialize)]
#[serde(rename_all = "snake_case")]
enum Model {
    Detect,
    Lama,
    AutoOcr,
    Nvidia,
}

impl Model {
    fn label(self) -> &'static str {
        match self {
            Self::Detect => "Detect · ตรวจกรอบ",
            Self::Lama => "LaMa · ลบข้อความ",
            Self::AutoOcr => "Local Auto · ตัวอ่านหลายภาษา",
            Self::Nvidia => "NVIDIA · ชุดประมวลผล Clean",
        }
    }

    fn accepts_file(self) -> bool {
        matches!(self, Self::Detect | Self::Lama)
    }
}

#[derive(Clone, Copy, Debug, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case")]
enum Health {
    Ready,
    Missing,
    Partial,
    Damaged,
}

impl Health {
    fn label(self) -> &'static str {
        match self {
            Self::Ready => "ตรวจแล้ว · พร้อมใช้",
            Self::Missing => "ยังไม่ได้ติดตั้ง",
            Self::Partial => "ติดตั้งแล้วบางส่วน",
            Self::Damaged => "ตรวจไฟล์ไม่ผ่าน · ซ่อมได้",
        }
    }
}

#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct ModelStatus {
    kind: Model,
    health: Health,
    bytes: u64,
    verified: u16,
    files: u16,
}

impl ModelStatus {
    fn valid(&self) -> bool {
        (1..=4 * 1024 * 1024 * 1024).contains(&self.bytes)
            && (1..=256).contains(&self.files)
            && self.verified <= self.files
            && match self.health {
                Health::Ready => self.verified == self.files,
                Health::Missing => self.verified == 0,
                Health::Partial => self.verified > 0 && self.verified < self.files,
                Health::Damaged => self.verified < self.files,
            }
    }
}

enum Action {
    Check,
    Download(Model),
    Import(Model, PathBuf),
}

impl Action {
    fn model(&self) -> Option<Model> {
        match self {
            Self::Check => None,
            Self::Download(model) | Self::Import(model, _) => Some(*model),
        }
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Reply {
    version: u32,
    models: Option<Vec<ModelStatus>>,
    error: Option<String>,
}

fn run_models(
    worker: &worker::CleanWorker,
    action: Action,
    cancel: &AtomicBool,
) -> document::Result<Option<Vec<ModelStatus>>> {
    let model = action.model();
    let file: Option<&Path> = match &action {
        Action::Import(_, path) => Some(path),
        _ => None,
    };
    let request = serde_json::json!({
        "version": worker::VERSION,
        "operation": if model.is_some() { "install_model" } else { "check_models" },
        "model": model,
        "from_file": file.is_some(),
    });
    let Some(reply) = worker.models(&request, file, cancel)? else {
        return Ok(None);
    };
    parse_reply(&reply.json, reply.success, model).map(Some)
}

fn parse_reply(
    bytes: &[u8],
    success: bool,
    target: Option<Model>,
) -> document::Result<Vec<ModelStatus>> {
    let reply: Reply = serde_json::from_slice(bytes)?;
    if reply.version == worker::VERSION {
        match (success, reply.models, reply.error) {
            (false, None, Some(error)) if !error.is_empty() && error.len() <= 4096 => {
                return Err(error.into());
            }
            (true, Some(rows), None) if rows.iter().all(ModelStatus::valid) => {
                let valid = match (target, rows.as_slice()) {
                    (Some(expected), [row]) => row.kind == expected && row.health == Health::Ready,
                    (None, [_, _, _, _]) => {
                        rows.iter()
                            .map(|row| row.kind)
                            .collect::<std::collections::HashSet<_>>()
                            .len()
                            == 4
                    }
                    _ => false,
                };
                if valid {
                    return Ok(rows);
                }
            }
            _ => {}
        }
    }
    Err("ตัวประมวลผลส่งสถานะโมเดลไม่ถูกต้อง · ตรวจใหม่ได้".into())
}

#[derive(Default)]
pub(super) struct ModelSettings {
    pub open: bool,
    rows: Vec<ModelStatus>,
    job: Option<Job>,
    status: String,
    error: bool,
}

struct Job {
    result: Receiver<Result<Option<Vec<ModelStatus>>, String>>,
    cancel: Arc<AtomicBool>,
    model: Option<Model>,
}

impl Drop for Job {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

impl ModelSettings {
    pub(super) fn busy(&self) -> bool {
        self.job.is_some()
    }

    pub(super) fn stop_or_close(&mut self) {
        if let Some(job) = &self.job {
            job.cancel.store(true, Ordering::Relaxed);
            self.status = "กำลังหยุดงานโมเดล…".into();
        } else {
            self.open = false;
        }
    }
}

impl Editor {
    pub(super) fn open_model_settings(&mut self, ctx: &egui::Context) {
        if self.file_operation_running() || self.batch_running() {
            return;
        }
        self.model_settings.open = true;
        if self.model_settings.rows.is_empty() {
            self.launch_model_job(ctx, Action::Check);
        }
    }

    fn launch_model_job(&mut self, ctx: &egui::Context, action: Action) {
        if self.file_operation_running() || self.batch_running() {
            return;
        }
        let worker = self.clean_worker.clone();
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        let model = action.model();
        self.model_settings.error = false;
        self.model_settings.status = match model {
            Some(model) => format!("กำลังเตรียมและตรวจไฟล์ {}", model.label()),
            None => "กำลังตรวจขนาดและ SHA-256 ของไฟล์โมเดล…".into(),
        };
        self.model_settings.job = Some(Job {
            result: background(ctx, move || run_models(&worker, action, &token)),
            cancel,
            model,
        });
    }

    pub(super) fn poll_model_settings(&mut self) {
        let Some(job) = &self.model_settings.job else {
            return;
        };
        let Some(result) = take_result(&job.result) else {
            return;
        };
        let cancelled = job.cancel.load(Ordering::Relaxed);
        let model = job.model;
        self.model_settings.job = None;
        match result {
            Ok(Some(rows)) if !cancelled => {
                if model == Some(Model::Nvidia) {
                    self.clean_worker.release();
                }
                if let Some(model) = model {
                    if let Some(existing) = self
                        .model_settings
                        .rows
                        .iter_mut()
                        .find(|row| row.kind == model)
                    {
                        *existing = rows.into_iter().next().unwrap();
                    }
                } else {
                    self.model_settings.rows = rows;
                }
                self.model_settings.status = if model.is_some() {
                    "ตรวจไฟล์หลังเตรียมเสร็จแล้ว".into()
                } else {
                    String::new()
                };
            }
            Err(message) if !cancelled => {
                self.model_settings.error = true;
                self.model_settings.status = message;
            }
            _ => self.model_settings.status = "หยุดงานโมเดลแล้ว · กดตรวจไฟล์เพื่ออัปเดตสถานะ".into(),
        }
    }

    pub(super) fn model_settings_dialog(&mut self, ctx: &egui::Context) {
        if !self.model_settings.open {
            return;
        }
        let mut action = None;
        let mut import = None;
        let mut close = false;
        let mut stop = false;
        let available = !self.file_operation_running() && !self.batch_running();
        let dialog = egui::Modal::new(egui::Id::unique("model-settings")).show(ctx, |ui| {
            ui.set_min_width(470.0);
            ui.heading("โมเดลในเครื่อง");
            for row in &self.model_settings.rows {
                ui.separator();
                ui.strong(row.kind.label());
                ui.label(format!(
                    "{} · {:.1} MiB · ตรวจผ่าน {}/{}",
                    row.health.label(),
                    row.bytes as f64 / (1024.0 * 1024.0),
                    row.verified,
                    row.files
                ));
                ui.horizontal(|ui| {
                    if ui
                        .add_enabled(
                            available && row.health != Health::Ready,
                            egui::Button::new(if row.health == Health::Damaged {
                                "ซ่อมชุดนี้"
                            } else {
                                "ดาวน์โหลดและติดตั้ง"
                            }),
                        )
                        .clicked()
                    {
                        action = Some(Action::Download(row.kind));
                    }
                    if row.kind.accepts_file()
                        && ui
                            .add_enabled(available, egui::Button::new("ติดตั้งจากไฟล์…"))
                            .clicked()
                    {
                        import = Some(row.kind);
                    }
                });
            }
            ui.separator();
            if self.model_settings.busy() {
                ui.spinner();
            }
            if !self.model_settings.status.is_empty() {
                ui.colored_label(
                    if self.model_settings.error {
                        super::ORANGE
                    } else {
                        ui.visuals().text_color()
                    },
                    &self.model_settings.status,
                );
            }
            ui.horizontal(|ui| {
                if self.model_settings.busy() {
                    stop = ui.button("หยุด").clicked();
                } else {
                    if ui
                        .add_enabled(available, egui::Button::new("ตรวจไฟล์ทั้งหมด"))
                        .clicked()
                    {
                        action = Some(Action::Check);
                    }
                    close = ui.button("ปิด").clicked();
                }
            });
        });
        if stop || close || dialog.should_close() {
            self.model_settings.stop_or_close();
        }
        if let Some(model) = import
            && let Some(path) = rfd::FileDialog::new()
                .set_title(model.label())
                .add_filter("ONNX", &["onnx"])
                .pick_file()
        {
            action = Some(Action::Import(model, path));
        }
        if let Some(action) = action {
            self.launch_model_job(ctx, action);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn model_status_reply_requires_exact_selection_and_consistent_counts() {
        let row = serde_json::json!({
            "kind":"detect", "health":"ready", "bytes":12, "verified":1, "files":1
        });
        let reply = serde_json::json!({"version":1,"models":[row.clone()]});
        assert!(parse_reply(reply.to_string().as_bytes(), true, Some(Model::Detect)).is_ok());
        assert!(parse_reply(reply.to_string().as_bytes(), true, Some(Model::Lama)).is_err());
        let duplicate =
            serde_json::json!({"version":1,"models":[row.clone(),row.clone(),row.clone(),row]});
        assert!(parse_reply(duplicate.to_string().as_bytes(), true, None).is_err());
        let invalid = br#"{"version":1,"models":[{"kind":"detect","health":"ready","bytes":2,"verified":0,"files":1}]}"#;
        assert!(parse_reply(invalid, true, Some(Model::Detect)).is_err());
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER and installed Detect and LaMa models"]
    fn model_settings_verifies_and_preserves_models_after_wrong_file() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        editor.open_model_settings(&ctx);
        let wait = |editor: &mut Editor| {
            let deadline = std::time::Instant::now() + std::time::Duration::from_secs(180);
            while editor.model_settings.busy() {
                assert!(
                    std::time::Instant::now() < deadline,
                    "model worker timed out while {}",
                    editor.model_settings.status
                );
                editor.poll_model_settings();
                std::thread::sleep(std::time::Duration::from_millis(20));
            }
        };
        wait(&mut editor);
        let before = editor.model_settings.rows.clone();
        assert_eq!(before.len(), 4, "{}", editor.model_settings.status);
        for kind in [Model::Detect, Model::Lama] {
            assert_eq!(
                before.iter().find(|row| row.kind == kind).unwrap().health,
                Health::Ready
            );
        }

        let directory = tempfile::tempdir()?;
        let bad = directory.path().join("wrong.onnx");
        std::fs::write(&bad, b"wrong model")?;
        editor.launch_model_job(&ctx, Action::Import(Model::Detect, bad));
        wait(&mut editor);
        assert!(editor.model_settings.error);
        assert_eq!(editor.model_settings.rows, before);
        editor.launch_model_job(&ctx, Action::Check);
        wait(&mut editor);
        assert!(
            !editor.model_settings.error,
            "{}",
            editor.model_settings.status
        );
        assert_eq!(editor.model_settings.rows, before);
        let mut output = ctx.run_ui(egui::RawInput::default(), |ui| {
            editor.model_settings_dialog(ui.ctx())
        });
        assert!(!output.shapes.is_empty());
        output.textures_delta.clear();
        Ok(())
    }
}
