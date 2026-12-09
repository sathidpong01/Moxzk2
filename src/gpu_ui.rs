use super::{Editor, background, clean, document, take_result};
use eframe::egui;
use serde::{Deserialize, Serialize};
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
};

#[derive(Default, Deserialize, Serialize)]
#[serde(default, deny_unknown_fields)]
struct ProcessingPreferences {
    nvidia_clean: bool,
    workflow: crate::workflow::Recipe,
}

pub(super) struct GpuCheck {
    cancel: Arc<AtomicBool>,
    result: Receiver<Result<(), String>>,
}

impl Drop for GpuCheck {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

fn preferences_path() -> Option<PathBuf> {
    std::env::var_os("LOCALAPPDATA")
        .filter(|path| !path.is_empty())
        .map(|path| {
            PathBuf::from(path)
                .join("Moxzk")
                .join("Rust")
                .join("processing.json")
        })
}

fn read_preferences(path: &Path) -> document::Result<ProcessingPreferences> {
    let file = match File::open(path) {
        Ok(file) => file,
        Err(error) if error.kind() == io::ErrorKind::NotFound => {
            return Ok(ProcessingPreferences::default());
        }
        Err(error) => return Err(error.into()),
    };
    let mut bytes = Vec::new();
    file.take(4097).read_to_end(&mut bytes)?;
    if bytes.len() > 4096 {
        return Err("ไฟล์การตั้งค่าการประมวลผลมีขนาดเกินขอบเขต".into());
    }
    Ok(serde_json::from_slice(&bytes)?)
}

fn write_preferences(path: &Path, preferred: bool) -> document::Result<()> {
    update_preferences(path, |settings| settings.nvidia_clean = preferred)
}

fn update_preferences(
    path: &Path,
    change: impl FnOnce(&mut ProcessingPreferences),
) -> document::Result<()> {
    let directory = path.parent().ok_or("ไม่พบโฟลเดอร์การตั้งค่า")?;
    fs::create_dir_all(directory)?;
    let lock = OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(path.with_extension("lock"))?;
    lock.try_lock()
        .map_err(|_| "อีกหน้าต่างกำลังบันทึกการตั้งค่าการประมวลผล")?;
    let mut settings = read_preferences(path)?;
    change(&mut settings);
    let mut staged = tempfile::NamedTempFile::new_in(directory)?;
    serde_json::to_writer(&mut staged, &settings)?;
    staged.flush()?;
    staged.as_file().sync_all()?;
    staged.persist(path)?;
    Ok(())
}

impl Editor {
    pub(super) fn save_machine_workflow(
        &mut self,
        recipe: crate::workflow::Recipe,
    ) -> document::Result<()> {
        let path = preferences_path().ok_or("ไม่พบโฟลเดอร์การตั้งค่า Moxzk")?;
        update_preferences(&path, |settings| settings.workflow = recipe)?;
        self.machine_workflow = recipe;
        Ok(())
    }

    pub(super) fn load_processing_preferences(&mut self) {
        let Some(path) = preferences_path() else {
            return;
        };
        match read_preferences(&path) {
            Ok(settings) => {
                self.clean_worker.set_gpu_preference(settings.nvidia_clean);
                self.machine_workflow = settings.workflow;
            }
            Err(error) => self.message(format!("เปิดการตั้งค่าการประมวลผลไม่สำเร็จ · {error}"), true),
        }
    }

    fn start_gpu_check(&mut self, ctx: &egui::Context) {
        if !self.clean_worker.prefers_gpu() || self.gpu_check.is_some() {
            return;
        }
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        let worker = self.clean_worker.clone();
        self.gpu_check = Some(GpuCheck {
            cancel,
            result: background(ctx, move || clean::probe_gpu(&worker, &token)),
        });
    }

    pub(super) fn poll_gpu_check(&mut self) {
        if let Some(result) = self
            .gpu_check
            .as_ref()
            .and_then(|check| take_result(&check.result))
        {
            self.gpu_check = None;
            if let Err(error) = result {
                self.message(format!("ตรวจ NVIDIA ไม่สำเร็จ · {error}"), true);
            } else if let Some(status) = self.clean_worker.gpu_status() {
                self.message(status.message, false);
            }
        }
    }

    pub(super) fn gpu_menu(&mut self, ui: &mut egui::Ui) {
        let available = !self.file_operation_running() && !self.batch_running();
        ui.menu_button("ตั้งค่าแอป", |ui| {
            ui.set_min_width(255.0);
            if ui
                .add_enabled(available, egui::Button::new("Google API…"))
                .clicked()
            {
                self.open_google_settings();
                ui.close();
            }
            if ui
                .add_enabled(available, egui::Button::new("โมเดลในเครื่อง…"))
                .clicked()
            {
                self.open_model_settings(ui.ctx());
                ui.close();
            }
            ui.separator();
            let mut preferred = self.clean_worker.prefers_gpu();
            if ui
                .add_enabled(
                    available,
                    egui::Checkbox::new(&mut preferred, "ใช้ NVIDIA สำหรับ Clean"),
                )
                .changed()
            {
                self.gpu_check = None;
                self.clean_worker.set_gpu_preference(preferred);
                if let Some(path) = preferences_path()
                    && let Err(error) = write_preferences(&path, preferred)
                {
                    self.message(format!("บันทึกการตั้งค่าการประมวลผลไม่สำเร็จ · {error}"), true);
                }
                if preferred {
                    self.start_gpu_check(ui.ctx());
                }
            }
            if self.gpu_check.is_some() {
                ui.horizontal(|ui| {
                    ui.spinner();
                    ui.label("กำลังตรวจ NVIDIA…");
                    if ui.button("หยุดตรวจ").clicked() {
                        self.gpu_check = None;
                    }
                });
            } else if preferred {
                if let Some(status) = self.clean_worker.gpu_status() {
                    ui.label(status.message);
                    if let Some(provider) = status.provider {
                        ui.label(format!("กรอบล่าสุดใช้ {provider}"));
                    }
                } else {
                    ui.label("จะตรวจ NVIDIA เมื่อเริ่มประมวลผล Clean");
                }
                if ui
                    .add_enabled(available, egui::Button::new("ตรวจ NVIDIA อีกครั้ง"))
                    .clicked()
                {
                    self.start_gpu_check(ui.ctx());
                }
            } else {
                ui.label("Clean ใช้ CPU");
            }
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn gpu_defaults_to_cpu_and_saves_a_machine_preference() -> document::Result<()> {
        let root = tempfile::tempdir()?;
        let path = root.path().join("settings").join("processing.json");
        assert!(!read_preferences(&path)?.nvidia_clean);
        write_preferences(&path, true)?;
        assert!(read_preferences(&path)?.nvidia_clean);
        let recipe = crate::workflow::Recipe {
            detect: crate::workflow::Policy::Review,
            traversal: crate::workflow::Traversal::ByPage,
            ..Default::default()
        };
        update_preferences(&path, |settings| settings.workflow = recipe)?;
        assert!(read_preferences(&path)?.nvidia_clean);
        write_preferences(&path, false)?;
        let saved = read_preferences(&path)?;
        assert!(!saved.nvidia_clean);
        assert_eq!(saved.workflow, recipe);
        Ok(())
    }
}
