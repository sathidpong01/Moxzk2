//! Neutral retained page processing, using the existing native model adapters.
pub mod clean;
pub mod detection;
pub mod masks;

use serde::{Deserialize, Serialize};

/// Newly detected block data; persistent IDs/unknown fields belong to the document.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TextBlock {
    pub xyxy: [i32; 4],
    pub bubble_xyxy: Option<[i32; 4]>,
    pub text_class: String,
    pub font_color: Option<[u8; 3]>,
    pub text: String,
    pub translation: String,
}
