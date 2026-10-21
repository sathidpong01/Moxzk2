//! Ephemeral encoded visual input, kept outside saved options, plans' JSON and cache entries.
use crate::{TranslationError, providers::Provider};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use serde::{Serialize, Serializer, ser::SerializeMap};
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::fmt;

pub(crate) const MAX_IMAGE_HTTP_BYTES: usize = 20 * 1024 * 1024;
const MAX_IMAGE_BYTES: usize = 12 * 1024 * 1024;

/// Caller-encoded and pixel-validated RGB JPEG page with an optional PNG detail sheet.
/// Construction checks envelope markers and bounds; the native image seam validates pixels.
/// Images are input-only and intentionally have no serde implementation.
pub struct ImageContext {
    page: String,
    detail: Option<String>,
    layout: String,
    digest: String,
}
impl fmt::Debug for ImageContext {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("ImageContext([redacted])")
    }
}
impl ImageContext {
    /// Bound caller-encoded images and layout before any provider I/O; never drops detail.
    pub fn new(
        page_jpeg: Vec<u8>,
        detail_png: Option<Vec<u8>>,
        layout: String,
    ) -> Result<Self, TranslationError> {
        let total = page_jpeg
            .len()
            .saturating_add(detail_png.as_ref().map_or(0, Vec::len));
        if total > MAX_IMAGE_BYTES
            || page_jpeg.len() < 4
            || !page_jpeg.starts_with(&[0xff, 0xd8, 0xff])
            || !page_jpeg.ends_with(&[0xff, 0xd9])
            || detail_png.as_ref().is_some_and(|png| {
                png.len() < 45
                    || !png.starts_with(b"\x89PNG\r\n\x1a\n\x00\x00\x00\x0dIHDR")
                    || !png.ends_with(b"\x00\x00\x00\x00IEND\xaeB\x60\x82")
            })
            || layout.trim().is_empty()
            || layout.len() > 32768
            || layout
                .chars()
                .any(|c| c.is_control() && c != '\n' && c != '\t')
        {
            return Err(TranslationError::InvalidRequest);
        }
        let page = STANDARD.encode(page_jpeg);
        let detail = detail_png.map(|png| STANDARD.encode(png));
        let mut digest = Sha256::new();
        for data in [
            Some(page.as_str()),
            detail.as_deref(),
            Some(layout.as_str()),
        ] {
            match data {
                Some(data) => {
                    digest.update([1]);
                    digest.update((data.len() as u64).to_le_bytes());
                    digest.update(data.as_bytes());
                }
                None => digest.update([0]),
            }
        }
        Ok(Self {
            page,
            detail,
            layout,
            digest: format!("{:x}", digest.finalize()),
        })
    }
    pub(crate) fn layout(&self, config: Provider<'_>) -> String {
        let detail = if matches!(config, Provider::Ollama(_)) && self.detail.is_some() {
            "\nImage 1 is the full page; image 2 is a detail sheet of the same page, not another scene. Match detail crops to the supplied block geometry."
        } else {
            ""
        };
        format!(
            "\nPage image and block layout (visual reference only; source text and explicit rules remain authoritative):\n{}{detail}",
            self.layout
        )
    }
    pub(crate) fn digest(&self) -> &str {
        &self.digest
    }
    pub(crate) fn encoded_len(&self, config: Provider<'_>) -> usize {
        self.page.len()
            + if matches!(config, Provider::Ollama(_)) {
                self.detail.as_ref().map_or(0, String::len)
            } else {
                0
            }
    }
}

/// Serialize borrowed image strings directly; no base64 clone or JSON image value per chunk.
pub(crate) struct ImageBody<'a, 'p> {
    pub body: &'a Value,
    pub images: &'a ImageContext,
    pub provider: Provider<'p>,
}
#[derive(Serialize)]
struct InlineData<'a> {
    mime_type: &'static str,
    data: &'a str,
}
#[derive(Serialize)]
struct InlinePart<'a> {
    inline_data: InlineData<'a>,
}
#[derive(Serialize)]
struct GeminiContent<'a> {
    parts: (InlinePart<'a>, &'a Value),
}
#[derive(Serialize)]
struct CustomImage<'a> {
    r#type: &'static str,
    image_url: ImageUrl<'a>,
}
struct ImageUrl<'a>(&'a str);
struct DataUrl<'a>(&'a str);
impl Serialize for DataUrl<'_> {
    fn serialize<S: Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        serializer.collect_str(&format_args!("data:image/jpeg;base64,{}", self.0))
    }
}
impl Serialize for ImageUrl<'_> {
    fn serialize<S: Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        let mut map = serializer.serialize_map(Some(1))?;
        map.serialize_entry("url", &DataUrl(self.0))?;
        map.end()
    }
}
impl Serialize for ImageBody<'_, '_> {
    fn serialize<S: Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        let mut map = serializer.serialize_map(None)?;
        for (key, value) in self
            .body
            .as_object()
            .ok_or_else(|| serde::ser::Error::custom("invalid body"))?
        {
            match (self.provider, key.as_str()) {
                (Provider::Gemini(_), "contents") => map.serialize_entry(
                    key,
                    &[GeminiContent {
                        parts: (
                            InlinePart {
                                inline_data: InlineData {
                                    mime_type: "image/jpeg",
                                    data: &self.images.page,
                                },
                            },
                            &value[0]["parts"][0],
                        ),
                    }],
                )?,
                (_, "messages") => map.serialize_entry(
                    key,
                    &(
                        &value[0],
                        ImageUser {
                            user: &value[1],
                            images: self.images,
                            provider: self.provider,
                        },
                    ),
                )?,
                _ => map.serialize_entry(key, value)?,
            }
        }
        map.end()
    }
}
struct ImageUser<'a, 'p> {
    user: &'a Value,
    images: &'a ImageContext,
    provider: Provider<'p>,
}
impl Serialize for ImageUser<'_, '_> {
    fn serialize<S: Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        let mut map = serializer.serialize_map(None)?;
        for (key, value) in self
            .user
            .as_object()
            .ok_or_else(|| serde::ser::Error::custom("invalid user"))?
        {
            if matches!(self.provider, Provider::Custom(_)) && key == "content" {
                map.serialize_entry(
                    key,
                    &(
                        &value[0],
                        CustomImage {
                            r#type: "image_url",
                            image_url: ImageUrl(&self.images.page),
                        },
                    ),
                )?;
            } else {
                map.serialize_entry(key, value)?;
            }
        }
        if matches!(self.provider, Provider::Ollama(_)) {
            let mut images = vec![self.images.page.as_str()];
            if let Some(detail) = &self.images.detail {
                images.push(detail);
            }
            map.serialize_entry("images", &images)?;
        }
        map.end()
    }
}
