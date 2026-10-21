//! Moxzk Project v3 container format module.
//! Implements layered layout, content-addressed assets, atomic writing, and version conversion.

pub mod convert;
pub mod reader;
pub mod schema;
pub mod writer;

pub use convert::{export_to_v3, value_to_json};
pub use reader::V3Reader;
pub use schema::{
    CleanPatchV3, OutlineV3, PageCleanLayer, PageDimensions, PageLanguages, PageRecord,
    PageTextLayer, PreservedLegacyMetadata, ProjectLanguages, ProjectManifest, TextBlockV3,
    TextStyleV3, TranslationContext,
};
pub use writer::V3PackageWriter;
