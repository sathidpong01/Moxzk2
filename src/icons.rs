//! Unified icon catalog and egui button helpers for Moxzk.
//!
//! Covers all 78 icons from Avalonia `EditorIcons.axaml` plus dedicated functional
//! icons (`Geometry`, `ToastHistory`), prioritizing Storytold Craft / PhotoCraft
//! Lucide SVGs where command semantics match (see `assets/ATTRIBUTION.md`).

use eframe::egui;

/// Every UI icon available in Moxzk.
#[allow(dead_code)]
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Icon {
    // Tools & navigation
    Select,
    Hand,
    Text,
    PaintBrush,
    ErasePaint,
    Eyedropper,
    ColorAdjust,
    Clean,
    Detect,
    Ocr,
    Translate,
    Fit,
    TextFit,

    // Project & file actions
    New,
    Open,
    Save,
    SaveAs,
    Export,
    Import,
    Recovery,

    // History & editing
    Undo,
    Redo,
    Delete,
    Search,
    CopyStyle,
    Geometry,

    // Typography & alignment
    AlignLeft,
    AlignCenter,
    AlignRight,
    Outline,
    Spacing,
    FontSize,
    TextColor,
    OutlineColor,

    // Zoom & steppers
    Plus,
    Minus,

    // Visibility & panels
    Eye,
    EyeOff,
    PagesPanel,
    InspectorPanel,
    Properties,
    Layers,
    Story,

    // Page & layer ordering
    InsertPage,
    MovePage,
    RemovePage,
    ArrowUp,
    ArrowDown,
    ArrowRight,
    ChevronsUp,
    ChevronsDown,
    ChevronDown,

    // Region & text history actions
    AddRegion,
    RemoveRegion,
    AddText,
    EditText,
    EditSource,
    Move,
    Resize,

    // Workflow & execution
    Run,
    Stop,
    Refresh,
    Retry,
    Report,

    // Chrome, menus & settings
    Settings,
    Help,
    More,
    Close,
    WindowMaximize,
    WindowRestore,

    // Toasts & diagnostics
    ToastHistory,
    ToastSuccess,
    ToastInfo,
    ToastStop,
    ToastWarning,
    ToastError,
    Warning,

    // Setup, credentials & models
    ApiKey,
    Gpu,
    InstallModel,
    InstallReader,
}

impl Icon {
    /// Complete list of all icon variants for verification and tooling.
    #[allow(dead_code)]
    pub const ALL: &'static [Icon] = &[
        Icon::Select,
        Icon::Hand,
        Icon::Text,
        Icon::PaintBrush,
        Icon::ErasePaint,
        Icon::Eyedropper,
        Icon::ColorAdjust,
        Icon::Clean,
        Icon::Detect,
        Icon::Ocr,
        Icon::Translate,
        Icon::Fit,
        Icon::TextFit,
        Icon::New,
        Icon::Open,
        Icon::Save,
        Icon::SaveAs,
        Icon::Export,
        Icon::Import,
        Icon::Recovery,
        Icon::Undo,
        Icon::Redo,
        Icon::Delete,
        Icon::Search,
        Icon::CopyStyle,
        Icon::Geometry,
        Icon::AlignLeft,
        Icon::AlignCenter,
        Icon::AlignRight,
        Icon::Outline,
        Icon::Spacing,
        Icon::FontSize,
        Icon::TextColor,
        Icon::OutlineColor,
        Icon::Plus,
        Icon::Minus,
        Icon::Eye,
        Icon::EyeOff,
        Icon::PagesPanel,
        Icon::InspectorPanel,
        Icon::Properties,
        Icon::Layers,
        Icon::Story,
        Icon::InsertPage,
        Icon::MovePage,
        Icon::RemovePage,
        Icon::ArrowUp,
        Icon::ArrowDown,
        Icon::ArrowRight,
        Icon::ChevronsUp,
        Icon::ChevronsDown,
        Icon::ChevronDown,
        Icon::AddRegion,
        Icon::RemoveRegion,
        Icon::AddText,
        Icon::EditText,
        Icon::EditSource,
        Icon::Move,
        Icon::Resize,
        Icon::Run,
        Icon::Stop,
        Icon::Refresh,
        Icon::Retry,
        Icon::Report,
        Icon::Settings,
        Icon::Help,
        Icon::More,
        Icon::Close,
        Icon::WindowMaximize,
        Icon::WindowRestore,
        Icon::ToastHistory,
        Icon::ToastSuccess,
        Icon::ToastInfo,
        Icon::ToastStop,
        Icon::ToastWarning,
        Icon::ToastError,
        Icon::Warning,
        Icon::ApiKey,
        Icon::Gpu,
        Icon::InstallModel,
        Icon::InstallReader,
    ];
}

/// Returns the static embedded SVG `egui::ImageSource` for the given [`Icon`].
pub fn image(icon: Icon) -> egui::ImageSource<'static> {
    match icon {
        Icon::Select => egui::include_image!("../assets/select.svg"),
        Icon::Hand => egui::include_image!("../assets/hand.svg"),
        Icon::Text => egui::include_image!("../assets/type.svg"),
        Icon::PaintBrush => egui::include_image!("../assets/paint-brush.svg"),
        Icon::ErasePaint => egui::include_image!("../assets/erase-paint.svg"),
        Icon::Eyedropper => egui::include_image!("../assets/pipette.svg"),
        Icon::ColorAdjust => egui::include_image!("../assets/color-adjust.svg"),
        Icon::Clean => egui::include_image!("../assets/clean.svg"),
        Icon::Detect => egui::include_image!("../assets/detect-region.svg"),
        Icon::Ocr => egui::include_image!("../assets/source-region.svg"),
        Icon::Translate => egui::include_image!("../assets/translate.svg"),
        Icon::Fit => egui::include_image!("../assets/fit.svg"),
        Icon::TextFit => egui::include_image!("../assets/text-fit.svg"),
        Icon::New => egui::include_image!("../assets/project-new.svg"),
        Icon::Open => egui::include_image!("../assets/project-open.svg"),
        Icon::Save => egui::include_image!("../assets/project-save.svg"),
        Icon::SaveAs => egui::include_image!("../assets/project-save-as.svg"),
        Icon::Export => egui::include_image!("../assets/project-export.svg"),
        Icon::Import => egui::include_image!("../assets/image-plus.svg"),
        Icon::Recovery => egui::include_image!("../assets/project-recovery.svg"),
        Icon::Undo => egui::include_image!("../assets/undo.svg"),
        Icon::Redo => egui::include_image!("../assets/redo-2.svg"),
        Icon::Delete => egui::include_image!("../assets/delete.svg"),
        Icon::Search => egui::include_image!("../assets/search.svg"),
        Icon::CopyStyle => egui::include_image!("../assets/copy-style.svg"),
        Icon::Geometry => egui::include_image!("../assets/geometry.svg"),
        Icon::AlignLeft => egui::include_image!("../assets/align-left.svg"),
        Icon::AlignCenter => egui::include_image!("../assets/align-center.svg"),
        Icon::AlignRight => egui::include_image!("../assets/align-right.svg"),
        Icon::Outline => egui::include_image!("../assets/outline.svg"),
        Icon::Spacing => egui::include_image!("../assets/spacing.svg"),
        Icon::FontSize => egui::include_image!("../assets/font-size.svg"),
        Icon::TextColor => egui::include_image!("../assets/text-color.svg"),
        Icon::OutlineColor => egui::include_image!("../assets/outline-color.svg"),
        Icon::Plus => egui::include_image!("../assets/plus.svg"),
        Icon::Minus => egui::include_image!("../assets/minus.svg"),
        Icon::Eye => egui::include_image!("../assets/eye.svg"),
        Icon::EyeOff => egui::include_image!("../assets/eye-off.svg"),
        Icon::PagesPanel => egui::include_image!("../assets/pages-panel.svg"),
        Icon::InspectorPanel => egui::include_image!("../assets/inspector-panel.svg"),
        Icon::Properties => egui::include_image!("../assets/inspector-properties.svg"),
        Icon::Layers => egui::include_image!("../assets/inspector-layers.svg"),
        Icon::Story => egui::include_image!("../assets/message-square.svg"),
        Icon::InsertPage => egui::include_image!("../assets/page-insert.svg"),
        Icon::MovePage => egui::include_image!("../assets/move-page.svg"),
        Icon::RemovePage => egui::include_image!("../assets/remove-page.svg"),
        Icon::ArrowUp => egui::include_image!("../assets/page-up.svg"),
        Icon::ArrowDown => egui::include_image!("../assets/page-down.svg"),
        Icon::ArrowRight => egui::include_image!("../assets/arrow-right.svg"),
        Icon::ChevronsUp => egui::include_image!("../assets/layer-front.svg"),
        Icon::ChevronsDown => egui::include_image!("../assets/layer-back.svg"),
        Icon::ChevronDown => egui::include_image!("../assets/chevron-down.svg"),
        Icon::AddRegion => egui::include_image!("../assets/add-region.svg"),
        Icon::RemoveRegion => egui::include_image!("../assets/remove-region.svg"),
        Icon::AddText => egui::include_image!("../assets/add-text.svg"),
        Icon::EditText => egui::include_image!("../assets/edit-text.svg"),
        Icon::EditSource => egui::include_image!("../assets/edit-source.svg"),
        Icon::Move => egui::include_image!("../assets/move.svg"),
        Icon::Resize => egui::include_image!("../assets/resize.svg"),
        Icon::Run => egui::include_image!("../assets/run.svg"),
        Icon::Stop => egui::include_image!("../assets/stop.svg"),
        Icon::Refresh => egui::include_image!("../assets/refresh.svg"),
        Icon::Retry => egui::include_image!("../assets/retry.svg"),
        Icon::Report => egui::include_image!("../assets/report.svg"),
        Icon::Settings => egui::include_image!("../assets/settings.svg"),
        Icon::Help => egui::include_image!("../assets/help.svg"),
        Icon::More => egui::include_image!("../assets/ellipsis.svg"),
        Icon::Close => egui::include_image!("../assets/x.svg"),
        Icon::WindowMaximize => egui::include_image!("../assets/window-maximize.svg"),
        Icon::WindowRestore => egui::include_image!("../assets/window-restore.svg"),
        Icon::ToastHistory => egui::include_image!("../assets/toast-history.svg"),
        Icon::ToastSuccess => egui::include_image!("../assets/toast-success.svg"),
        Icon::ToastInfo => egui::include_image!("../assets/toast-info.svg"),
        Icon::ToastStop => egui::include_image!("../assets/toast-stop.svg"),
        Icon::ToastWarning => egui::include_image!("../assets/toast-warning.svg"),
        Icon::ToastError => egui::include_image!("../assets/toast-error.svg"),
        Icon::Warning => egui::include_image!("../assets/warning.svg"),
        Icon::ApiKey => egui::include_image!("../assets/api-key.svg"),
        Icon::Gpu => egui::include_image!("../assets/gpu.svg"),
        Icon::InstallModel => egui::include_image!("../assets/install-model.svg"),
        Icon::InstallReader => egui::include_image!("../assets/install-reader.svg"),
    }
}

/// Returns an [`egui::Image`] sized to a crisp `size x size` square.
pub fn sized_image(icon: Icon, size: f32) -> egui::Image<'static> {
    egui::Image::new(image(icon)).fit_to_exact_size(egui::Vec2::splat(size))
}

/// Renders a uniform square icon button (typically `size = 32.0` with a 16px glyph)
/// with selected/enabled states, hover tooltip, and an accessible name.
pub fn button(
    ui: &mut egui::Ui,
    icon: Icon,
    size: f32,
    selected: bool,
    enabled: bool,
    tooltip: &str,
) -> egui::Response {
    let glyph_size = (size * 0.5).clamp(12.0, 24.0);
    let img = sized_image(icon, glyph_size);
    let btn = egui::Button::image(img)
        .selected(selected)
        .min_size(egui::Vec2::splat(size));
    ui.add_enabled(enabled, btn)
        .on_hover_text(tooltip)
        .on_disabled_hover_text(tooltip)
        .accessible_name(tooltip)
}

/// Renders an icon + text button with consistent 16px glyph sizing, hover tooltip,
/// and accessible name.
#[allow(dead_code)]
pub fn text_button(
    ui: &mut egui::Ui,
    icon: Icon,
    text: &str,
    selected: bool,
    enabled: bool,
    tooltip: &str,
) -> egui::Response {
    let img = sized_image(icon, 16.0);
    let btn = egui::Button::image_and_text(img, text).selected(selected);
    let response = ui.add_enabled(enabled, btn).accessible_name(tooltip);
    if tooltip.is_empty() || tooltip == text {
        response
    } else {
        response
            .on_hover_text(tooltip)
            .on_disabled_hover_text(tooltip)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashSet;

    #[test]
    fn all_icons_embed_valid_24x24_svgs() {
        let mut uris = HashSet::new();
        for &icon in Icon::ALL {
            let src = image(icon);
            match src {
                egui::ImageSource::Bytes { uri, bytes } => {
                    assert!(
                        uris.insert(uri.clone()),
                        "duplicate SVG URI for {icon:?}: {uri}"
                    );
                    let svg = std::str::from_utf8(bytes.as_ref())
                        .unwrap_or_else(|e| panic!("non-UTF-8 SVG for {icon:?}: {e}"));
                    assert!(svg.contains("<svg"), "{icon:?} missing <svg tag");
                    assert!(
                        svg.contains("viewBox=\"0 0 24 24\""),
                        "{icon:?} missing 24x24 viewBox"
                    );
                    assert!(svg.contains("</svg>"), "{icon:?} missing </svg> closing tag");
                }
                other => panic!("expected embedded bytes for {icon:?}, got {other:?}"),
            }
        }
        assert_eq!(Icon::ALL.len(), 81);
    }
}
