//! Moxzk Project v3 data models.
//! Serialized as JSON documents inside the v3 ZIP package.

use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

/// Top-level project manifest stored in `moxzk.json`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct ProjectManifest {
    pub format_version: String,
    #[serde(default = "default_generator")]
    pub generator: String,
    pub created_at: String,
    pub modified_at: String,
    #[serde(default)]
    pub project_title: String,
    pub page_order: Vec<String>,
    #[serde(default)]
    pub languages: ProjectLanguages,
    #[serde(default)]
    pub translation_context: TranslationContext,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

fn default_generator() -> String {
    "Moxzk Rust Native 3.0".to_string()
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize, Default)]
pub struct ProjectLanguages {
    #[serde(default = "default_source_lang")]
    pub default_source: String,
    #[serde(default = "default_target_lang")]
    pub default_target: String,
}

fn default_source_lang() -> String {
    "ja".to_string()
}

fn default_target_lang() -> String {
    "th".to_string()
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize, Default)]
pub struct TranslationContext {
    #[serde(default)]
    pub glossary: String,
    #[serde(default)]
    pub story_memory: String,
    #[serde(default)]
    pub auto_story_memory: bool,
    #[serde(default)]
    pub llm_model: String,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

/// Metadata and asset reference for a single page, stored in `pages/page_XXXX.json`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct PageRecord {
    pub page_id: String,
    pub ordinal: usize,
    pub original_file_name: String,
    pub dimensions: PageDimensions,
    pub source_image_blob: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub languages: Option<PageLanguages>,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
pub struct PageDimensions {
    pub width: u32,
    pub height: u32,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize, Default)]
pub struct PageLanguages {
    pub source: String,
    pub target: String,
}

/// Text layers and typography for a single page, stored in `pages/page_XXXX_text.json`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct PageTextLayer {
    #[serde(default = "default_version_3")]
    pub version: String,
    #[serde(default)]
    pub text_blocks: Vec<TextBlockV3>,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

fn default_version_3() -> String {
    "3.0".to_string()
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct TextBlockV3 {
    pub id: String,
    #[serde(default)]
    pub z_order: usize,
    pub bounds: [f64; 4],
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub bubble_bounds: Option<[f64; 4]>,
    #[serde(default)]
    pub source_text: String,
    #[serde(default)]
    pub translation: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub rendered_html: Option<String>,
    #[serde(default)]
    pub style: TextStyleV3,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub outlines: Vec<OutlineV3>,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct TextStyleV3 {
    #[serde(default = "default_font_family")]
    pub font_family: String,
    #[serde(default = "default_font_size")]
    pub font_size: f64,
    #[serde(default = "default_text_color")]
    pub text_color: String,
    #[serde(default)]
    pub bold: bool,
    #[serde(default)]
    pub italic: bool,
    #[serde(default)]
    pub underline: bool,
    #[serde(default)]
    pub alignment: i32,
    #[serde(default)]
    pub direction: i32,
    #[serde(default = "default_line_spacing")]
    pub line_spacing: f64,
    #[serde(default)]
    pub rotation: f64,
    #[serde(default = "default_emotion")]
    pub emotion: String,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

impl Default for TextStyleV3 {
    fn default() -> Self {
        Self {
            font_family: default_font_family(),
            font_size: default_font_size(),
            text_color: default_text_color(),
            bold: false,
            italic: false,
            underline: false,
            alignment: 0,
            direction: 0,
            line_spacing: default_line_spacing(),
            rotation: 0.0,
            emotion: default_emotion(),
            extra: BTreeMap::new(),
        }
    }
}

fn default_font_family() -> String {
    "Tahoma".to_string()
}

fn default_font_size() -> f64 {
    24.0
}

fn default_text_color() -> String {
    "#000000".to_string()
}

fn default_line_spacing() -> f64 {
    1.25
}

fn default_emotion() -> String {
    "normal".to_string()
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct OutlineV3 {
    #[serde(rename = "type")]
    pub outline_type: String,
    pub start: usize,
    pub end: usize,
    pub color: String,
    pub width: f64,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

/// Cleaning/inpainting patches for a single page, stored in `pages/page_XXXX_clean.json`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct PageCleanLayer {
    #[serde(default = "default_version_3")]
    pub version: String,
    #[serde(default)]
    pub patches: Vec<CleanPatchV3>,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct CleanPatchV3 {
    pub id: String,
    pub bounds: [f64; 4],
    pub png_blob_hash: String,
    #[serde(flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

/// Preserved column value for unknown SQLite tables.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, Default)]
pub struct PreservedSqliteValue {
    #[serde(rename = "t")]
    pub kind: String,
    #[serde(rename = "v", default, skip_serializing_if = "Option::is_none")]
    pub value: Option<String>,
}

/// Preserved unknown SQLite table definition and rows.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, Default)]
pub struct PreservedTable {
    pub name: String,
    pub sql: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub rows: Vec<Vec<PreservedSqliteValue>>,
}

/// Preserved legacy metadata stored in `meta/preserved_tags.json`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, Default)]
pub struct PreservedLegacyMetadata {
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub preserved_tables: Vec<PreservedTable>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub tables: BTreeMap<String, Vec<Vec<u8>>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub manifest_raw: Option<serde_json::Value>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub extra: BTreeMap<String, serde_json::Value>,
}
