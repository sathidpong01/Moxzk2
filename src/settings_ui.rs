use crate::{
    google::Language,
    google_preferences::{self as prefs, Preferences, Profile},
    ocr::Reader,
    workflow::{Policy, Recipe, Step, Traversal},
};
use eframe::egui::{self, Color32, CornerRadius, Margin, Stroke, Vec2};
use std::{collections::BTreeMap, path::PathBuf};
use uuid::Uuid;

pub const SETTINGS_WIDTH: f32 = 860.0;
pub const SETTINGS_HEIGHT: f32 = 500.0;

pub const RECOVERY_INTERVAL_MIN: u64 = 15;
pub const RECOVERY_INTERVAL_MAX: u64 = 300;
pub const RECOVERY_INTERVAL_DEFAULT: u64 = 30;

pub const TIMEOUT_MIN: u64 = 30;
pub const TIMEOUT_MAX: u64 = 600;
pub const CROPS_MIN: u8 = 1;
pub const CROPS_MAX: u8 = 8;
pub const PAYLOAD_MIB_MIN: u8 = 1;
pub const PAYLOAD_MIB_MAX: u8 = 16;

pub const GOOGLE_API_KEY_URL: &str = "https://aistudio.google.com/apikey";
pub const GOOGLE_QUOTA_URL: &str = "https://aistudio.google.com/rate-limit";
pub const GOOGLE_TERMS_URL: &str = "https://aistudio.google.com/docs/terms";
pub const NVIDIA_DRIVER_URL: &str = "https://www.nvidia.com/drivers";

const BG_WINDOW: Color32 = Color32::from_rgb(24, 25, 29);
const BG_TITLEBAR: Color32 = Color32::from_rgb(31, 32, 36);
const BG_TAB_SELECTED: Color32 = Color32::from_rgb(36, 48, 66);
const BG_TAB_HOVER: Color32 = Color32::from_rgb(38, 40, 47);
const BG_BUTTON: Color32 = Color32::from_rgb(46, 48, 55);
const BG_PRIMARY: Color32 = Color32::from_rgb(86, 168, 255);
const BG_DANGER: Color32 = Color32::from_rgb(214, 73, 73);
const BG_PANEL: Color32 = Color32::from_rgb(33, 35, 41);
const BORDER_SUBTLE: Color32 = Color32::from_rgb(56, 59, 68);
const TEXT_PRIMARY: Color32 = Color32::from_rgb(240, 242, 246);
const TEXT_META: Color32 = Color32::from_rgb(154, 159, 170);
const TEXT_ACCENT: Color32 = Color32::from_rgb(98, 172, 255);
const TEXT_WARN: Color32 = Color32::from_rgb(255, 154, 86);

pub fn clamp_recovery_seconds(seconds: u64) -> u64 {
    seconds.clamp(RECOVERY_INTERVAL_MIN, RECOVERY_INTERVAL_MAX)
}

pub fn clamp_timeout_seconds(seconds: u64) -> u64 {
    seconds.clamp(TIMEOUT_MIN, TIMEOUT_MAX)
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum SettingsTab {
    #[default]
    GoogleAi,
    Workflow,
    Images,
    Models,
    Gpu,
    Recovery,
}

impl SettingsTab {
    pub const ALL: [Self; 6] = [
        Self::GoogleAi,
        Self::Workflow,
        Self::Images,
        Self::Models,
        Self::Gpu,
        Self::Recovery,
    ];

    pub fn label(self) -> &'static str {
        match self {
            Self::GoogleAi => "Google AI",
            Self::Workflow => "การทำงาน",
            Self::Images => "ภาพสำหรับ Google",
            Self::Models => "โมเดลในเครื่อง",
            Self::Gpu => "GPU",
            Self::Recovery => "ไฟล์และการกู้คืน",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum LocalModelKind {
    Detect,
    Lama,
    AutoOcr,
}

impl LocalModelKind {
    pub const ALL: [Self; 3] = [Self::Detect, Self::Lama, Self::AutoOcr];

    pub fn label(self) -> &'static str {
        match self {
            Self::Detect => "ตรวจกรอบ",
            Self::Lama => "ลบข้อความ (LaMa)",
            Self::AutoOcr => "อ่านหลายภาษา",
        }
    }

    pub fn action_label(self, health: LocalModelHealth) -> &'static str {
        if health == LocalModelHealth::Damaged {
            return "ซ่อมชุดนี้";
        }
        match self {
            Self::Detect | Self::Lama => "เตรียมโมเดล",
            Self::AutoOcr => "เตรียมตัวอ่าน",
        }
    }

    pub fn accepts_file_import(self) -> bool {
        matches!(self, Self::Detect | Self::Lama)
    }

    pub fn help_text(self) -> &'static str {
        match self {
            Self::Detect => "ค้นหากรอบข้อความในภาพเพื่อเตรียมอ่านต้นฉบับ",
            Self::Lama => "ลบข้อความในมาสก์และเติมภาพจากบริเวณรอบ ๆ",
            Self::AutoOcr => {
                "Auto เลือกตัวอ่านอังกฤษ จีน หรือญี่ปุ่นตามอักษรในกรอบ · อักษรอื่นลอง Windows OneOCR ก่อน\nเมื่อ OneOCR ใช้ไม่ได้ Auto จะใช้โมเดลในเครื่องตามอักษรที่ตรวจพบ"
            }
        }
    }
}

#[allow(dead_code)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum LocalModelHealth {
    #[default]
    Unknown,
    Ready,
    Missing,
    Partial,
    Damaged,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct LocalModelRow {
    pub kind: LocalModelKind,
    pub health: LocalModelHealth,
    pub status_text: String,
    pub busy: bool,
}

impl LocalModelRow {
    pub fn default_rows() -> Vec<Self> {
        LocalModelKind::ALL
            .into_iter()
            .map(|kind| Self {
                kind,
                health: LocalModelHealth::Unknown,
                status_text: "กำลังตรวจ…".into(),
                busy: false,
            })
            .collect()
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct GpuViewState {
    pub available: bool,
    pub checking: bool,
    pub installing: bool,
    pub can_install: bool,
    pub can_recheck: bool,
    pub status_text: String,
}

impl Default for GpuViewState {
    fn default() -> Self {
        Self {
            available: false,
            checking: true,
            installing: false,
            can_install: false,
            can_recheck: false,
            status_text: "กำลังตรวจ GPU".into(),
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RecoverySettings {
    pub enabled: bool,
    pub interval_seconds: u64,
}

impl Default for RecoverySettings {
    fn default() -> Self {
        Self {
            enabled: true,
            interval_seconds: RECOVERY_INTERVAL_DEFAULT,
        }
    }
}

impl RecoverySettings {
    pub fn clamped(mut self) -> Self {
        self.interval_seconds = clamp_recovery_seconds(self.interval_seconds);
        self
    }
}

#[derive(Clone, Default, PartialEq)]
pub struct SettingsSnapshot {
    pub google: Preferences,
    pub workflow: Recipe,
    pub gpu_enabled: bool,
    pub recovery: RecoverySettings,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum DeleteConfirmation {
    ApiKey,
    Profile,
}

#[derive(Clone)]
pub struct SettingsDraft {
    pub open: bool,
    pub active_tab: SettingsTab,
    pub baseline: SettingsSnapshot,
    pub google: Preferences,
    pub workflow: Recipe,
    pub gpu_enabled: bool,
    pub recovery: RecoverySettings,
    pub key_input: String,
    pub staged_keys: BTreeMap<Uuid, Option<String>>,
    pub saved_key_profiles: BTreeMap<Uuid, bool>,
    pub models_by_profile: BTreeMap<Uuid, Vec<String>>,
    pub renaming_profile: bool,
    pub google_advanced: bool,
    pub images_advanced: bool,
    pub delete_confirmation: Option<DeleteConfirmation>,
    pub google_busy: bool,
    pub status_message: String,
    pub status_is_error: bool,
    pub has_selected_crop: bool,
    pub model_rows: Vec<LocalModelRow>,
    pub gpu_state: GpuViewState,
    pub storage_path: PathBuf,
    pub active_help: Option<String>,
}

impl Default for SettingsDraft {
    fn default() -> Self {
        Self::new(SettingsSnapshot::default(), PathBuf::new())
    }
}

impl SettingsDraft {
    pub fn new(mut snapshot: SettingsSnapshot, storage_path: PathBuf) -> Self {
        snapshot.recovery = snapshot.recovery.clamped();
        snapshot.google.timeout_seconds = clamp_timeout_seconds(snapshot.google.timeout_seconds);
        snapshot.google.crops_per_request = snapshot
            .google
            .crops_per_request
            .clamp(CROPS_MIN, CROPS_MAX);
        snapshot.google.image_request_mib = snapshot
            .google
            .image_request_mib
            .clamp(PAYLOAD_MIB_MIN, PAYLOAD_MIB_MAX);
        Self {
            open: false,
            active_tab: SettingsTab::GoogleAi,
            google: snapshot.google.clone(),
            workflow: snapshot.workflow,
            gpu_enabled: snapshot.gpu_enabled,
            recovery: snapshot.recovery,
            baseline: snapshot,
            key_input: String::new(),
            staged_keys: BTreeMap::new(),
            saved_key_profiles: BTreeMap::new(),
            models_by_profile: BTreeMap::new(),
            renaming_profile: false,
            google_advanced: false,
            images_advanced: false,
            delete_confirmation: None,
            google_busy: false,
            status_message: String::new(),
            status_is_error: false,
            has_selected_crop: false,
            model_rows: LocalModelRow::default_rows(),
            gpu_state: GpuViewState::default(),
            storage_path,
            active_help: None,
        }
    }

    pub fn open_with(
        snapshot: SettingsSnapshot,
        tab: SettingsTab,
        storage_path: PathBuf,
    ) -> Self {
        let mut draft = Self::new(snapshot, storage_path);
        draft.open = true;
        draft.active_tab = tab;
        draft
    }

    pub fn selected_profile(&self) -> &Profile {
        self.google
            .profiles
            .iter()
            .find(|p| p.id == self.google.active_profile)
            .unwrap_or(&self.google.profiles[0])
    }

    pub fn selected_profile_has_saved_key(&self) -> bool {
        self.saved_key_profiles
            .get(&self.google.active_profile)
            .copied()
            .unwrap_or(false)
    }

    pub fn select_profile(&mut self, id: Uuid) {
        if !self.google.profiles.iter().any(|p| p.id == id) {
            return;
        }
        self.google.active_profile = id;
        self.renaming_profile = false;
        self.delete_confirmation = None;
        self.key_input = self
            .staged_keys
            .get(&id)
            .and_then(|key| key.clone())
            .unwrap_or_default();
        self.status_is_error = false;
        self.status_message.clear();
    }

    pub fn add_profile(&mut self) -> Option<Uuid> {
        if self.google.profiles.len() >= prefs::MAX_PROFILES {
            return None;
        }
        let id = Uuid::new_v4();
        let name = (self.google.profiles.len() + 1..)
            .map(|n| format!("โปรไฟล์ {n}"))
            .find(|candidate| {
                !self
                    .google
                    .profiles
                    .iter()
                    .any(|p| p.name.trim() == candidate)
            })?;
        self.google.profiles.push(Profile { id, name });
        self.saved_key_profiles.insert(id, false);
        self.select_profile(id);
        self.renaming_profile = true;
        Some(id)
    }

    pub fn edit_key(&mut self) {
        let id = self.google.active_profile;
        self.models_by_profile.remove(&id);
        let trimmed = self.key_input.trim();
        if !trimmed.is_empty() {
            self.staged_keys.insert(id, Some(trimmed.to_owned()));
        } else if self.staged_keys.get(&id).is_some_and(Option::is_some) {
            self.staged_keys.remove(&id);
        }
    }

    pub fn confirm_delete(&mut self, kind: DeleteConfirmation) {
        let id = self.google.active_profile;
        self.delete_confirmation = None;
        self.key_input.clear();
        self.models_by_profile.remove(&id);
        match kind {
            DeleteConfirmation::ApiKey => {
                self.staged_keys.insert(id, None);
            }
            DeleteConfirmation::Profile => {
                if self.google.profiles.len() > 1 {
                    self.staged_keys.remove(&id);
                    self.google.profiles.retain(|p| p.id != id);
                    let next = self.google.profiles[0].id;
                    self.select_profile(next);
                }
            }
        }
        self.status_is_error = false;
        self.status_message = "จะลบเมื่อกดบันทึกการตั้งค่า".into();
    }

    pub fn set_recovery_interval(&mut self, seconds: u64) {
        self.recovery.interval_seconds = clamp_recovery_seconds(seconds);
    }

    pub fn set_timeout_seconds(&mut self, seconds: u64) {
        self.google.timeout_seconds = clamp_timeout_seconds(seconds);
    }

    #[allow(dead_code)]
    pub fn is_dirty(&self) -> bool {
        self.google != self.baseline.google
            || self.workflow != self.baseline.workflow
            || self.gpu_enabled != self.baseline.gpu_enabled
            || self.recovery != self.baseline.recovery
            || !self.staged_keys.is_empty()
    }

    pub fn build_save_payload(
        &self,
    ) -> Result<(SettingsSnapshot, BTreeMap<Uuid, Option<String>>), String> {
        let mut google = self.google.clone();
        for profile in &mut google.profiles {
            profile.name = profile.name.trim().to_owned();
        }
        google.timeout_seconds = clamp_timeout_seconds(google.timeout_seconds);
        google.crops_per_request = google.crops_per_request.clamp(CROPS_MIN, CROPS_MAX);
        google.image_request_mib = google
            .image_request_mib
            .clamp(PAYLOAD_MIB_MIN, PAYLOAD_MIB_MAX);
        google.adjust_thinking();
        google.check().map_err(|error| error.to_string())?;

        let mut workflow = self.workflow;
        workflow.read_overview = google.read_overview;
        workflow.translate_page_image = google.translate_page_image;

        let snapshot = SettingsSnapshot {
            google,
            workflow,
            gpu_enabled: self.gpu_enabled,
            recovery: self.recovery.clamped(),
        };
        Ok((snapshot, self.staged_keys.clone()))
    }

    pub fn apply_saved(&mut self, saved: SettingsSnapshot) {
        self.baseline = saved.clone();
        self.google = saved.google;
        self.workflow = saved.workflow;
        self.gpu_enabled = saved.gpu_enabled;
        self.recovery = saved.recovery.clamped();
        self.key_input.clear();
        self.staged_keys.clear();
        self.renaming_profile = false;
        self.delete_confirmation = None;
        self.active_help = None;
        self.status_is_error = false;
        self.status_message.clear();
        self.open = false;
    }

    pub fn cancel(&mut self) {
        self.google = self.baseline.google.clone();
        self.workflow = self.baseline.workflow;
        self.gpu_enabled = self.baseline.gpu_enabled;
        self.recovery = self.baseline.recovery.clamped();
        self.key_input.clear();
        self.staged_keys.clear();
        self.renaming_profile = false;
        self.delete_confirmation = None;
        self.active_help = None;
        self.status_is_error = false;
        self.status_message.clear();
        self.open = false;
    }

    pub fn set_status(&mut self, message: impl Into<String>, is_error: bool) {
        self.status_message = message.into();
        self.status_is_error = is_error;
    }
}

#[derive(Clone, PartialEq)]
pub enum SettingsAction {
    Save {
        snapshot: SettingsSnapshot,
        keys: BTreeMap<Uuid, Option<String>>,
    },
    Cancel,
    StopGoogleRequest,
    RefreshModels {
        profile_id: Uuid,
    },
    TestTranslate {
        profile_id: Uuid,
    },
    TestReadSelectedCrop {
        profile_id: Uuid,
    },
    PrepareModel(LocalModelKind),
    ImportModelFile(LocalModelKind),
    DownloadGpuRuntime,
    RecheckGpu,
    OpenStorageFolder(PathBuf),
    OpenToastHistory,
    OpenUrl(&'static str),
}

pub fn show_settings_modal(
    ctx: &egui::Context,
    draft: &mut SettingsDraft,
) -> Option<SettingsAction> {
    if !draft.open {
        return None;
    }

    let mut action = None;
    let mut request_close = false;
    let mut request_save = false;

    let screen = ctx.content_rect();
    let width = (screen.width() - 40.0).clamp(640.0, SETTINGS_WIDTH);
    let height = (screen.height() - 40.0).clamp(440.0, SETTINGS_HEIGHT);

    let frame = egui::Frame::NONE
        .fill(BG_WINDOW)
        .stroke(Stroke::new(1.0, BORDER_SUBTLE))
        .corner_radius(CornerRadius::same(8))
        .inner_margin(Margin::same(0));

    let modal = egui::Modal::new(egui::Id::unique("moxzk-unified-settings"))
        .frame(frame)
        .show(ctx, |ui| {
            ui.set_min_size(Vec2::new(width, height));
            ui.set_max_size(Vec2::new(width, height));

            // Title bar (42 DIP) matching Avalonia DialogTitleBar
            egui::Frame::NONE
                .fill(BG_TITLEBAR)
                .inner_margin(Margin::symmetric(16, 0))
                .show(ui, |ui| {
                    ui.set_min_size(Vec2::new(width, 42.0));
                    ui.set_max_size(Vec2::new(width, 42.0));
                    ui.horizontal_centered(|ui| {
                        ui.label(
                            egui::RichText::new("MOXZK")
                                .strong()
                                .size(14.0)
                                .color(TEXT_PRIMARY),
                        );
                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            let close_btn = egui::Button::new(
                                egui::RichText::new("×").size(18.0).color(TEXT_PRIMARY),
                            )
                            .fill(Color32::TRANSPARENT)
                            .stroke(Stroke::NONE)
                            .min_size(Vec2::new(34.0, 34.0));
                            if ui.add(close_btn).on_hover_text("ปิดหน้าต่าง").clicked() {
                                request_close = true;
                            }
                            ui.centered_and_justified(|ui| {
                                ui.label(
                                    egui::RichText::new("ตั้งค่าแอป")
                                        .size(14.0)
                                        .color(TEXT_PRIMARY),
                                );
                            });
                        });
                    });
                });

            // Main layout (20px horizontal, 16px vertical margin)
            let body_height = (height - 42.0 - 88.0 - 32.0).max(220.0);
            egui::Frame::NONE
                .inner_margin(Margin::symmetric(20, 16))
                .show(ui, |ui| {
                    // SettingsBody: left 156px categories + 18px gap + right ScrollViewer
                    ui.horizontal_top(|ui| {
                        ui.set_min_height(body_height);
                        ui.vertical(|ui| {
                            ui.set_width(156.0);
                            ui.spacing_mut().item_spacing.y = 4.0;
                            for tab in SettingsTab::ALL {
                                let selected = draft.active_tab == tab;
                                let fill = if selected {
                                    BG_TAB_SELECTED
                                } else {
                                    Color32::TRANSPARENT
                                };
                                let btn = egui::Button::new(
                                    egui::RichText::new(tab.label())
                                        .size(14.0)
                                        .color(TEXT_PRIMARY),
                                )
                                .fill(fill)
                                .stroke(Stroke::NONE)
                                .corner_radius(CornerRadius::same(4))
                                .min_size(Vec2::new(156.0, 34.0));
                                let resp = ui.add(btn);
                                if resp.hovered() && !selected {
                                    ui.painter().rect_filled(
                                        resp.rect,
                                        CornerRadius::same(4),
                                        BG_TAB_HOVER,
                                    );
                                    ui.painter().text(
                                        egui::pos2(resp.rect.left() + 12.0, resp.rect.center().y),
                                        egui::Align2::LEFT_CENTER,
                                        tab.label(),
                                        egui::FontId::proportional(14.0),
                                        TEXT_PRIMARY,
                                    );
                                }
                                if resp.clicked() {
                                    draft.active_tab = tab;
                                    draft.active_help = None;
                                }
                            }
                        });

                        ui.add_space(18.0);

                        let content_width = (width - 40.0 - 156.0 - 18.0).max(360.0);
                        ui.vertical(|ui| {
                            ui.set_width(content_width);
                            egui::ScrollArea::vertical()
                                .id_salt(("settings-tab-scroll", draft.active_tab as u8))
                                .max_height(body_height)
                                .show(ui, |ui| {
                                    ui.set_width((content_width - 8.0).max(320.0));
                                    match draft.active_tab {
                                        SettingsTab::GoogleAi => {
                                            render_google_tab(ui, draft, &mut action);
                                        }
                                        SettingsTab::Workflow => {
                                            render_workflow_tab(ui, draft);
                                        }
                                        SettingsTab::Images => {
                                            render_images_tab(ui, draft, &mut action);
                                        }
                                        SettingsTab::Models => {
                                            render_models_tab(ui, draft, &mut action);
                                        }
                                        SettingsTab::Gpu => {
                                            render_gpu_tab(ui, draft, &mut action);
                                        }
                                        SettingsTab::Recovery => {
                                            render_recovery_tab(ui, draft, &mut action);
                                        }
                                    }
                                });
                        });
                    });

                    ui.add_space(10.0);

                    // Footer: status / active help + ToastHistory icon on left, Cancel & Save on right
                    ui.vertical(|ui| {
                        ui.set_min_height(74.0);
                        let (footer_text, footer_color) = if !draft.status_message.is_empty() {
                            (
                                draft.status_message.as_str(),
                                if draft.status_is_error {
                                    TEXT_WARN
                                } else {
                                    TEXT_META
                                },
                            )
                        } else if let Some(help) = &draft.active_help {
                            (help.as_str(), TEXT_META)
                        } else {
                            ("", TEXT_META)
                        };

                        ui.allocate_ui_with_layout(
                            Vec2::new(width - 40.0, 34.0),
                            egui::Layout::left_to_right(egui::Align::TOP),
                            |ui| {
                                ui.add_space(44.0);
                                if !footer_text.is_empty() {
                                    ui.add(
                                        egui::Label::new(
                                            egui::RichText::new(footer_text)
                                                .size(12.5)
                                                .color(footer_color),
                                        )
                                        .wrap(),
                                    )
                                    .on_hover_text(footer_text);
                                }
                            },
                        );

                        ui.add_space(6.0);

                        ui.horizontal(|ui| {
                            let toast_btn = egui::Button::new(
                                egui::RichText::new("📋").size(15.0).color(TEXT_PRIMARY),
                            )
                            .fill(Color32::TRANSPARENT)
                            .stroke(Stroke::NONE)
                            .min_size(Vec2::new(32.0, 32.0));
                            if ui
                                .add(toast_btn)
                                .on_hover_text("ประวัติการแจ้งเตือน")
                                .clicked()
                            {
                                action = Some(SettingsAction::OpenToastHistory);
                            }

                            ui.with_layout(
                                egui::Layout::right_to_left(egui::Align::Center),
                                |ui| {
                                    ui.spacing_mut().item_spacing.x = 8.0;
                                    if draft.google_busy {
                                        let stop_btn = secondary_button("หยุดคำขอ", 96.0);
                                        if ui.add(stop_btn).clicked() {
                                            action = Some(SettingsAction::StopGoogleRequest);
                                        }
                                        ui.spinner();
                                    } else {
                                        let save_enabled = draft.delete_confirmation.is_none();
                                        let save_btn = primary_button("บันทึกการตั้งค่า", 107.0);
                                        if ui.add_enabled(save_enabled, save_btn).clicked() {
                                            request_save = true;
                                        }
                                        let cancel_btn = secondary_button("ยกเลิก", 64.0);
                                        if ui.add(cancel_btn).clicked() {
                                            request_close = true;
                                        }
                                    }
                                },
                            );
                        });
                    });
                });
        });

    if request_save {
        match draft.build_save_payload() {
            Ok((snapshot, keys)) => {
                return Some(SettingsAction::Save { snapshot, keys });
            }
            Err(error) => {
                draft.set_status(error, true);
            }
        }
    } else if request_close || modal.should_close() {
        if draft.google_busy {
            return Some(SettingsAction::StopGoogleRequest);
        }
        draft.cancel();
        return Some(SettingsAction::Cancel);
    }

    action
}

fn render_google_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    ui.horizontal(|ui| {
        section_heading(ui, "Google Gemini API");
        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
            let label = if draft.google_advanced {
                "กลับไปทั่วไป"
            } else {
                "ขั้นสูง…"
            };
            if ui.add(secondary_button(label, 112.0)).clicked() {
                draft.google_advanced = !draft.google_advanced;
            }
        });
    });

    ui.add_space(10.0);

    let editable = !draft.google_busy && draft.delete_confirmation.is_none();
    if !draft.google_advanced {
        ui.add_enabled_ui(editable, |ui| {
            // Row 1: Profile selector + Rename + Add Profile
            let mut selected = draft.google.active_profile;
            let selected_name = draft.selected_profile().name.clone();
            ui.horizontal(|ui| {
                fixed_label(ui, "โปรไฟล์ API", 104.0);
                ui.add_space(12.0);
                egui::ComboBox::from_id_salt("settings-google-profile")
                    .width(300.0)
                    .selected_text(&selected_name)
                    .show_ui(ui, |ui| {
                        for profile in &draft.google.profiles {
                            ui.selectable_value(&mut selected, profile.id, &profile.name);
                        }
                    });
                if ui.add(secondary_button("เปลี่ยนชื่อ", 77.0)).clicked() {
                    draft.renaming_profile = !draft.renaming_profile;
                }
                if ui
                    .add_enabled(
                        draft.google.profiles.len() < prefs::MAX_PROFILES,
                        secondary_button("เพิ่มโปรไฟล์", 89.0),
                    )
                    .clicked()
                {
                    if let Some(new_id) = draft.add_profile() {
                        selected = new_id;
                    }
                }
            });
            if selected != draft.google.active_profile {
                draft.select_profile(selected);
            }

            // Optional inline rename & delete profile row
            if draft.renaming_profile {
                ui.add_space(6.0);
                ui.horizontal(|ui| {
                    ui.add_space(116.0);
                    let active_id = draft.google.active_profile;
                    if let Some(profile) = draft
                        .google
                        .profiles
                        .iter_mut()
                        .find(|p| p.id == active_id)
                    {
                        ui.add(
                            egui::TextEdit::singleline(&mut profile.name)
                                .id_salt(("settings-profile-name", active_id))
                                .desired_width(300.0)
                                .char_limit(prefs::MAX_PROFILE_NAME)
                                .hint_text("ชื่อโปรไฟล์"),
                        );
                    }
                    if ui
                        .add_enabled(
                            draft.google.profiles.len() > 1,
                            secondary_button("ลบโปรไฟล์…", 96.0),
                        )
                        .clicked()
                    {
                        draft.delete_confirmation = Some(DeleteConfirmation::Profile);
                    }
                });
            }

            ui.add_space(7.0);

            // Row 2: Masked API key + delete key icon + create key link
            let active_id = draft.google.active_profile;
            let pending_delete = draft.staged_keys.get(&active_id).is_some_and(Option::is_none);
            let has_saved = draft.selected_profile_has_saved_key();
            let key_hint = if pending_delete {
                "รอลบเมื่อบันทึก"
            } else if has_saved {
                "มีคีย์ที่บันทึกไว้"
            } else {
                "วาง Google API key"
            };
            ui.horizontal(|ui| {
                fixed_label(ui, "API key", 104.0);
                ui.add_space(12.0);
                let mut edit = egui::TextEdit::singleline(&mut draft.key_input)
                    .id_salt(("settings-google-key", active_id))
                    .password(true)
                    .char_limit(1024)
                    .desired_width(370.0)
                    .hint_text(key_hint)
                    .show(ui);
                edit.state.clear_undoer();
                edit.state.store(ui.ctx(), edit.response.id);
                if edit.response.changed() {
                    draft.edit_key();
                }

                let del_btn = egui::Button::new(
                    egui::RichText::new("🗑").size(14.0).color(if has_saved && !pending_delete {
                        TEXT_PRIMARY
                    } else {
                        TEXT_META
                    }),
                )
                .fill(Color32::TRANSPARENT)
                .stroke(Stroke::NONE)
                .min_size(Vec2::new(32.0, 32.0));
                if ui
                    .add_enabled(has_saved && !pending_delete, del_btn)
                    .on_hover_text("ลบ API key ที่บันทึกไว้")
                    .clicked()
                {
                    draft.delete_confirmation = Some(DeleteConfirmation::ApiKey);
                }

                if ui
                    .add(link_button("สร้างคีย์"))
                    .on_hover_text("สร้างคีย์ใน Google AI Studio")
                    .clicked()
                {
                    *action = Some(SettingsAction::OpenUrl(GOOGLE_API_KEY_URL));
                }
            });

            // Row 3: Key state text
            ui.add_space(4.0);
            let key_state = if pending_delete {
                "จะลบ API key ของโปรไฟล์นี้เมื่อกดบันทึก"
            } else if !draft.key_input.trim().is_empty() {
                "จะบันทึก API key ใหม่เมื่อกดบันทึก"
            } else if has_saved {
                "มี API key ที่บันทึกไว้แล้ว"
            } else {
                "โปรไฟล์นี้ยังไม่มี API key"
            };
            ui.horizontal(|ui| {
                ui.add_space(116.0);
                ui.label(egui::RichText::new(key_state).size(12.5).color(TEXT_META));
            });

            ui.add_space(8.0);

            // Row 4: Model selector + Refresh + Test translate
            let models = draft
                .models_by_profile
                .get(&active_id)
                .cloned()
                .unwrap_or_default();
            let model_display = if draft.google.model.is_empty() {
                "โหลดรายชื่อแล้วเลือกโมเดล".to_owned()
            } else {
                draft.google.model.clone()
            };
            ui.horizontal(|ui| {
                fixed_label(ui, "โมเดล", 104.0);
                ui.add_space(12.0);
                let mut model_changed = false;
                egui::ComboBox::from_id_salt("settings-google-model")
                    .width(340.0)
                    .selected_text(&model_display)
                    .show_ui(ui, |ui| {
                        if models.is_empty() {
                            ui.label(
                                egui::RichText::new("กดปุ่มรีเฟรชเพื่อโหลดรายชื่อโมเดล")
                                    .color(TEXT_META),
                            );
                        } else {
                            for name in &models {
                                model_changed |= ui
                                    .selectable_value(&mut draft.google.model, name.clone(), name)
                                    .changed();
                            }
                        }
                    });
                if model_changed {
                    draft.google.adjust_thinking();
                }

                let refresh_btn = egui::Button::new(
                    egui::RichText::new("⟳").size(16.0).color(TEXT_PRIMARY),
                )
                .fill(Color32::TRANSPARENT)
                .stroke(Stroke::NONE)
                .min_size(Vec2::new(32.0, 32.0));
                if ui
                    .add(refresh_btn)
                    .on_hover_text("โหลดรายชื่อโมเดล")
                    .clicked()
                {
                    *action = Some(SettingsAction::RefreshModels {
                        profile_id: active_id,
                    });
                }

                if ui
                    .add(secondary_button("ทดสอบแปล", 88.0))
                    .on_hover_text("ทดสอบแปลข้อความด้วยโปรไฟล์ที่เลือก")
                    .clicked()
                {
                    *action = Some(SettingsAction::TestTranslate {
                        profile_id: active_id,
                    });
                }
            });

            ui.add_space(7.0);

            // Row 5: Target language
            ui.horizontal(|ui| {
                fixed_label(ui, "ภาษาแปล", 104.0);
                ui.add_space(12.0);
                egui::ComboBox::from_id_salt("settings-google-language")
                    .width(180.0)
                    .selected_text(language_thai_label(draft.google.language))
                    .show_ui(ui, |ui| {
                        for lang in Language::ALL {
                            ui.selectable_value(
                                &mut draft.google.language,
                                lang,
                                language_thai_label(lang),
                            );
                        }
                    });
            });
        });

        // Inline delete confirmation card
        if let Some(kind) = draft.delete_confirmation {
            ui.add_space(10.0);
            ui.horizontal(|ui| {
                ui.add_space(116.0);
                egui::Frame::NONE
                    .fill(BG_PANEL)
                    .stroke(Stroke::new(1.0, BORDER_SUBTLE))
                    .corner_radius(CornerRadius::same(6))
                    .inner_margin(Margin::same(10))
                    .show(ui, |ui| {
                        let item = match kind {
                            DeleteConfirmation::ApiKey => "API key ของโปรไฟล์",
                            DeleteConfirmation::Profile => "โปรไฟล์และ API key ของ",
                        };
                        ui.label(
                            egui::RichText::new(format!(
                                "ลบ{item} “{}” เมื่อบันทึกหรือไม่?",
                                draft.selected_profile().name
                            ))
                            .color(TEXT_PRIMARY),
                        );
                        ui.add_space(6.0);
                        ui.horizontal(|ui| {
                            if ui.add(secondary_button("เก็บไว้", 80.0)).clicked() {
                                draft.delete_confirmation = None;
                            }
                            let confirm_label = match kind {
                                DeleteConfirmation::ApiKey => "ลบ API key",
                                DeleteConfirmation::Profile => "ลบโปรไฟล์",
                            };
                            if ui.add(danger_button(confirm_label, 96.0)).clicked() {
                                draft.confirm_delete(kind);
                            }
                        });
                    });
            });
        }
    } else {
        // Google AI Advanced pane
        ui.add_enabled_ui(editable, |ui| {
            ui.horizontal(|ui| {
                fixed_label(ui, "ระดับความคิด", 104.0);
                ui.add_space(12.0);
                let levels = prefs::levels(&draft.google.model);
                egui::ComboBox::from_id_salt("settings-google-thinking")
                    .width(180.0)
                    .selected_text(thinking_thai_label(&draft.google.thinking))
                    .show_ui(ui, |ui| {
                        for &level in levels {
                            ui.selectable_value(
                                &mut draft.google.thinking,
                                level.to_owned(),
                                thinking_thai_label(level),
                            );
                        }
                    });
            });

            ui.add_space(12.0);
            ui.label(
                egui::RichText::new("โควตาและการใช้ข้อมูล")
                    .strong()
                    .size(14.0)
                    .color(TEXT_PRIMARY),
            );
            ui.add_space(4.0);
            ui.label(
                egui::RichText::new("ส่งต้นฉบับและบริบทเมื่อสั่งงาน ส่วนภาพขึ้นอยู่กับการตั้งค่า")
                    .size(12.5)
                    .color(TEXT_META),
            );
            ui.label(
                egui::RichText::new("โควตาและค่าบริการขึ้นกับโมเดลและโปรเจกต์ Google ที่ผูกกับคีย์")
                    .size(12.5)
                    .color(TEXT_META),
            );
            ui.add_space(8.0);
            ui.horizontal(|ui| {
                if ui
                    .add(link_button("ดูโควตา"))
                    .on_hover_text("ดูโควตาของโปรเจกต์ Google")
                    .clicked()
                {
                    *action = Some(SettingsAction::OpenUrl(GOOGLE_QUOTA_URL));
                }
                ui.add_space(8.0);
                if ui
                    .add(link_button("เงื่อนไขข้อมูล"))
                    .on_hover_text("ดูเงื่อนไขการใช้ข้อมูล Google")
                    .clicked()
                {
                    *action = Some(SettingsAction::OpenUrl(GOOGLE_TERMS_URL));
                }
            });
        });
    }
}

fn render_workflow_tab(ui: &mut egui::Ui, draft: &mut SettingsDraft) {
    section_heading(ui, "ค่าเริ่มต้นการทำงาน");
    ui.add_space(4.0);
    ui.label(
        egui::RichText::new("ใช้กับงานที่เริ่มใหม่")
            .size(12.5)
            .color(TEXT_META),
    );
    ui.add_space(10.0);

    let steps = [
        (Step::Detect, "ตรวจกรอบ"),
        (Step::Read, "อ่านต้นฉบับ"),
        (Step::Translate, "แปลภาษา"),
        (Step::Clean, "ลบข้อความบนภาพ"),
        (Step::Fit, "ปรับข้อความให้พอดี"),
    ];
    for (step, label) in steps {
        ui.horizontal(|ui| {
            fixed_label(ui, label, 175.0);
            ui.add_space(12.0);
            let policy = draft.workflow.policy(step);
            egui::ComboBox::from_id_salt(("settings-workflow-step", step as u8))
                .width(220.0)
                .selected_text(policy_thai_label(*policy))
                .show_ui(ui, |ui| {
                    for choice in Policy::ALL {
                        ui.selectable_value(policy, choice, policy_thai_label(choice));
                    }
                });
        });
        ui.add_space(5.0);
    }

    ui.horizontal(|ui| {
        fixed_label(ui, "ลำดับงาน", 175.0);
        ui.add_space(12.0);
        egui::ComboBox::from_id_salt("settings-workflow-traversal")
            .width(220.0)
            .selected_text(traversal_thai_label(draft.workflow.traversal))
            .show_ui(ui, |ui| {
                for choice in [Traversal::ByStage, Traversal::ByPage] {
                    ui.selectable_value(
                        &mut draft.workflow.traversal,
                        choice,
                        traversal_thai_label(choice),
                    );
                }
            });
    });
    ui.add_space(5.0);

    ui.horizontal(|ui| {
        fixed_label(ui, "เวลารอ Google (วินาที)", 175.0);
        ui.add_space(12.0);
        let mut timeout = draft.google.timeout_seconds;
        let resp = ui.add_sized(
            Vec2::new(96.0, 32.0),
            egui::DragValue::new(&mut timeout)
                .range(TIMEOUT_MIN..=TIMEOUT_MAX)
                .speed(5.0),
        );
        if resp.changed() {
            draft.set_timeout_seconds(timeout);
        }
        ui.add_space(8.0);
        help_button(
            ui,
            draft,
            "Google ทำครั้งละหนึ่งคำขอ และกดหยุดได้ระหว่างรอ",
        );
    });
}

fn render_images_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    ui.horizontal(|ui| {
        section_heading(ui, "ภาพสำหรับ Google");
        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
            let label = if draft.images_advanced {
                "กลับไปทั่วไป"
            } else {
                "ขั้นสูง…"
            };
            if ui.add(secondary_button(label, 112.0)).clicked() {
                draft.images_advanced = !draft.images_advanced;
            }
        });
    });

    ui.add_space(10.0);

    if !draft.images_advanced {
        ui.horizontal(|ui| {
            fixed_label(ui, "วิธีอ่านต้นฉบับ", 175.0);
            ui.add_space(12.0);
            egui::ComboBox::from_id_salt("settings-images-reader")
                .width(245.0)
                .selected_text(draft.workflow.reader.label())
                .show_ui(ui, |ui| {
                    for reader in Reader::ALL {
                        ui.selectable_value(&mut draft.workflow.reader, reader, reader.label());
                    }
                });
        });
        ui.add_space(6.0);

        ui.horizontal(|ui| {
            fixed_label(ui, "ภาพประกอบการแปล", 175.0);
            ui.add_space(12.0);
            let current = draft.google.translate_page_image;
            let mut next = current;
            egui::ComboBox::from_id_salt("settings-images-translate")
                .width(245.0)
                .selected_text(translation_image_label(current))
                .show_ui(ui, |ui| {
                    ui.selectable_value(&mut next, false, translation_image_label(false));
                    ui.selectable_value(&mut next, true, translation_image_label(true));
                });
            if next != current {
                draft.google.translate_page_image = next;
                draft.workflow.translate_page_image = next;
            }
        });

        ui.add_space(10.0);
        ui.label(
            egui::RichText::new("เมื่อแนบภาพ Gemini ใช้ภาพต้นฉบับเต็มหน้าช่วยแปล")
                .size(12.5)
                .color(TEXT_META),
        );
    } else {
        let active_id = draft.google.active_profile;
        let models = draft
            .models_by_profile
            .get(&active_id)
            .cloned()
            .unwrap_or_default();

        ui.horizontal(|ui| {
            fixed_label(ui, "โมเดลอ่านภาพ", 175.0);
            ui.add_space(12.0);
            let display = if draft.google.reading_model.is_empty() {
                "ใช้โมเดลแปล".to_owned()
            } else {
                draft.google.reading_model.clone()
            };
            let mut changed = false;
            egui::ComboBox::from_id_salt("settings-images-reading-model")
                .width(245.0)
                .selected_text(&display)
                .show_ui(ui, |ui| {
                    changed |= ui
                        .selectable_value(
                            &mut draft.google.reading_model,
                            String::new(),
                            "ใช้โมเดลแปล",
                        )
                        .changed();
                    for name in &models {
                        changed |= ui
                            .selectable_value(&mut draft.google.reading_model, name.clone(), name)
                            .changed();
                    }
                });
            if changed {
                draft.google.adjust_thinking();
            }
        });
        ui.add_space(5.0);

        ui.horizontal(|ui| {
            fixed_label(ui, "ระดับความคิดสำหรับอ่าน", 175.0);
            ui.add_space(12.0);
            let (reading_model, current_level) = draft.google.reader();
            let reading_model_owned = reading_model.to_owned();
            let mut level = current_level.to_owned();
            let levels = prefs::levels(&reading_model_owned);
            egui::ComboBox::from_id_salt("settings-images-reading-thinking")
                .width(245.0)
                .selected_text(thinking_thai_label(&level))
                .show_ui(ui, |ui| {
                    for &choice in levels {
                        ui.selectable_value(
                            &mut level,
                            choice.to_owned(),
                            thinking_thai_label(choice),
                        );
                    }
                });
            if level != current_level {
                draft.google.reading_thinking = Some(level);
            }
        });
        ui.add_space(5.0);

        ui.horizontal(|ui| {
            fixed_label(ui, "กรอบต่อคำขออ่านภาพ", 175.0);
            ui.add_space(12.0);
            ui.add_sized(
                Vec2::new(96.0, 32.0),
                egui::DragValue::new(&mut draft.google.crops_per_request)
                    .range(CROPS_MIN..=CROPS_MAX),
            );
        });
        ui.add_space(5.0);

        ui.horizontal(|ui| {
            fixed_label(ui, "ขนาดคำขอสูงสุด (MiB)", 175.0);
            ui.add_space(12.0);
            ui.add_sized(
                Vec2::new(96.0, 32.0),
                egui::DragValue::new(&mut draft.google.image_request_mib)
                    .range(PAYLOAD_MIB_MIN..=PAYLOAD_MIB_MAX),
            );
        });
        ui.add_space(9.0);

        if ui
            .checkbox(
                &mut draft.google.read_overview,
                "แนบภาพรวมหน้าเมื่ออ่านต้นฉบับด้วย Google",
            )
            .changed()
        {
            draft.workflow.read_overview = draft.google.read_overview;
        }
        ui.add_space(8.0);

        let test_btn = secondary_button("ทดสอบอ่านกรอบที่เลือก", 160.0);
        if ui
            .add_enabled(draft.has_selected_crop && !draft.google_busy, test_btn)
            .on_hover_text("ส่งครอปต้นฉบับของกรอบที่เลือก · ใช้ภาพรวมเมื่อเปิดตัวเลือก")
            .on_disabled_hover_text("เลือกกรอบต้นฉบับก่อนเปิดการตั้งค่า")
            .clicked()
        {
            *action = Some(SettingsAction::TestReadSelectedCrop {
                profile_id: active_id,
            });
        }
    }
}

fn render_models_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    section_heading(ui, "โมเดลในเครื่อง");
    ui.add_space(12.0);

    let rows = draft.model_rows.clone();
    for row in rows {
        ui.horizontal(|ui| {
            fixed_label(ui, row.kind.label(), 128.0);
            ui.add_space(8.0);

            let status_width = if row.kind.accepts_file_import() {
                195.0
            } else {
                290.0
            };
            ui.allocate_ui_with_layout(
                Vec2::new(status_width, 32.0),
                egui::Layout::left_to_right(egui::Align::Center),
                |ui| {
                    if row.busy {
                        ui.spinner();
                    }
                    ui.label(
                        egui::RichText::new(&row.status_text)
                            .size(13.0)
                            .color(TEXT_META),
                    );
                },
            );

            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                ui.spacing_mut().item_spacing.x = 6.0;
                help_button(ui, draft, row.kind.help_text());

                let prepare_label = row.kind.action_label(row.health);
                if ui
                    .add_enabled(!row.busy, secondary_button(prepare_label, 116.0))
                    .clicked()
                {
                    *action = Some(SettingsAction::PrepareModel(row.kind));
                }

                if row.kind.accepts_file_import()
                    && ui
                        .add_enabled(!row.busy, secondary_button("นำเข้าไฟล์…", 88.0))
                        .on_hover_text("ติดตั้งโมเดลจากไฟล์ .onnx ในเครื่อง")
                        .clicked()
                {
                    *action = Some(SettingsAction::ImportModelFile(row.kind));
                }
            });
        });
        ui.add_space(8.0);
    }
}

fn render_gpu_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    section_heading(ui, "เร่งการลบข้อความด้วย GPU");
    ui.add_space(10.0);

    let busy = draft.gpu_state.checking || draft.gpu_state.installing;
    ui.horizontal(|ui| {
        ui.add_enabled(
            draft.gpu_state.available && !busy,
            egui::Checkbox::new(
                &mut draft.gpu_enabled,
                "ใช้ NVIDIA GPU เพื่อลบข้อความและเตรียมมาสก์",
            ),
        );
        ui.add_space(8.0);
        help_button(
            ui,
            draft,
            "ชุด GPU ดาวน์โหลดแยกโดยไม่ต้องลง CUDA Toolkit\nแอปตรวจ VRAM ตามกรอบและใช้ CPU ต่อเมื่อพื้นที่ GPU ไม่พอ",
        );
    });

    ui.add_space(10.0);
    ui.horizontal(|ui| {
        if busy {
            ui.spinner();
        }
        ui.label(
            egui::RichText::new(&draft.gpu_state.status_text)
                .size(13.5)
                .color(TEXT_PRIMARY),
        );
    });

    ui.add_space(10.0);
    ui.horizontal(|ui| {
        ui.spacing_mut().item_spacing.x = 8.0;
        if ui
            .add_enabled(
                draft.gpu_state.can_install && !busy,
                secondary_button("ดาวน์โหลดชุด GPU", 133.0),
            )
            .clicked()
        {
            *action = Some(SettingsAction::DownloadGpuRuntime);
        }
        if ui
            .add_enabled(
                draft.gpu_state.can_recheck && !busy,
                secondary_button("ตรวจอีกครั้ง", 89.0),
            )
            .clicked()
        {
            *action = Some(SettingsAction::RecheckGpu);
        }
        if ui
            .add(secondary_button("ไดรเวอร์ NVIDIA", 121.0))
            .on_hover_text("เปิดหน้าดาวน์โหลดไดรเวอร์ NVIDIA")
            .clicked()
        {
            *action = Some(SettingsAction::OpenUrl(NVIDIA_DRIVER_URL));
        }
    });
}

fn render_recovery_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    section_heading(ui, "ไฟล์และการกู้คืน");
    ui.add_space(10.0);

    ui.horizontal(|ui| {
        ui.checkbox(&mut draft.recovery.enabled, "เก็บสำเนากู้คืนอัตโนมัติ");
        ui.add_space(8.0);
        help_button(
            ui,
            draft,
            "สำเนากู้คืนใช้เปิดงานที่ยังไม่ได้บันทึกเมื่อแอปปิดผิดปกติ",
        );
    });

    ui.add_space(10.0);
    ui.horizontal(|ui| {
        fixed_label(ui, "ช่วงเวลากู้คืน (วินาที)", 175.0);
        ui.add_space(12.0);
        let mut secs = draft.recovery.interval_seconds;
        let resp = ui.add_enabled(
            draft.recovery.enabled,
            egui::DragValue::new(&mut secs)
                .range(RECOVERY_INTERVAL_MIN..=RECOVERY_INTERVAL_MAX)
                .speed(5.0),
        );
        if resp.changed() {
            draft.set_recovery_interval(secs);
        }
    });

    ui.add_space(10.0);
    let path_str = draft.storage_path.display().to_string();
    let display_path = if path_str.is_empty() {
        "-"
    } else {
        path_str.as_str()
    };
    ui.add(
        egui::Label::new(
            egui::RichText::new(display_path)
                .size(12.5)
                .color(TEXT_META),
        )
        .truncate(),
    )
    .on_hover_text(display_path);

    ui.add_space(8.0);
    if ui
        .add_enabled(
            !draft.storage_path.as_os_str().is_empty(),
            secondary_button("เปิดโฟลเดอร์ข้อมูล", 125.0),
        )
        .clicked()
    {
        *action = Some(SettingsAction::OpenStorageFolder(draft.storage_path.clone()));
    }
}

fn section_heading(ui: &mut egui::Ui, title: &str) {
    ui.label(
        egui::RichText::new(title)
            .size(17.0)
            .strong()
            .color(TEXT_PRIMARY),
    );
}

fn fixed_label(ui: &mut egui::Ui, text: &str, width: f32) {
    ui.allocate_ui_with_layout(
        Vec2::new(width, 32.0),
        egui::Layout::left_to_right(egui::Align::Center),
        |ui| {
            ui.label(egui::RichText::new(text).size(13.5).color(TEXT_PRIMARY));
        },
    );
}

fn secondary_button(text: &str, min_width: f32) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.5).color(TEXT_ACCENT))
        .fill(BG_BUTTON)
        .stroke(Stroke::NONE)
        .corner_radius(CornerRadius::same(4))
        .min_size(Vec2::new(min_width, 32.0))
}

fn primary_button(text: &str, min_width: f32) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.5).color(Color32::WHITE))
        .fill(BG_PRIMARY)
        .stroke(Stroke::NONE)
        .corner_radius(CornerRadius::same(4))
        .min_size(Vec2::new(min_width, 32.0))
}

fn danger_button(text: &str, min_width: f32) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.5).color(Color32::WHITE))
        .fill(BG_DANGER)
        .stroke(Stroke::NONE)
        .corner_radius(CornerRadius::same(4))
        .min_size(Vec2::new(min_width, 32.0))
}

fn link_button(text: &str) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.5).color(TEXT_ACCENT))
        .fill(Color32::TRANSPARENT)
        .stroke(Stroke::NONE)
        .min_size(Vec2::new(0.0, 28.0))
}

fn help_button(ui: &mut egui::Ui, draft: &mut SettingsDraft, help_text: &str) {
    let btn = egui::Button::new(egui::RichText::new("?").size(13.0).color(TEXT_META))
        .fill(Color32::TRANSPARENT)
        .stroke(Stroke::NONE)
        .min_size(Vec2::new(26.0, 26.0));
    if ui.add(btn).on_hover_text(help_text).clicked() {
        if draft.active_help.as_deref() == Some(help_text) {
            draft.active_help = None;
        } else {
            draft.active_help = Some(help_text.to_owned());
        }
    }
}

pub fn policy_thai_label(policy: Policy) -> &'static str {
    match policy {
        Policy::Skip => "ไม่ทำ",
        Policy::Review => "ทำแล้วหยุดตรวจ",
        Policy::Automatic => "ต่ออัตโนมัติ",
    }
}

pub fn traversal_thai_label(traversal: Traversal) -> &'static str {
    match traversal {
        Traversal::ByStage => "ทั้งเรื่องทีละขั้น",
        Traversal::ByPage => "ทำจบทีละหน้า",
    }
}

pub fn translation_image_label(attach_full_page: bool) -> &'static str {
    if attach_full_page {
        "แนบภาพเต็มหน้า"
    } else {
        "ไม่แนบภาพ"
    }
}

pub fn language_thai_label(language: Language) -> &'static str {
    match language {
        Language::Thai => "ไทย",
        Language::English => "อังกฤษ",
        Language::Japanese => "ญี่ปุ่น",
        Language::Chinese => "จีน",
        Language::Korean => "เกาหลี",
    }
}

pub fn thinking_thai_label(level: &str) -> &str {
    match level {
        "default" => "ตามโมเดล",
        "minimal" => "ต่ำสุด (minimal)",
        "low" => "ต่ำ (low)",
        "medium" => "กลาง (medium)",
        "high" => "สูง (high)",
        "xhigh" => "สูงสุด (xhigh)",
        other => other,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn recovery_interval_clamps_to_avalonia_bounds() {
        assert_eq!(clamp_recovery_seconds(0), RECOVERY_INTERVAL_MIN);
        assert_eq!(clamp_recovery_seconds(14), RECOVERY_INTERVAL_MIN);
        assert_eq!(clamp_recovery_seconds(15), 15);
        assert_eq!(clamp_recovery_seconds(30), 30);
        assert_eq!(clamp_recovery_seconds(300), 300);
        assert_eq!(clamp_recovery_seconds(999), RECOVERY_INTERVAL_MAX);

        let mut draft = SettingsDraft::open_with(
            SettingsSnapshot {
                recovery: RecoverySettings {
                    enabled: true,
                    interval_seconds: 5,
                },
                ..Default::default()
            },
            SettingsTab::Recovery,
            PathBuf::from("C:/Moxzk/Data"),
        );
        assert_eq!(draft.recovery.interval_seconds, RECOVERY_INTERVAL_MIN);
        draft.set_recovery_interval(450);
        assert_eq!(draft.recovery.interval_seconds, RECOVERY_INTERVAL_MAX);
        draft.recovery.interval_seconds = 1;
        let (saved, _) = draft.build_save_payload().expect("valid payload");
        assert_eq!(saved.recovery.interval_seconds, RECOVERY_INTERVAL_MIN);
    }

    #[test]
    fn cancel_restores_baseline_and_discards_staged_key_and_profile_edits() {
        let baseline = SettingsSnapshot {
            gpu_enabled: false,
            recovery: RecoverySettings {
                enabled: true,
                interval_seconds: 45,
            },
            ..Default::default()
        };
        let mut draft = SettingsDraft::open_with(
            baseline.clone(),
            SettingsTab::GoogleAi,
            PathBuf::from("C:/Moxzk/Data"),
        );
        assert!(!draft.is_dirty());

        let new_id = draft.add_profile().expect("add profile");
        draft.key_input = "  fixture-secret-key  ".into();
        draft.edit_key();
        draft.gpu_enabled = true;
        draft.workflow.detect = Policy::Review;
        draft.workflow.traversal = Traversal::ByPage;
        draft.set_recovery_interval(120);
        draft.confirm_delete(DeleteConfirmation::ApiKey);

        assert!(draft.is_dirty());
        assert!(draft.staged_keys.contains_key(&new_id));
        assert_eq!(draft.google.profiles.len(), 2);

        draft.cancel();

        assert!(!draft.open);
        assert!(!draft.is_dirty());
        assert!(draft.staged_keys.is_empty());
        assert!(draft.key_input.is_empty());
        assert!(draft.google == baseline.google);
        assert_eq!(draft.workflow, baseline.workflow);
        assert_eq!(draft.gpu_enabled, baseline.gpu_enabled);
        assert_eq!(draft.recovery, baseline.recovery);
    }

    #[test]
    fn save_validates_trims_syncs_image_flags_and_updates_baseline() {
        let mut draft = SettingsDraft::open_with(
            SettingsSnapshot::default(),
            SettingsTab::Images,
            PathBuf::from("C:/Moxzk/Data"),
        );
        draft.google.profiles[0].name = "  สตูดิโอหลัก  ".into();
        draft.google.read_overview = true;
        draft.google.translate_page_image = true;
        draft.google.timeout_seconds = 900;
        draft.google.crops_per_request = 99;
        draft.google.image_request_mib = 0;
        draft.recovery.interval_seconds = 600;
        draft.gpu_enabled = true;
        draft.key_input = "AIzaSy-fixture-key".into();
        draft.edit_key();

        let (snapshot, keys) = draft.build_save_payload().expect("valid save payload");
        assert_eq!(snapshot.google.profiles[0].name, "สตูดิโอหลัก");
        assert_eq!(snapshot.google.timeout_seconds, TIMEOUT_MAX);
        assert_eq!(snapshot.google.crops_per_request, CROPS_MAX);
        assert_eq!(snapshot.google.image_request_mib, PAYLOAD_MIB_MIN);
        assert_eq!(snapshot.recovery.interval_seconds, RECOVERY_INTERVAL_MAX);
        assert!(snapshot.workflow.read_overview);
        assert!(snapshot.workflow.translate_page_image);
        assert!(snapshot.gpu_enabled);
        assert_eq!(
            keys.get(&Uuid::nil()).and_then(|v| v.as_deref()),
            Some("AIzaSy-fixture-key")
        );

        draft.apply_saved(snapshot.clone());
        assert!(!draft.open);
        assert!(!draft.is_dirty());
        assert!(draft.baseline == snapshot);
    }

    #[test]
    fn save_rejects_duplicate_or_blank_profile_names() {
        let mut draft = SettingsDraft::open_with(
            SettingsSnapshot::default(),
            SettingsTab::GoogleAi,
            PathBuf::new(),
        );
        draft.google.profiles[0].name = "   ".into();
        assert!(draft.build_save_payload().is_err());

        draft.google.profiles[0].name = "Studio".into();
        let second = draft.add_profile().expect("second profile");
        draft
            .google
            .profiles
            .iter_mut()
            .find(|p| p.id == second)
            .unwrap()
            .name = " studio ".into();
        assert!(draft.build_save_payload().is_err());
    }

    #[test]
    fn renders_all_six_tabs_without_panicking() {
        let ctx = egui::Context::default();
        let mut draft = SettingsDraft::open_with(
            SettingsSnapshot::default(),
            SettingsTab::GoogleAi,
            PathBuf::from("C:/Moxzk/Data"),
        );
        for tab in SettingsTab::ALL {
            draft.active_tab = tab;
            let mut output = ctx.run_ui(egui::RawInput::default(), |ui| {
                let _ = show_settings_modal(ui.ctx(), &mut draft);
            });
            assert!(!output.shapes.is_empty(), "tab {:?} rendered empty", tab);
            output.textures_delta.clear();
        }
        // Also verify advanced sub-panes
        draft.active_tab = SettingsTab::GoogleAi;
        draft.google_advanced = true;
        let mut output = ctx.run_ui(egui::RawInput::default(), |ui| {
            let _ = show_settings_modal(ui.ctx(), &mut draft);
        });
        assert!(!output.shapes.is_empty());
        output.textures_delta.clear();

        draft.active_tab = SettingsTab::Images;
        draft.images_advanced = true;
        let mut output = ctx.run_ui(egui::RawInput::default(), |ui| {
            let _ = show_settings_modal(ui.ctx(), &mut draft);
        });
        assert!(!output.shapes.is_empty());
        output.textures_delta.clear();

        // Verify all LocalModelHealth variants & action labels
        for health in [
            LocalModelHealth::Unknown,
            LocalModelHealth::Ready,
            LocalModelHealth::Missing,
            LocalModelHealth::Partial,
            LocalModelHealth::Damaged,
        ] {
            assert!(!LocalModelKind::Detect.action_label(health).is_empty());
        }
    }
}
