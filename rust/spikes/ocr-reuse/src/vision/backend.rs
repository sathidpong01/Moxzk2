#[cfg(not(feature = "opencv-backend"))]
use crate::error::RapidOcrError;
use crate::{config::VisionBackend, error::Result};

#[cfg_attr(feature = "opencv-backend", allow(dead_code))]
pub const OPENCV_BACKEND_DISABLED_MESSAGE: &str =
    "OpenCV backend requested but crate feature `opencv-backend` is not enabled";

#[cfg(test)]
pub fn default_backend() -> VisionBackend {
    VisionBackend::default()
}

pub fn resolve_backend_strict(backend: VisionBackend) -> Result<VisionBackend> {
    match backend {
        VisionBackend::PureRust => Ok(VisionBackend::PureRust),
        VisionBackend::OpenCv => {
            #[cfg(feature = "opencv-backend")]
            {
                Ok(VisionBackend::OpenCv)
            }
            #[cfg(not(feature = "opencv-backend"))]
            {
                Err(RapidOcrError::Config(
                    OPENCV_BACKEND_DISABLED_MESSAGE.to_string(),
                ))
            }
        }
    }
}

pub fn resolve_backend_or_pure_rust(backend: VisionBackend) -> VisionBackend {
    resolve_backend_strict(backend).unwrap_or(VisionBackend::PureRust)
}
