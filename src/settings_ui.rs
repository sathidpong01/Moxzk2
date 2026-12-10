use crate::{
    google::Language,
    google_preferences::{self as prefs, Preferences, Profile},
    icons::{self, Icon},
    ocr::Reader,
    workflow::{Policy, Recipe, Step, Traversal},
};
use eframe::egui::{self, Color32, CornerRadius, Margin, Rect, Sense, Stroke, Vec2};
use std::{collections::BTreeMap, path::PathBuf};
use uuid::Uuid;

pub const SETTINGS_WIDTH: f32 = 880.0;
pub const SETTINGS_HEIGHT: f32 = 540.0;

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

const NAV_RAIL_WIDTH: f32 = 196.0;
const HEADER_HEIGHT: f32 = 48.0;
const FOOTER_HEIGHT: f32 = 56.0;

// Moxzk dark theme palette
const BG_SHELL: Color32 = Color32::from_rgb(35, 36, 41); // #232429
const BG_CONTENT: Color32 = Color32::from_rgb(30, 31, 36); // #1E1F24
const BG_CARD: Color32 = Color32::from_rgb(42, 43, 49); // #2A2B31
const BG_INSPECTOR: Color32 = Color32::from_rgb(53, 54, 60); // #35363C
const BG_INPUT: Color32 = Color32::from_rgb(67, 68, 74); // #43444A
const BG_INPUT_HOVER: Color32 = Color32::from_rgb(76, 78, 86);
const BG_NAV_ACTIVE: Color32 = Color32::from_rgb(38, 52, 72);
const BG_NAV_HOVER: Color32 = Color32::from_rgb(44, 46, 54);
const BG_DANGER: Color32 = Color32::from_rgb(214, 73, 73);
const BG_CONFIRM_BANNER: Color32 = Color32::from_rgb(52, 34, 38);

const BORDER_SUBTLE: Color32 = Color32::from_rgb(58, 60, 68); // #3A3C44
const BORDER_CARD: Color32 = Color32::from_rgb(56, 58, 66); // #383A42
const BORDER_INPUT: Color32 = Color32::from_rgb(85, 87, 96); // #555760

const PRIMARY_BLUE: Color32 = Color32::from_rgb(78, 161, 255); // #4EA1FF
const EMERALD_READY: Color32 = Color32::from_rgb(52, 211, 153); // #34D399
const AMBER_WARN: Color32 = Color32::from_rgb(245, 158, 11); // #F59E0B
const CORAL_ERROR: Color32 = Color32::from_rgb(248, 113, 113); // #F87171

const PILL_GREEN_BG: Color32 = Color32::from_rgb(27, 57, 48);
const PILL_AMBER_BG: Color32 = Color32::from_rgb(62, 47, 25);
const PILL_RED_BG: Color32 = Color32::from_rgb(66, 33, 37);
const PILL_BLUE_BG: Color32 = Color32::from_rgb(33, 49, 71);
const PILL_NEUTRAL_BG: Color32 = Color32::from_rgb(50, 52, 60);

const TEXT_PRIMARY: Color32 = Color32::from_rgb(240, 242, 246);
const TEXT_SECONDARY: Color32 = Color32::from_rgb(198, 202, 212);
const TEXT_META: Color32 = Color32::from_rgb(154, 159, 170);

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

    pub fn icon(self) -> Icon {
        match self {
            Self::GoogleAi => Icon::ApiKey,
            Self::Workflow => Icon::Run,
            Self::Images => Icon::Import,
            Self::Models => Icon::InstallModel,
            Self::Gpu => Icon::Gpu,
            Self::Recovery => Icon::Recovery,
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

    pub fn icon(self) -> Icon {
        match self {
            Self::Detect => Icon::Detect,
            Self::Lama => Icon::Clean,
            Self::AutoOcr => Icon::InstallReader,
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
        .fill(BG_SHELL)
        .stroke(Stroke::new(1.0, BORDER_SUBTLE))
        .corner_radius(CornerRadius::same(10))
        .inner_margin(Margin::same(0));

    let modal = egui::Modal::new(egui::Id::unique("moxzk-unified-settings"))
        .frame(frame)
        .show(ctx, |ui| {
            apply_settings_visuals(ui);
            ui.spacing_mut().item_spacing = Vec2::ZERO;
            ui.set_min_size(Vec2::new(width, height));
            ui.set_max_size(Vec2::new(width, height));

            ui.vertical(|ui| {
                ui.spacing_mut().item_spacing = Vec2::ZERO;
                ui.set_min_size(Vec2::new(width, height));
                ui.set_max_size(Vec2::new(width, height));

                // 1. Clean Header Bar
                render_header_bar(ui, width, &mut request_close);
                draw_horizontal_divider(ui, width);

                // 2. Body: Left Navigation Rail (196px) + Divider + Card Content Area
                let body_height = (height - HEADER_HEIGHT - FOOTER_HEIGHT - 2.0).max(240.0);
                let content_width = (width - NAV_RAIL_WIDTH - 1.0).max(380.0);

                ui.horizontal_top(|ui| {
                    ui.spacing_mut().item_spacing = Vec2::ZERO;
                    ui.set_min_size(Vec2::new(width, body_height));
                    ui.set_max_size(Vec2::new(width, body_height));

                    ui.allocate_ui_with_layout(
                        Vec2::new(NAV_RAIL_WIDTH, body_height),
                        egui::Layout::top_down(egui::Align::LEFT),
                        |ui| {
                            ui.spacing_mut().item_spacing = Vec2::ZERO;
                            render_nav_rail(ui, body_height, draft);
                        },
                    );

                    draw_vertical_divider(ui, body_height);

                    ui.allocate_ui_with_layout(
                        Vec2::new(content_width, body_height),
                        egui::Layout::top_down(egui::Align::LEFT),
                        |ui| {
                            ui.spacing_mut().item_spacing = Vec2::ZERO;
                            egui::Frame::NONE
                                .fill(BG_CONTENT)
                                .inner_margin(Margin::symmetric(18, 16))
                                .show(ui, |ui| {
                                    let inner_w = (content_width - 36.0).max(320.0);
                                    let inner_h = (body_height - 32.0).max(180.0);
                                    ui.set_min_size(Vec2::new(inner_w, inner_h));
                                    ui.set_max_size(Vec2::new(inner_w, inner_h));
                                    ui.spacing_mut().item_spacing = Vec2::new(8.0, 8.0);

                                    egui::ScrollArea::vertical()
                                        .id_salt(("settings-tab-scroll", draft.active_tab as u8))
                                        .max_width(inner_w)
                                        .max_height(inner_h)
                                        .auto_shrink([false, false])
                                        .show(ui, |ui| {
                                            let scroll_w = (inner_w - 14.0).max(300.0);
                                            ui.vertical(|ui| {
                                                ui.set_width(scroll_w);
                                                ui.set_max_width(scroll_w);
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
                                                ui.add_space(4.0);
                                            });
                                        });
                                });
                        },
                    );
                });

                // 3. Fixed Bottom Footer
                draw_horizontal_divider(ui, width);
                render_footer_bar(
                    ui,
                    width,
                    draft,
                    &mut action,
                    &mut request_close,
                    &mut request_save,
                );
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

fn apply_settings_visuals(ui: &mut egui::Ui) {
    let visuals = ui.visuals_mut();
    visuals.extreme_bg_color = BG_INPUT;
    visuals.window_fill = BG_CARD;
    visuals.panel_fill = BG_SHELL;
    visuals.popup_shadow = egui::Shadow::NONE;

    visuals.widgets.noninteractive.bg_fill = BG_CARD;
    visuals.widgets.noninteractive.weak_bg_fill = BG_CARD;
    visuals.widgets.noninteractive.bg_stroke = Stroke::new(1.0, BORDER_CARD);
    visuals.widgets.noninteractive.fg_stroke = Stroke::new(1.0, TEXT_PRIMARY);

    visuals.widgets.inactive.bg_fill = BG_INPUT;
    visuals.widgets.inactive.weak_bg_fill = BG_INPUT;
    visuals.widgets.inactive.bg_stroke = Stroke::new(1.0, BORDER_INPUT);
    visuals.widgets.inactive.fg_stroke = Stroke::new(1.0, TEXT_PRIMARY);
    visuals.widgets.inactive.corner_radius = CornerRadius::same(6);

    visuals.widgets.hovered.bg_fill = BG_INPUT_HOVER;
    visuals.widgets.hovered.weak_bg_fill = BG_INPUT_HOVER;
    visuals.widgets.hovered.bg_stroke = Stroke::new(1.0, PRIMARY_BLUE);
    visuals.widgets.hovered.fg_stroke = Stroke::new(1.0, TEXT_PRIMARY);
    visuals.widgets.hovered.corner_radius = CornerRadius::same(6);

    visuals.widgets.active.bg_fill = BG_INPUT_HOVER;
    visuals.widgets.active.weak_bg_fill = BG_INPUT_HOVER;
    visuals.widgets.active.bg_stroke = Stroke::new(1.0, PRIMARY_BLUE);
    visuals.widgets.active.fg_stroke = Stroke::new(1.0, Color32::WHITE);
    visuals.widgets.active.corner_radius = CornerRadius::same(6);

    visuals.widgets.open.bg_fill = BG_INPUT;
    visuals.widgets.open.weak_bg_fill = BG_INPUT;
    visuals.widgets.open.bg_stroke = Stroke::new(1.0, PRIMARY_BLUE);
    visuals.widgets.open.fg_stroke = Stroke::new(1.0, TEXT_PRIMARY);

    visuals.selection.bg_fill = Color32::from_rgba_unmultiplied(78, 161, 255, 72);
    visuals.selection.stroke = Stroke::new(1.0, PRIMARY_BLUE);
}

fn draw_horizontal_divider(ui: &mut egui::Ui, width: f32) {
    let (rect, _) = ui.allocate_exact_size(Vec2::new(width, 1.0), Sense::hover());
    ui.painter().rect_filled(rect, 0.0, BORDER_SUBTLE);
}

fn draw_vertical_divider(ui: &mut egui::Ui, height: f32) {
    let (rect, _) = ui.allocate_exact_size(Vec2::new(1.0, height), Sense::hover());
    ui.painter().rect_filled(rect, 0.0, BORDER_SUBTLE);
}

fn render_header_bar(ui: &mut egui::Ui, width: f32, request_close: &mut bool) {
    egui::Frame::NONE
        .fill(BG_SHELL)
        .corner_radius(CornerRadius {
            nw: 10,
            ne: 10,
            sw: 0,
            se: 0,
        })
        .inner_margin(Margin::symmetric(16, 0))
        .show(ui, |ui| {
            ui.set_min_size(Vec2::new(width - 32.0, HEADER_HEIGHT));
            ui.set_max_size(Vec2::new(width - 32.0, HEADER_HEIGHT));
            ui.horizontal_centered(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                ui.add(icons::sized_image(Icon::Settings, 18.0).tint(PRIMARY_BLUE));
                ui.label(
                    egui::RichText::new("ตั้งค่าแอป")
                        .strong()
                        .size(15.0)
                        .color(TEXT_PRIMARY),
                );

                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    ui.push_id("settings-header-close", |ui| {
                        let close_resp = icon_ghost_button(ui, Icon::Close, 16.0, 32.0, TEXT_META);
                        if close_resp.on_hover_text("ปิดหน้าต่าง").clicked() {
                            *request_close = true;
                        }
                    });
                });
            });
        });
}

fn render_nav_rail(ui: &mut egui::Ui, body_height: f32, draft: &mut SettingsDraft) {
    egui::Frame::NONE
        .fill(BG_SHELL)
        .inner_margin(Margin::symmetric(10, 12))
        .show(ui, |ui| {
            let inner_w = NAV_RAIL_WIDTH - 20.0;
            let inner_h = (body_height - 24.0).max(160.0);
            ui.vertical(|ui| {
                ui.set_min_size(Vec2::new(inner_w, inner_h));
                ui.set_max_size(Vec2::new(inner_w, inner_h));
                ui.spacing_mut().item_spacing = Vec2::new(0.0, 4.0);

                for tab in SettingsTab::ALL {
                    let selected = draft.active_tab == tab;
                    ui.push_id(("settings-nav-tab", tab as u8), |ui| {
                        let (rect, resp) =
                            ui.allocate_exact_size(Vec2::new(inner_w, 38.0), Sense::click());

                        let bg = if selected {
                            BG_NAV_ACTIVE
                        } else if resp.hovered() {
                            BG_NAV_HOVER
                        } else {
                            Color32::TRANSPARENT
                        };
                        if bg != Color32::TRANSPARENT {
                            ui.painter().rect_filled(rect, CornerRadius::same(6), bg);
                        }

                        // 3px #4EA1FF left accent bar for active item
                        if selected {
                            let bar = Rect::from_min_max(
                                egui::pos2(rect.left(), rect.top() + 5.0),
                                egui::pos2(rect.left() + 3.0, rect.bottom() - 5.0),
                            );
                            ui.painter()
                                .rect_filled(bar, CornerRadius::same(2), PRIMARY_BLUE);
                        }

                        let icon_tint = if selected { PRIMARY_BLUE } else { TEXT_META };
                        let text_color = if selected || resp.hovered() {
                            TEXT_PRIMARY
                        } else {
                            TEXT_SECONDARY
                        };

                        let icon_rect = Rect::from_center_size(
                            egui::pos2(rect.left() + 20.0, rect.center().y),
                            Vec2::splat(16.0),
                        );
                        icons::sized_image(tab.icon(), 16.0)
                            .tint(icon_tint)
                            .paint_at(ui, icon_rect);

                        let galley = ui.painter().layout_no_wrap(
                            tab.label().to_owned(),
                            egui::FontId::proportional(13.5),
                            text_color,
                        );
                        let text_pos = egui::pos2(
                            rect.left() + 36.0,
                            rect.center().y - galley.size().y * 0.5,
                        );
                        ui.painter().galley(text_pos, galley, text_color);

                        if resp.clicked() {
                            draft.active_tab = tab;
                            draft.active_help = None;
                        }
                    });
                }
            });
        });
}

fn render_footer_bar(
    ui: &mut egui::Ui,
    width: f32,
    draft: &SettingsDraft,
    action: &mut Option<SettingsAction>,
    request_close: &mut bool,
    request_save: &mut bool,
) {
    egui::Frame::NONE
        .fill(BG_SHELL)
        .corner_radius(CornerRadius {
            nw: 0,
            ne: 0,
            sw: 10,
            se: 10,
        })
        .inner_margin(Margin::symmetric(16, 0))
        .show(ui, |ui| {
            ui.set_min_size(Vec2::new(width - 32.0, FOOTER_HEIGHT));
            ui.set_max_size(Vec2::new(width - 32.0, FOOTER_HEIGHT));

            ui.horizontal_centered(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;

                // Left: ToastHistory button + inline status/feedback pill
                ui.push_id("settings-footer-toast-history", |ui| {
                    let resp =
                        icon_ghost_button(ui, Icon::ToastHistory, 16.0, 32.0, TEXT_SECONDARY);
                    if resp.on_hover_text("ประวัติการแจ้งเตือน").clicked() {
                        *action = Some(SettingsAction::OpenToastHistory);
                    }
                });

                if !draft.status_message.is_empty() {
                    let (fg, bg) = if draft.status_is_error {
                        (CORAL_ERROR, PILL_RED_BG)
                    } else {
                        (EMERALD_READY, PILL_GREEN_BG)
                    };
                    inline_feedback_pill(ui, &draft.status_message, fg, bg, (width - 340.0).max(160.0));
                } else if let Some(help) = &draft.active_help {
                    let first_line = help.lines().next().unwrap_or(help.as_str());
                    inline_feedback_pill(
                        ui,
                        first_line,
                        TEXT_SECONDARY,
                        PILL_NEUTRAL_BG,
                        (width - 340.0).max(160.0),
                    )
                    .on_hover_text(help);
                }

                // Right: Cancel & Primary Save (or Stop while busy)
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    ui.spacing_mut().item_spacing.x = 8.0;
                    if draft.google_busy {
                        ui.push_id("settings-footer-stop", |ui| {
                            if ui.add(secondary_button("หยุดคำขอ", 96.0)).clicked() {
                                *action = Some(SettingsAction::StopGoogleRequest);
                            }
                        });
                        ui.spinner();
                    } else {
                        let save_enabled = draft.delete_confirmation.is_none();
                        ui.push_id("settings-footer-save", |ui| {
                            if ui
                                .add_enabled(save_enabled, primary_button("บันทึกการตั้งค่า", 122.0))
                                .clicked()
                            {
                                *request_save = true;
                            }
                        });
                        ui.push_id("settings-footer-cancel", |ui| {
                            if ui.add(secondary_button("ยกเลิก", 76.0)).clicked() {
                                *request_close = true;
                            }
                        });
                    }
                });
            });
        });
}

fn render_google_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    let editable = !draft.google_busy && draft.delete_confirmation.is_none();
    let active_id = draft.google.active_profile;

    // Card 1: โปรไฟล์และคีย์ API
    settings_card(
        ui,
        "settings-card-google-profile",
        "โปรไฟล์และคีย์ API",
        Some("จัดการโปรไฟล์และคีย์สำหรับเชื่อมต่อ Google Gemini"),
        |ui| {
            ui.add_enabled_ui(editable, |ui| {
                // Profile selector + compact Rename / Add / Delete buttons
                let mut selected = draft.google.active_profile;
                let selected_name = draft.selected_profile().name.clone();
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 6.0;
                    field_label(ui, "โปรไฟล์", 86.0);
                    egui::ComboBox::from_id_salt("settings-google-profile")
                        .width(220.0)
                        .selected_text(&selected_name)
                        .show_ui(ui, |ui| {
                            for profile in &draft.google.profiles {
                                ui.selectable_value(&mut selected, profile.id, &profile.name);
                            }
                        });

                    ui.push_id("settings-profile-rename-btn", |ui| {
                        let label = if draft.renaming_profile {
                            "เสร็จสิ้น"
                        } else {
                            "เปลี่ยนชื่อ"
                        };
                        if ui.add(compact_button(label, 68.0)).clicked() {
                            draft.renaming_profile = !draft.renaming_profile;
                        }
                    });

                    ui.push_id("settings-profile-add-btn", |ui| {
                        if ui
                            .add_enabled(
                                draft.google.profiles.len() < prefs::MAX_PROFILES,
                                compact_button("+ เพิ่ม", 60.0),
                            )
                            .on_hover_text("เพิ่มโปรไฟล์ใหม่")
                            .clicked()
                        {
                            if let Some(new_id) = draft.add_profile() {
                                selected = new_id;
                            }
                        }
                    });

                    ui.push_id("settings-profile-delete-btn", |ui| {
                        let can_delete = draft.google.profiles.len() > 1;
                        let tint = if can_delete { CORAL_ERROR } else { TEXT_META };
                        if ui
                            .add_enabled(can_delete, icon_surface_button(Icon::Delete, 15.0, 30.0, tint))
                            .on_hover_text("ลบโปรไฟล์นี้")
                            .on_disabled_hover_text("ต้องมีอย่างน้อย 1 โปรไฟล์")
                            .clicked()
                        {
                            draft.delete_confirmation = Some(DeleteConfirmation::Profile);
                        }
                    });
                });
                if selected != draft.google.active_profile {
                    draft.select_profile(selected);
                }

                // Inline rename input
                if draft.renaming_profile {
                    ui.add_space(6.0);
                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing.x = 6.0;
                        field_label(ui, "ชื่อโปรไฟล์", 86.0);
                        let current_id = draft.google.active_profile;
                        if let Some(profile) = draft
                            .google
                            .profiles
                            .iter_mut()
                            .find(|p| p.id == current_id)
                        {
                            ui.add(
                                egui::TextEdit::singleline(&mut profile.name)
                                    .id_salt(("settings-profile-name", current_id))
                                    .desired_width(220.0)
                                    .char_limit(prefs::MAX_PROFILE_NAME)
                                    .hint_text("ระบุชื่อโปรไฟล์"),
                            );
                        }
                    });
                }

                ui.add_space(10.0);

                // Masked API key row
                let current_id = draft.google.active_profile;
                let pending_delete = draft
                    .staged_keys
                    .get(&current_id)
                    .is_some_and(Option::is_none);
                let has_saved = draft.selected_profile_has_saved_key();
                let key_hint = if pending_delete {
                    "รอลบเมื่อบันทึก"
                } else if has_saved {
                    "มีคีย์ที่บันทึกไว้แล้ว (วางใหม่เพื่อเปลี่ยน)"
                } else {
                    "วาง Google API key ที่นี่"
                };

                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 6.0;
                    field_label(ui, "API key", 86.0);
                    let mut edit = egui::TextEdit::singleline(&mut draft.key_input)
                        .id_salt(("settings-google-key", current_id))
                        .password(true)
                        .char_limit(1024)
                        .desired_width(276.0)
                        .hint_text(key_hint)
                        .show(ui);
                    edit.state.clear_undoer();
                    edit.state.store(ui.ctx(), edit.response.id);
                    if edit.response.changed() {
                        draft.edit_key();
                    }

                    ui.push_id("settings-api-key-delete-btn", |ui| {
                        let can_del_key = has_saved && !pending_delete;
                        let tint = if can_del_key { CORAL_ERROR } else { TEXT_META };
                        if ui
                            .add_enabled(
                                can_del_key,
                                icon_surface_button(Icon::Delete, 15.0, 30.0, tint),
                            )
                            .on_hover_text("ลบ API key ที่บันทึกไว้")
                            .clicked()
                        {
                            draft.delete_confirmation = Some(DeleteConfirmation::ApiKey);
                        }
                    });

                    ui.push_id("settings-create-key-link", |ui| {
                        if ui
                            .add(link_button("สร้างคีย์"))
                            .on_hover_text("เปิด Google AI Studio เพื่อสร้างคีย์")
                            .clicked()
                        {
                            *action = Some(SettingsAction::OpenUrl(GOOGLE_API_KEY_URL));
                        }
                    });
                });

                // Status pill row
                ui.add_space(6.0);
                ui.horizontal(|ui| {
                    ui.add_space(92.0);
                    if pending_delete {
                        status_pill(ui, "รอลบเมื่อบันทึก", CORAL_ERROR, PILL_RED_BG);
                        ui.label(
                            egui::RichText::new("จะลบ API key ของโปรไฟล์นี้เมื่อกดบันทึก")
                                .size(12.0)
                                .color(TEXT_META),
                        );
                    } else if !draft.key_input.trim().is_empty() {
                        status_pill(ui, "พร้อมบันทึกคีย์ใหม่", PRIMARY_BLUE, PILL_BLUE_BG);
                        ui.label(
                            egui::RichText::new("จะบันทึกคีย์ใหม่เมื่อกดบันทึกการตั้งค่า")
                                .size(12.0)
                                .color(TEXT_META),
                        );
                    } else if has_saved {
                        status_pill(ui, "มีคีย์แล้ว", EMERALD_READY, PILL_GREEN_BG);
                        ui.label(
                            egui::RichText::new("พร้อมเชื่อมต่อ Google Gemini")
                                .size(12.0)
                                .color(TEXT_META),
                        );
                    } else {
                        status_pill(ui, "ยังไม่มีคีย์", AMBER_WARN, PILL_AMBER_BG);
                        ui.label(
                            egui::RichText::new("วาง API key เพื่อเริ่มใช้งานแปลและอ่านภาพ")
                                .size(12.0)
                                .color(TEXT_META),
                        );
                    }
                });
            });

            // Inline delete confirmation banner
            if let Some(kind) = draft.delete_confirmation {
                ui.add_space(10.0);
                egui::Frame::NONE
                    .fill(BG_CONFIRM_BANNER)
                    .stroke(Stroke::new(1.0, CORAL_ERROR))
                    .corner_radius(CornerRadius::same(6))
                    .inner_margin(Margin::same(10))
                    .show(ui, |ui| {
                        let item = match kind {
                            DeleteConfirmation::ApiKey => "API key ของโปรไฟล์",
                            DeleteConfirmation::Profile => "โปรไฟล์และ API key ของ",
                        };
                        ui.horizontal(|ui| {
                            ui.label(
                                egui::RichText::new(format!(
                                    "ลบ{item} “{}” เมื่อบันทึกหรือไม่?",
                                    draft.selected_profile().name
                                ))
                                .size(13.0)
                                .color(TEXT_PRIMARY),
                            );
                            ui.with_layout(
                                egui::Layout::right_to_left(egui::Align::Center),
                                |ui| {
                                    ui.spacing_mut().item_spacing.x = 6.0;
                                    let confirm_label = match kind {
                                        DeleteConfirmation::ApiKey => "ลบ API key",
                                        DeleteConfirmation::Profile => "ลบโปรไฟล์",
                                    };
                                    ui.push_id("settings-confirm-delete-ok", |ui| {
                                        if ui.add(danger_button(confirm_label, 88.0)).clicked() {
                                            draft.confirm_delete(kind);
                                        }
                                    });
                                    ui.push_id("settings-confirm-delete-cancel", |ui| {
                                        if ui.add(compact_button("เก็บไว้", 68.0)).clicked() {
                                            draft.delete_confirmation = None;
                                        }
                                    });
                                },
                            );
                        });
                    });
            }
        },
    );

    ui.add_space(12.0);

    // Card 2: โมเดลและภาษา
    settings_card(
        ui,
        "settings-card-google-model",
        "โมเดลและภาษา",
        None,
        |ui| {
            ui.add_enabled_ui(editable, |ui| {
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
                    ui.spacing_mut().item_spacing.x = 6.0;
                    field_label(ui, "โมเดลแปล", 86.0);
                    let mut model_changed = false;
                    egui::ComboBox::from_id_salt("settings-google-model")
                        .width(280.0)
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
                                        .selectable_value(
                                            &mut draft.google.model,
                                            name.clone(),
                                            name,
                                        )
                                        .changed();
                                }
                            }
                        });
                    if model_changed {
                        draft.google.adjust_thinking();
                    }

                    ui.push_id("settings-google-refresh-models", |ui| {
                        if ui
                            .add(icon_surface_button(
                                Icon::Refresh,
                                15.0,
                                30.0,
                                TEXT_PRIMARY,
                            ))
                            .on_hover_text("โหลดรายชื่อโมเดล")
                            .clicked()
                        {
                            *action = Some(SettingsAction::RefreshModels {
                                profile_id: active_id,
                            });
                        }
                    });

                    ui.push_id("settings-google-test-translate", |ui| {
                        if ui
                            .add(compact_button("ทดสอบแปล", 86.0))
                            .on_hover_text("ทดสอบแปลข้อความด้วยโปรไฟล์ที่เลือก")
                            .clicked()
                        {
                            *action = Some(SettingsAction::TestTranslate {
                                profile_id: active_id,
                            });
                        }
                    });
                });

                ui.add_space(8.0);

                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 6.0;
                    field_label(ui, "ภาษาปลายทาง", 86.0);
                    egui::ComboBox::from_id_salt("settings-google-language")
                        .width(190.0)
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
        },
    );

    ui.add_space(12.0);

    // Collapsible Card 3: ตัวเลือกขั้นสูง
    collapsible_card(
        ui,
        "settings-card-google-advanced",
        "ตัวเลือกขั้นสูง",
        "โมเดลอ่านภาพ ระดับความคิด และลิงก์โควตา",
        &mut draft.google_advanced,
        |ui| {
            ui.add_enabled_ui(editable, |ui| {
                let models = draft
                    .models_by_profile
                    .get(&active_id)
                    .cloned()
                    .unwrap_or_default();

                // Reading model
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 8.0;
                    field_label(ui, "โมเดลอ่านภาพ", 150.0);
                    let display = if draft.google.reading_model.is_empty() {
                        "ใช้โมเดลแปล".to_owned()
                    } else {
                        draft.google.reading_model.clone()
                    };
                    let mut changed = false;
                    egui::ComboBox::from_id_salt("settings-google-reading-model")
                        .width(240.0)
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
                                    .selectable_value(
                                        &mut draft.google.reading_model,
                                        name.clone(),
                                        name,
                                    )
                                    .changed();
                            }
                        });
                    if changed {
                        draft.google.adjust_thinking();
                    }
                });

                ui.add_space(8.0);

                // Translation thinking level
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 8.0;
                    field_label(ui, "ระดับความคิด (แปล)", 150.0);
                    let levels = prefs::levels(&draft.google.model);
                    egui::ComboBox::from_id_salt("settings-google-thinking")
                        .width(240.0)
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

                ui.add_space(8.0);

                // Reading thinking level
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 8.0;
                    field_label(ui, "ระดับความคิด (อ่านภาพ)", 150.0);
                    let (reading_model, current_level) = draft.google.reader();
                    let reading_model_owned = reading_model.to_owned();
                    let mut level = current_level.to_owned();
                    let levels = prefs::levels(&reading_model_owned);
                    egui::ComboBox::from_id_salt("settings-google-reading-thinking")
                        .width(240.0)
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

                ui.add_space(10.0);
                ui.label(
                    egui::RichText::new(
                        "โควตาและค่าบริการขึ้นกับโมเดลและโปรเจกต์ Google ที่ผูกกับ API key",
                    )
                    .size(12.0)
                    .color(TEXT_META),
                );
                ui.add_space(4.0);
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 10.0;
                    ui.push_id("settings-google-quota-link", |ui| {
                        if ui
                            .add(link_button("ดูโควตา"))
                            .on_hover_text("ดูโควตาของโปรเจกต์ Google")
                            .clicked()
                        {
                            *action = Some(SettingsAction::OpenUrl(GOOGLE_QUOTA_URL));
                        }
                    });
                    ui.push_id("settings-google-terms-link", |ui| {
                        if ui
                            .add(link_button("เงื่อนไขข้อมูล"))
                            .on_hover_text("ดูเงื่อนไขการใช้ข้อมูล Google")
                            .clicked()
                        {
                            *action = Some(SettingsAction::OpenUrl(GOOGLE_TERMS_URL));
                        }
                    });
                });
            });
        },
    );
}

fn render_workflow_tab(ui: &mut egui::Ui, draft: &mut SettingsDraft) {
    // Card 1: นโยบายแต่ละขั้น
    settings_card(
        ui,
        "settings-card-workflow-policies",
        "นโยบายแต่ละขั้น",
        Some("ใช้เป็นค่าเริ่มต้นสำหรับงานที่เริ่มใหม่"),
        |ui| {
            let steps = [
                (Step::Detect, Icon::Detect, "ตรวจกรอบ"),
                (Step::Read, Icon::Ocr, "อ่านต้นฉบับ"),
                (Step::Translate, Icon::Translate, "แปลภาษา"),
                (Step::Clean, Icon::Clean, "ลบข้อความบนภาพ"),
                (Step::Fit, Icon::TextFit, "ปรับข้อความให้พอดี"),
            ];

            for (idx, (step, icon, label)) in steps.into_iter().enumerate() {
                if idx > 0 {
                    ui.add_space(6.0);
                }
                ui.push_id(("settings-workflow-row", step as u8), |ui| {
                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing.x = 10.0;
                        ui.add(icons::sized_image(icon, 16.0).tint(PRIMARY_BLUE));
                        field_label(ui, label, 170.0);

                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            let policy = draft.workflow.policy(step);
                            egui::ComboBox::from_id_salt(("settings-workflow-step", step as u8))
                                .width(210.0)
                                .selected_text(policy_thai_label(*policy))
                                .show_ui(ui, |ui| {
                                    for choice in Policy::ALL {
                                        ui.selectable_value(
                                            policy,
                                            choice,
                                            policy_thai_label(choice),
                                        );
                                    }
                                });
                        });
                    });
                });
            }
        },
    );

    ui.add_space(12.0);

    // Card 2: ลำดับและการเชื่อมต่อ
    settings_card(
        ui,
        "settings-card-workflow-order",
        "ลำดับและการเชื่อมต่อ",
        None,
        |ui| {
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                field_label(ui, "ลำดับการทำงาน", 196.0);
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    egui::ComboBox::from_id_salt("settings-workflow-traversal")
                        .width(210.0)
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
            });

            ui.add_space(10.0);

            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                field_label(ui, "เวลารอ Google (วินาที)", 196.0);
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    help_button(
                        ui,
                        "settings-workflow-timeout-help",
                        draft,
                        "Google ทำครั้งละหนึ่งคำขอ และกดหยุดได้ระหว่างรอ",
                    );
                    let mut timeout = draft.google.timeout_seconds;
                    let resp = ui.add_sized(
                        Vec2::new(96.0, 28.0),
                        egui::DragValue::new(&mut timeout)
                            .range(TIMEOUT_MIN..=TIMEOUT_MAX)
                            .speed(5.0)
                            .suffix(" วิ"),
                    );
                    if resp.changed() {
                        draft.set_timeout_seconds(timeout);
                    }
                });
            });
        },
    );
}

fn render_images_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    let active_id = draft.google.active_profile;

    // Card 1: การส่งภาพให้ Google
    settings_card(
        ui,
        "settings-card-images-main",
        "การส่งภาพให้ Google",
        Some("ควบคุมการส่งภาพต้นฉบับเมื่ออ่านและแปลด้วย Gemini"),
        |ui| {
            // Reader selector
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                field_label(ui, "วิธีอ่านต้นฉบับ", 150.0);
                egui::ComboBox::from_id_salt("settings-images-reader")
                    .width(250.0)
                    .selected_text(draft.workflow.reader.label())
                    .show_ui(ui, |ui| {
                        for reader in Reader::ALL {
                            ui.selectable_value(&mut draft.workflow.reader, reader, reader.label());
                        }
                    });
            });

            ui.add_space(12.0);
            card_inner_divider(ui);
            ui.add_space(10.0);

            // Toggle row 1: Full-page translation image
            ui.push_id("settings-images-translate-toggle", |ui| {
                ui.horizontal(|ui| {
                    if ui
                        .checkbox(
                            &mut draft.google.translate_page_image,
                            egui::RichText::new("แนบภาพต้นฉบับเต็มหน้าช่วยแปล")
                                .size(13.5)
                                .color(TEXT_PRIMARY),
                        )
                        .changed()
                    {
                        draft.workflow.translate_page_image = draft.google.translate_page_image;
                    }
                    let (fg, bg) = if draft.google.translate_page_image {
                        (EMERALD_READY, PILL_GREEN_BG)
                    } else {
                        (TEXT_META, PILL_NEUTRAL_BG)
                    };
                    status_pill(
                        ui,
                        translation_image_label(draft.google.translate_page_image),
                        fg,
                        bg,
                    );
                });
                ui.horizontal(|ui| {
                    ui.add_space(24.0);
                    ui.label(
                        egui::RichText::new(
                            "เมื่อเปิด Gemini จะใช้ภาพต้นฉบับเต็มหน้าช่วยเข้าใจบริบทและน้ำเสียงของตัวละคร",
                        )
                        .size(12.0)
                        .color(TEXT_META),
                    );
                });
            });

            ui.add_space(10.0);

            // Toggle row 2: OCR overview image
            ui.push_id("settings-images-overview-toggle", |ui| {
                if ui
                    .checkbox(
                        &mut draft.google.read_overview,
                        egui::RichText::new("แนบภาพรวมหน้าเมื่ออ่านต้นฉบับด้วย Google")
                            .size(13.5)
                            .color(TEXT_PRIMARY),
                    )
                    .changed()
                {
                    draft.workflow.read_overview = draft.google.read_overview;
                }
                ui.horizontal(|ui| {
                    ui.add_space(24.0);
                    ui.label(
                        egui::RichText::new(
                            "ส่งภาพรวมของหน้าควบคู่กับกรอบครอป เพื่อให้ Google อ่านข้อความแม่นยำขึ้น",
                        )
                        .size(12.0)
                        .color(TEXT_META),
                    );
                });
            });
        },
    );

    ui.add_space(12.0);

    // Collapsible Card 2: ขีดจำกัดภาพขั้นสูง
    collapsible_card(
        ui,
        "settings-card-images-advanced",
        "ขีดจำกัดภาพขั้นสูง",
        "จำกัดจำนวนกรอบ ขนาดคำขอ และทดสอบอ่านกรอบที่เลือก",
        &mut draft.images_advanced,
        |ui| {
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                field_label(ui, "กรอบต่อคำขออ่านภาพ", 180.0);
                ui.add_sized(
                    Vec2::new(96.0, 28.0),
                    egui::DragValue::new(&mut draft.google.crops_per_request)
                        .range(CROPS_MIN..=CROPS_MAX)
                        .suffix(" กรอบ"),
                );
            });

            ui.add_space(8.0);

            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                field_label(ui, "ขนาดคำขอสูงสุด (MiB)", 180.0);
                ui.add_sized(
                    Vec2::new(96.0, 28.0),
                    egui::DragValue::new(&mut draft.google.image_request_mib)
                        .range(PAYLOAD_MIB_MIN..=PAYLOAD_MIB_MAX)
                        .suffix(" MiB"),
                );
            });

            ui.add_space(12.0);

            ui.horizontal(|ui| {
                ui.push_id("settings-images-test-crop", |ui| {
                    let test_btn = compact_button("ทดสอบอ่านกรอบที่เลือก", 168.0);
                    if ui
                        .add_enabled(draft.has_selected_crop && !draft.google_busy, test_btn)
                        .on_hover_text(
                            "ส่งครอปต้นฉบับของกรอบที่เลือก · ใช้ภาพรวมเมื่อเปิดตัวเลือก",
                        )
                        .on_disabled_hover_text("เลือกกรอบต้นฉบับก่อนเปิดการตั้งค่า")
                        .clicked()
                    {
                        *action = Some(SettingsAction::TestReadSelectedCrop {
                            profile_id: active_id,
                        });
                    }
                });
            });
        },
    );
}

fn render_models_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    let rows = draft.model_rows.clone();
    for (idx, row) in rows.into_iter().enumerate() {
        if idx > 0 {
            ui.add_space(10.0);
        }
        let (pill_label, pill_fg, pill_bg) = model_health_badge(row.health);

        ui.push_id(("settings-model-card", row.kind), |ui| {
            egui::Frame::NONE
                .fill(BG_CARD)
                .stroke(Stroke::new(1.0, BORDER_CARD))
                .corner_radius(CornerRadius::same(8))
                .inner_margin(Margin::same(14))
                .show(ui, |ui| {
                    let w = ui.available_width().max(260.0);
                    ui.vertical(|ui| {
                        ui.set_width(w);

                        // Top row: icon + title + status badge pill on left, action buttons on right
                        ui.horizontal(|ui| {
                            ui.spacing_mut().item_spacing.x = 8.0;
                            ui.add(icons::sized_image(row.kind.icon(), 18.0).tint(PRIMARY_BLUE));
                            ui.label(
                                egui::RichText::new(row.kind.label())
                                    .strong()
                                    .size(14.5)
                                    .color(TEXT_PRIMARY),
                            );
                            status_pill(ui, pill_label, pill_fg, pill_bg);
                            if row.busy {
                                ui.spinner();
                            }

                            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                ui.spacing_mut().item_spacing.x = 6.0;

                                let prepare_label = row.kind.action_label(row.health);
                                ui.push_id(("prepare", row.kind), |ui| {
                                    let btn = if row.health == LocalModelHealth::Damaged {
                                        danger_button(prepare_label, 102.0)
                                    } else {
                                        compact_button(prepare_label, 102.0)
                                    };
                                    if ui.add_enabled(!row.busy, btn).clicked() {
                                        *action = Some(SettingsAction::PrepareModel(row.kind));
                                    }
                                });

                                if row.kind.accepts_file_import() {
                                    ui.push_id(("import", row.kind), |ui| {
                                        if ui
                                            .add_enabled(
                                                !row.busy,
                                                compact_button("ติดตั้งจากไฟล์…", 108.0),
                                            )
                                            .on_hover_text("ติดตั้งโมเดลจากไฟล์ .onnx ในเครื่อง")
                                            .clicked()
                                        {
                                            *action =
                                                Some(SettingsAction::ImportModelFile(row.kind));
                                        }
                                    });
                                }
                            });
                        });

                        ui.add_space(6.0);

                        // Subtitle: status_text (size/file count) + help tooltip icon
                        ui.horizontal(|ui| {
                            ui.spacing_mut().item_spacing.x = 6.0;
                            ui.label(
                                egui::RichText::new(&row.status_text)
                                    .size(12.5)
                                    .color(TEXT_SECONDARY),
                            );
                            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                help_button(
                                    ui,
                                    ("settings-model-help", row.kind),
                                    draft,
                                    row.kind.help_text(),
                                );
                            });
                        });
                    });
                });
        });
    }
}

fn render_gpu_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    let busy = draft.gpu_state.checking || draft.gpu_state.installing;
    let (badge_text, badge_fg, badge_bg) = if draft.gpu_state.installing {
        ("กำลังติดตั้ง…", PRIMARY_BLUE, PILL_BLUE_BG)
    } else if draft.gpu_state.checking {
        ("กำลังตรวจ…", PRIMARY_BLUE, PILL_BLUE_BG)
    } else if draft.gpu_state.available {
        ("พร้อมใช้งาน", EMERALD_READY, PILL_GREEN_BG)
    } else if draft.gpu_state.can_install {
        ("ยังไม่ติดตั้งชุด GPU", AMBER_WARN, PILL_AMBER_BG)
    } else {
        ("ใช้ CPU", TEXT_META, PILL_NEUTRAL_BG)
    };

    ui.push_id("settings-card-gpu", |ui| {
        egui::Frame::NONE
            .fill(BG_CARD)
            .stroke(Stroke::new(1.0, BORDER_CARD))
            .corner_radius(CornerRadius::same(8))
            .inner_margin(Margin::same(14))
            .show(ui, |ui| {
                let w = ui.available_width().max(260.0);
                ui.vertical(|ui| {
                    ui.set_width(w);

                    // Header with icon + title + status badge pill
                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing.x = 8.0;
                        ui.add(icons::sized_image(Icon::Gpu, 18.0).tint(PRIMARY_BLUE));
                        ui.label(
                            egui::RichText::new("เร่งความเร็วด้วย NVIDIA GPU")
                                .strong()
                                .size(14.5)
                                .color(TEXT_PRIMARY),
                        );
                        status_pill(ui, badge_text, badge_fg, badge_bg);
                        if busy {
                            ui.spinner();
                        }
                    });

                    ui.add_space(12.0);

                    // Toggle checkbox
                    ui.horizontal(|ui| {
                        ui.add_enabled(
                            draft.gpu_state.available && !busy,
                            egui::Checkbox::new(
                                &mut draft.gpu_enabled,
                                egui::RichText::new("ใช้ NVIDIA GPU เพื่อลบข้อความและเตรียมมาสก์")
                                    .size(13.5)
                                    .color(TEXT_PRIMARY),
                            ),
                        );
                    });

                    ui.add_space(10.0);

                    // Provider / status info panel
                    egui::Frame::NONE
                        .fill(BG_CONTENT)
                        .stroke(Stroke::new(1.0, BORDER_SUBTLE))
                        .corner_radius(CornerRadius::same(6))
                        .inner_margin(Margin::symmetric(12, 10))
                        .show(ui, |ui| {
                            let inner_w = ui.available_width().max(220.0);
                            ui.vertical(|ui| {
                                ui.set_width(inner_w);
                                ui.label(
                                    egui::RichText::new(&draft.gpu_state.status_text)
                                        .size(13.0)
                                        .color(TEXT_PRIMARY),
                                );
                                ui.add_space(4.0);
                                ui.label(
                                    egui::RichText::new(
                                        "ชุด GPU ดาวน์โหลดแยกโดยไม่ต้องลง CUDA Toolkit · แอปตรวจ VRAM ตามกรอบและสลับใช้ CPU เมื่อพื้นที่ไม่พอ",
                                    )
                                    .size(12.0)
                                    .color(TEXT_META),
                                );
                            });
                        });

                    ui.add_space(12.0);

                    // Action buttons + NVIDIA driver link
                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing.x = 8.0;
                        ui.push_id("settings-gpu-download", |ui| {
                            if ui
                                .add_enabled(
                                    draft.gpu_state.can_install && !busy,
                                    compact_button("ดาวน์โหลดชุด GPU", 136.0),
                                )
                                .clicked()
                            {
                                *action = Some(SettingsAction::DownloadGpuRuntime);
                            }
                        });

                        ui.push_id("settings-gpu-recheck", |ui| {
                            if ui
                                .add_enabled(
                                    draft.gpu_state.can_recheck && !busy,
                                    compact_button("ตรวจอีกครั้ง", 98.0),
                                )
                                .clicked()
                            {
                                *action = Some(SettingsAction::RecheckGpu);
                            }
                        });

                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            ui.push_id("settings-gpu-driver-link", |ui| {
                                if ui
                                    .add(link_button("ไดรเวอร์ NVIDIA"))
                                    .on_hover_text("เปิดหน้าดาวน์โหลดไดรเวอร์ NVIDIA")
                                    .clicked()
                                {
                                    *action = Some(SettingsAction::OpenUrl(NVIDIA_DRIVER_URL));
                                }
                            });
                        });
                    });
                });
            });
    });
}

fn render_recovery_tab(
    ui: &mut egui::Ui,
    draft: &mut SettingsDraft,
    action: &mut Option<SettingsAction>,
) {
    // Card 1: สำเนาสำรองอัตโนมัติ
    settings_card(
        ui,
        "settings-card-recovery-auto",
        "สำเนาสำรองอัตโนมัติ",
        Some("ใช้กู้คืนงานที่ยังไม่ได้บันทึกหากแอปปิดผิดปกติ"),
        |ui| {
            ui.checkbox(
                &mut draft.recovery.enabled,
                egui::RichText::new("เก็บสำเนากู้คืนอัตโนมัติ")
                    .size(13.5)
                    .color(TEXT_PRIMARY),
            );

            ui.add_space(10.0);

            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                field_label(ui, "ช่วงเวลาบันทึกซ้ำ (วินาที)", 190.0);
                let mut secs = draft.recovery.interval_seconds;
                let resp = ui.add_enabled(
                    draft.recovery.enabled,
                    egui::DragValue::new(&mut secs)
                        .range(RECOVERY_INTERVAL_MIN..=RECOVERY_INTERVAL_MAX)
                        .speed(5.0)
                        .suffix(" วิ"),
                );
                if resp.changed() {
                    draft.set_recovery_interval(secs);
                }
            });
        },
    );

    ui.add_space(12.0);

    // Card 2: ตำแหน่งจัดเก็บข้อมูล
    settings_card(
        ui,
        "settings-card-recovery-storage",
        "ตำแหน่งจัดเก็บข้อมูล",
        Some("โฟลเดอร์เก็บค่าตั้งค่า โมเดลในเครื่อง และสำเนากู้คืน"),
        |ui| {
            let path_str = draft.storage_path.display().to_string();
            let display_path = if path_str.is_empty() {
                "-"
            } else {
                path_str.as_str()
            };

            egui::Frame::NONE
                .fill(BG_INPUT)
                .stroke(Stroke::new(1.0, BORDER_INPUT))
                .corner_radius(CornerRadius::same(6))
                .inner_margin(Margin::symmetric(10, 8))
                .show(ui, |ui| {
                    ui.set_width((ui.available_width()).max(220.0));
                    ui.add(
                        egui::Label::new(
                            egui::RichText::new(display_path)
                                .size(12.5)
                                .color(TEXT_PRIMARY),
                        )
                        .selectable(true)
                        .truncate(),
                    )
                    .on_hover_text(display_path);
                });

            ui.add_space(10.0);

            ui.horizontal(|ui| {
                ui.push_id("settings-recovery-open-folder", |ui| {
                    if ui
                        .add_enabled(
                            !draft.storage_path.as_os_str().is_empty(),
                            compact_button("เปิดโฟลเดอร์ข้อมูล", 140.0),
                        )
                        .clicked()
                    {
                        *action =
                            Some(SettingsAction::OpenStorageFolder(draft.storage_path.clone()));
                    }
                });
            });
        },
    );
}

fn settings_card(
    ui: &mut egui::Ui,
    id_salt: &str,
    title: &str,
    subtitle: Option<&str>,
    add_contents: impl FnOnce(&mut egui::Ui),
) {
    ui.push_id(id_salt, |ui| {
        egui::Frame::NONE
            .fill(BG_CARD)
            .stroke(Stroke::new(1.0, BORDER_CARD))
            .corner_radius(CornerRadius::same(8))
            .inner_margin(Margin::same(14))
            .show(ui, |ui| {
                let w = ui.available_width().max(260.0);
                ui.vertical(|ui| {
                    ui.set_width(w);
                    ui.label(
                        egui::RichText::new(title)
                            .strong()
                            .size(14.5)
                            .color(TEXT_PRIMARY),
                    );
                    if let Some(sub) = subtitle {
                        ui.add_space(2.0);
                        ui.label(egui::RichText::new(sub).size(12.0).color(TEXT_META));
                    }
                    ui.add_space(10.0);
                    add_contents(ui);
                });
            });
    });
}

fn collapsible_card(
    ui: &mut egui::Ui,
    id_salt: &str,
    title: &str,
    subtitle: &str,
    expanded: &mut bool,
    add_contents: impl FnOnce(&mut egui::Ui),
) {
    ui.push_id(id_salt, |ui| {
        egui::Frame::NONE
            .fill(BG_CARD)
            .stroke(Stroke::new(1.0, BORDER_CARD))
            .corner_radius(CornerRadius::same(8))
            .inner_margin(Margin::same(14))
            .show(ui, |ui| {
                let avail_w = ui.available_width().max(260.0);
                ui.vertical(|ui| {
                    ui.set_width(avail_w);

                    ui.horizontal(|ui| {
                        ui.set_width(avail_w);
                        ui.vertical(|ui| {
                            ui.spacing_mut().item_spacing.y = 2.0;
                            ui.label(
                                egui::RichText::new(title)
                                    .strong()
                                    .size(14.0)
                                    .color(TEXT_PRIMARY),
                            );
                            ui.label(egui::RichText::new(subtitle).size(12.0).color(TEXT_META));
                        });
                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            let toggle_label = if *expanded { "ซ่อน" } else { "แสดง" };
                            ui.push_id("toggle", |ui| {
                                if ui.add(compact_button(toggle_label, 62.0)).clicked() {
                                    *expanded = !*expanded;
                                }
                            });
                        });
                    });

                    if *expanded {
                        ui.add_space(10.0);
                        card_inner_divider(ui);
                        ui.add_space(10.0);
                        add_contents(ui);
                    }
                });
            });
    });
}

fn card_inner_divider(ui: &mut egui::Ui) {
    let w = ui.available_width().max(100.0);
    let (rect, _) = ui.allocate_exact_size(Vec2::new(w, 1.0), Sense::hover());
    ui.painter().rect_filled(rect, 0.0, BORDER_SUBTLE);
}

fn field_label(ui: &mut egui::Ui, text: &str, width: f32) {
    ui.allocate_ui_with_layout(
        Vec2::new(width, 28.0),
        egui::Layout::left_to_right(egui::Align::Center),
        |ui| {
            ui.label(egui::RichText::new(text).size(13.0).color(TEXT_SECONDARY));
        },
    );
}

fn status_pill(ui: &mut egui::Ui, text: &str, fg: Color32, bg: Color32) {
    egui::Frame::NONE
        .fill(bg)
        .stroke(Stroke::new(1.0, fg.gamma_multiply(0.35)))
        .corner_radius(CornerRadius::same(10))
        .inner_margin(Margin::symmetric(8, 2))
        .show(ui, |ui| {
            ui.label(egui::RichText::new(text).size(11.5).strong().color(fg));
        });
}

fn inline_feedback_pill(
    ui: &mut egui::Ui,
    text: &str,
    fg: Color32,
    bg: Color32,
    max_width: f32,
) -> egui::Response {
    egui::Frame::NONE
        .fill(bg)
        .stroke(Stroke::new(1.0, fg.gamma_multiply(0.35)))
        .corner_radius(CornerRadius::same(10))
        .inner_margin(Margin::symmetric(10, 4))
        .show(ui, |ui| {
            ui.set_max_width(max_width);
            ui.add(
                egui::Label::new(egui::RichText::new(text).size(12.0).color(fg)).truncate(),
            )
            .on_hover_text(text)
        })
        .inner
}

fn model_health_badge(health: LocalModelHealth) -> (&'static str, Color32, Color32) {
    match health {
        LocalModelHealth::Ready => ("พร้อม", EMERALD_READY, PILL_GREEN_BG),
        LocalModelHealth::Missing => ("ยังไม่ติดตั้ง", AMBER_WARN, PILL_AMBER_BG),
        LocalModelHealth::Partial => ("ติดตั้งบางส่วน", AMBER_WARN, PILL_AMBER_BG),
        LocalModelHealth::Damaged => ("เสียหาย", CORAL_ERROR, PILL_RED_BG),
        LocalModelHealth::Unknown => ("กำลังตรวจ", TEXT_META, PILL_NEUTRAL_BG),
    }
}

fn icon_ghost_button(
    ui: &mut egui::Ui,
    icon: Icon,
    glyph_size: f32,
    box_size: f32,
    tint: Color32,
) -> egui::Response {
    let img = icons::sized_image(icon, glyph_size).tint(tint);
    let btn = egui::Button::image(img)
        .fill(Color32::TRANSPARENT)
        .stroke(Stroke::NONE)
        .corner_radius(CornerRadius::same(6))
        .min_size(Vec2::splat(box_size));
    ui.add(btn)
}

fn icon_surface_button(
    icon: Icon,
    glyph_size: f32,
    box_size: f32,
    tint: Color32,
) -> egui::Button<'static> {
    let img = icons::sized_image(icon, glyph_size).tint(tint);
    egui::Button::image(img)
        .fill(BG_INSPECTOR)
        .stroke(Stroke::new(1.0, BORDER_SUBTLE))
        .corner_radius(CornerRadius::same(6))
        .min_size(Vec2::splat(box_size))
}

fn compact_button(text: &str, min_width: f32) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.0).color(TEXT_PRIMARY))
        .fill(BG_INSPECTOR)
        .stroke(Stroke::new(1.0, BORDER_SUBTLE))
        .corner_radius(CornerRadius::same(6))
        .min_size(Vec2::new(min_width, 30.0))
}

fn secondary_button(text: &str, min_width: f32) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.5).color(TEXT_PRIMARY))
        .fill(BG_INSPECTOR)
        .stroke(Stroke::new(1.0, BORDER_SUBTLE))
        .corner_radius(CornerRadius::same(6))
        .min_size(Vec2::new(min_width, 32.0))
}

fn primary_button(text: &str, min_width: f32) -> egui::Button<'_> {
    egui::Button::new(
        egui::RichText::new(text)
            .size(13.5)
            .strong()
            .color(Color32::WHITE),
    )
    .fill(PRIMARY_BLUE)
    .stroke(Stroke::NONE)
    .corner_radius(CornerRadius::same(6))
    .min_size(Vec2::new(min_width, 32.0))
}

fn danger_button(text: &str, min_width: f32) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.0).color(Color32::WHITE))
        .fill(BG_DANGER)
        .stroke(Stroke::NONE)
        .corner_radius(CornerRadius::same(6))
        .min_size(Vec2::new(min_width, 30.0))
}

fn link_button(text: &str) -> egui::Button<'_> {
    egui::Button::new(egui::RichText::new(text).size(13.0).color(PRIMARY_BLUE))
        .fill(Color32::TRANSPARENT)
        .stroke(Stroke::NONE)
        .min_size(Vec2::new(0.0, 28.0))
}

fn help_button(
    ui: &mut egui::Ui,
    id_salt: impl std::hash::Hash + std::fmt::Debug,
    draft: &mut SettingsDraft,
    help_text: &str,
) {
    ui.push_id(id_salt, |ui| {
        let resp = icon_ghost_button(ui, Icon::Help, 14.0, 26.0, TEXT_META);
        if resp.on_hover_text(help_text).clicked() {
            if draft.active_help.as_deref() == Some(help_text) {
                draft.active_help = None;
            } else {
                draft.active_help = Some(help_text.to_owned());
            }
        }
    });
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
        let raw_input = egui::RawInput {
            screen_rect: Some(Rect::from_min_size(egui::Pos2::ZERO, Vec2::new(1440.0, 900.0))),
            ..Default::default()
        };
        let mut draft = SettingsDraft::open_with(
            SettingsSnapshot::default(),
            SettingsTab::GoogleAi,
            PathBuf::from("C:/Moxzk/Data"),
        );
        for tab in SettingsTab::ALL {
            draft.active_tab = tab;
            // Run two frames so egui layout settles
            let mut output = ctx.run_ui(raw_input.clone(), |ui| {
                let _ = show_settings_modal(ui.ctx(), &mut draft);
            });
            output.textures_delta.clear();
            let mut output = ctx.run_ui(raw_input.clone(), |ui| {
                let _ = show_settings_modal(ui.ctx(), &mut draft);
            });
            assert!(!output.shapes.is_empty(), "tab {:?} rendered empty", tab);
            // Verify modal shapes stay within the 880x540 modal bounds (ignoring the fullscreen backdrop)
            let modal_max_w = output
                .shapes
                .iter()
                .map(|s| s.shape.visual_bounding_rect().width())
                .filter(|&w| w < 1400.0)
                .fold(0.0_f32, f32::max);
            assert!(
                modal_max_w <= SETTINGS_WIDTH + 4.0,
                "tab {:?} modal width {} exceeded {}",
                tab,
                modal_max_w,
                SETTINGS_WIDTH
            );
            output.textures_delta.clear();
        }
        // Also verify collapsible advanced cards expanded
        draft.active_tab = SettingsTab::GoogleAi;
        draft.google_advanced = true;
        let mut output = ctx.run_ui(raw_input.clone(), |ui| {
            let _ = show_settings_modal(ui.ctx(), &mut draft);
        });
        assert!(!output.shapes.is_empty());
        output.textures_delta.clear();

        draft.active_tab = SettingsTab::Images;
        draft.images_advanced = true;
        let mut output = ctx.run_ui(raw_input, |ui| {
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
            let (badge, _, _) = model_health_badge(health);
            assert!(!badge.is_empty());
        }
    }
}
