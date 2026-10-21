//! Native project compatibility experiment used by the CLI and editor prototypes.
//! MessagePack values preserve neutral Qt/NumPy tags and unknown fields.
pub mod sniffer;
mod storage;
pub mod v3;

pub use sniffer::{ProjectFormatInfo, ProjectFormatVersion, detect_project_version};
pub use storage::{
    Inspection, PageSnapshot, Patch, Project, apply_patch, create_project_from_rasters,
};
pub use v3::{V3PackageWriter, V3Reader, export_to_v3};
