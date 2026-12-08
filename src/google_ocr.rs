use super::{
    Artwork, Editor, OcrReading, OcrStage, SourceRegion, background,
    document::{PixelRect, Result},
    google::{self, CropFrame, CropRequest, Google},
    google_preferences::{self as prefs, Preferences},
    ocr::{Draft, Outcome},
};
use eframe::egui;
use image::{
    ExtendedColorType, ImageEncoder, RgbaImage,
    codecs::png::{CompressionType, FilterType, PngEncoder},
    imageops::{self, FilterType as ResizeFilter},
};
use std::{
    io::{self, Write},
    ops::Range,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    time::Duration,
};
use uuid::Uuid;

pub(super) struct CropInput {
    page: Uuid,
    region: SourceRegion,
    artwork: Arc<Artwork>,
}

impl CropInput {
    pub(super) async fn read(
        &self,
        prefs: &Preferences,
        client: &Google,
        cancel: &AtomicBool,
    ) -> Result<Draft> {
        let mut group = read_group(
            &self.artwork,
            std::slice::from_ref(&self.region),
            prefs,
            client,
            cancel,
        )
        .await?;
        group
            .items
            .pop()
            .ok_or(google::CANCELLED)?
            .1
            .map_err(Into::into)
    }
}

struct PreparedCrop {
    id: Uuid,
    png: Vec<u8>,
    preview: RgbaImage,
}

#[derive(Default)]
pub(super) struct GroupRead {
    pub items: Vec<(Uuid, std::result::Result<Draft, String>)>,
    pub pause: bool,
}

pub(super) async fn read_group(
    artwork: &Artwork,
    regions: &[SourceRegion],
    prefs: &Preferences,
    client: &Google,
    cancel: &AtomicBool,
) -> Result<GroupRead> {
    let mut result = GroupRead::default();
    if cancel.load(Ordering::Relaxed) {
        return Ok(result);
    }
    if !(1..=8).contains(&regions.len()) {
        return Err("จำนวนภาพครอป Google ต้องอยู่ระหว่าง 1 ถึง 8".into());
    }
    let original = &artwork.pixels;
    let budget = google::image_budget(prefs.image_request_mib)? - 65_536;
    let overview = if prefs.read_overview {
        let image = resize_to_fit(original, 1600, 1600);
        Some(encode_png(&image, budget - 128, cancel)?)
    } else {
        None
    };
    let available = budget.saturating_sub(overview.as_deref().map_or(0, google::image_part_bytes));
    let mut prepared = Vec::new();
    for region in regions {
        if cancel.load(Ordering::Relaxed) {
            return Ok(result);
        }
        match prepare_crop(original, region, available, cancel) {
            Ok(crop) => prepared.push(crop),
            Err(error) => result.items.push((region.id, Err(error.to_string()))),
        }
    }

    let costs: Vec<_> = prepared
        .iter()
        .map(|crop| google::image_part_bytes(&crop.png))
        .collect();
    let (model, thinking) = prefs.reader();
    for range in split_groups(&costs, available) {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        let crops = &prepared[range];
        let request: Vec<_> = crops
            .iter()
            .map(|crop| CropFrame {
                id: crop.id,
                png: &crop.png,
            })
            .collect();
        let reply = client
            .read_crops(
                CropRequest {
                    crops: &request,
                    model,
                    thinking,
                    overview: overview.as_deref(),
                    maximum_mib: prefs.image_request_mib,
                    timeout: Duration::from_secs(prefs.timeout_seconds),
                },
                cancel,
            )
            .await;
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        match reply {
            Ok(mut readings) => {
                for crop in crops {
                    let reading = readings.remove(&crop.id).expect("validated crop IDs");
                    result.items.push((
                        crop.id,
                        Ok(Draft {
                            text: reading.text,
                            language: reading.language,
                            preview: crop.preview.clone(),
                        }),
                    ));
                }
            }
            Err(error) => {
                let message = error.to_string();
                result
                    .items
                    .extend(crops.iter().map(|crop| (crop.id, Err(message.clone()))));
                result.pause = true;
                break;
            }
        }
    }
    Ok(result)
}

fn prepare_crop(
    original: &RgbaImage,
    region: &SourceRegion,
    budget: usize,
    cancel: &AtomicBool,
) -> Result<PreparedCrop> {
    let bounds = crop_bounds(region.bounds(), original.width(), original.height())?;
    let crop =
        imageops::crop_imm(original, bounds.x, bounds.y, bounds.width, bounds.height).to_image();
    Ok(PreparedCrop {
        id: region.id,
        png: encode_png(&crop, budget.saturating_sub(128), cancel)?,
        preview: resize_to_fit(&crop, 320, 180),
    })
}

fn split_groups(costs: &[usize], budget: usize) -> Vec<Range<usize>> {
    if costs.is_empty() {
        return Vec::new();
    }
    let mut waiting: Vec<_> = std::iter::once(0..costs.len()).collect();
    let mut groups = Vec::new();
    while let Some(range) = waiting.pop() {
        if range.len() == 1 || costs[range.clone()].iter().sum::<usize>() <= budget {
            groups.push(range);
        } else {
            let middle = range.start + range.len() / 2;
            waiting.push(middle..range.end);
            waiting.push(range.start..middle);
        }
    }
    groups
}

fn crop_bounds(bounds: PixelRect, width: u32, height: u32) -> Result<PixelRect> {
    if !bounds.within(width, height) {
        return Err("กรอบสำหรับภาพ AI ต้องอยู่ภายในหน้าต้นฉบับ".into());
    }
    let x = bounds.x.saturating_sub(8);
    let y = bounds.y.saturating_sub(8);
    Ok(PixelRect {
        x,
        y,
        width: (bounds.x + bounds.width).saturating_add(8).min(width) - x,
        height: (bounds.y + bounds.height).saturating_add(8).min(height) - y,
    })
}

fn resize_to_fit(image: &RgbaImage, width: u32, height: u32) -> RgbaImage {
    let scale = (f64::from(width) / f64::from(image.width()))
        .min(f64::from(height) / f64::from(image.height()))
        .min(1.0);
    if scale >= 1.0 {
        image.clone()
    } else {
        let w = (f64::from(image.width()) * scale).max(1.0) as u32;
        let h = (f64::from(image.height()) * scale).max(1.0) as u32;
        imageops::resize(image, w, h, ResizeFilter::Triangle)
    }
}

struct PngBuffer<'a> {
    bytes: Vec<u8>,
    limit: usize,
    cancel: &'a AtomicBool,
}

impl Write for PngBuffer<'_> {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        if self.cancel.load(Ordering::Relaxed) {
            return Err(io::Error::other(google::CANCELLED));
        }
        if bytes.len() > self.limit - self.bytes.len() {
            return Err(io::Error::other(google::IMAGE_TOO_LARGE));
        }
        self.bytes.extend_from_slice(bytes);
        Ok(bytes.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

fn encode_png(image: &RgbaImage, base64_limit: usize, cancel: &AtomicBool) -> Result<Vec<u8>> {
    let mut buffer = PngBuffer {
        bytes: Vec::new(),
        limit: base64_limit / 4 * 3,
        cancel,
    };
    PngEncoder::new_with_quality(&mut buffer, CompressionType::Default, FilterType::Adaptive)
        .write_image(
            image.as_raw(),
            image.width(),
            image.height(),
            ExtendedColorType::Rgba8,
        )?;
    Ok(buffer.bytes)
}

impl Editor {
    pub(super) fn google_crop_target(&self) -> Option<usize> {
        if let Some(id) = self.selected_region {
            return self.region_index(id);
        }
        self.single_selection()
            .and_then(|id| self.linked_region(id))
            .and_then(|region| self.region_index(region.id))
    }

    pub(super) fn capture_google_crop(&self, index: usize) -> Option<CropInput> {
        let page = self.page.as_ref()?;
        Some(CropInput {
            page: page.id,
            region: self.regions.get(index)?.clone(),
            artwork: Arc::clone(&page.artwork),
        })
    }

    pub(super) fn begin_google_read(&mut self, ctx: &egui::Context, index: usize) {
        if self.file_operation_running()
            || self.batch_running()
            || self.detection.is_some()
            || self.ocr.is_some()
        {
            return;
        }
        self.finish_drag();
        self.end_edit();
        let Some(input) = self.capture_google_crop(index) else {
            return;
        };
        match prefs::saved_reading() {
            Ok(Some((prefs, client))) => self.launch_google_read(ctx, input, prefs, client),
            Ok(None) => self.open_google_settings(),
            Err(error) => self.message(format!("เริ่มอ่านด้วย Google ไม่ได้ · {error}"), true),
        }
    }

    fn launch_google_read(
        &mut self,
        ctx: &egui::Context,
        input: CropInput,
        prefs: Preferences,
        client: Google,
    ) {
        let page = input.page;
        let region = input.region.clone();
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        let results = background(ctx, move || {
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()?;
            runtime
                .block_on(input.read(&prefs, &client, &token))
                .map(|draft| Some(Outcome::Draft(draft)))
        });
        self.ocr = Some(OcrReading {
            page,
            region,
            stage: OcrStage::Running { results, cancel },
            invalidated: false,
        });
        self.message("กำลังอ่านกรอบต้นฉบับด้วย Google…", false);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        ProjectPage,
        clean_patch::CleanPatch,
        google::tests::{mock_key, replay_client, server},
        ocr, project,
    };
    use base64::{Engine as _, engine::general_purpose::STANDARD};
    use image::{ImageFormat, Rgba};
    use serde_json::{Value, json};
    use std::{thread, time::Instant};

    fn decoded_part(part: &Value) -> RgbaImage {
        assert_eq!(part["type"], "image");
        assert_eq!(part["mime_type"], "image/png");
        let bytes = STANDARD.decode(part["data"].as_str().unwrap()).unwrap();
        image::load_from_memory_with_format(&bytes, ImageFormat::Png)
            .unwrap()
            .to_rgba8()
    }

    fn mock_reading(id: Uuid, status: &str, text: &str) -> String {
        let output = json!({"readings":[{"id":id, "text":text, "status":status, "language":"ja"}]});
        json!({"status":"completed","steps":[{"type":"model_output",
            "content":[{"type":"text","text":output.to_string()}]}]})
        .to_string()
    }

    #[test]
    fn google_read_reviews_original_crop_and_preserves_existing_lettering() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let temp = tempfile::tempdir()?;
        let path = temp.path().join("original.png");
        let original = RgbaImage::from_fn(120, 90, |x, y| Rgba([x as u8, y as u8, 44, 255]));
        original.save(&path)?;
        let mut page = ProjectPage::import(&path)?;
        let id = page.id;
        let patch_image = RgbaImage::from_pixel(26, 20, Rgba([255, 235, 250, 255]));
        let patch_png = encode_png(&patch_image, 65536, &AtomicBool::new(false))?;
        page.clean_patches.push(CleanPatch::stage(
            PixelRect {
                x: 3,
                y: 4,
                width: 26,
                height: 20,
            },
            &patch_png,
            &[255; 26 * 20],
        )?);
        let artwork = project::load_page(&page, None)?;
        assert_ne!(artwork.canvas.get_pixel(8, 8), original.get_pixel(8, 8));
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.add_region([3, 4, 26, 20]);
        editor.regions[0].source = "ต้นฉบับเดิม".into();
        editor.add_linked_lettering();
        editor.lettering[0].text = "คำแปลเดิม".into();
        let previous_lettering = editor.lettering.clone();
        let index = editor.google_crop_target().unwrap();
        let region = editor.regions[index].id;
        let crop = editor.capture_google_crop(index).unwrap();
        let expected = imageops::crop_imm(&original, 0, 0, 37, 32).to_image();
        let (base, handle) = server(vec![Box::new(move |headers, body| {
            mock_key(headers);
            let request: Value = serde_json::from_slice(body).unwrap();
            assert_eq!(request["model"], "gemini-3.1-flash-lite");
            assert_eq!(request["generation_config"]["thinking_level"], "minimal");
            assert_eq!(request["generation_config"]["max_output_tokens"], 8192);
            assert_eq!(request["store"], false);
            let input = request["input"].as_array().unwrap();
            assert_eq!(input.len(), 3);
            let region_manifest: Value =
                serde_json::from_str(input[0]["text"].as_str().unwrap()).unwrap();
            assert_eq!(region_manifest["regions"][0]["id"], region.to_string());
            assert_eq!(
                input[1]["text"],
                format!("Original crop for region id {region}")
            );
            assert_eq!(decoded_part(&input[2]), expected);
            assert!(!String::from_utf8_lossy(body).contains("fixture-key"));
            (200, mock_reading(region, "readable", "  原文\n台詞  "))
        })])?;
        let mut prefs = Preferences::default();
        prefs.reading_model = "gemini-3.1-flash-lite".into();
        prefs.reading_thinking = Some("minimal".into());
        assert!(!prefs.read_overview);
        editor.launch_google_read(&ctx, crop, prefs, replay_client(&base)?);
        let deadline = Instant::now() + Duration::from_secs(8);
        loop {
            editor.poll_ocr(&ctx);
            match editor.ocr.as_ref().map(|reading| &reading.stage) {
                Some(OcrStage::Review { .. }) => break,
                None => panic!("{}", editor.status),
                _ if Instant::now() < deadline => thread::sleep(Duration::from_millis(10)),
                _ => panic!("Google OCR did not finish"),
            }
        }
        handle.join().unwrap();
        assert_eq!(editor.regions[0].source, "ต้นฉบับเดิม");
        let mut result = editor.ocr.take().unwrap();
        let OcrStage::Review {
            text,
            language,
            preview,
            ..
        } = &mut result.stage
        else {
            unreachable!()
        };
        assert_eq!(text, "原文\n台詞");
        assert_eq!(language, "ja");
        assert_eq!(preview.resolution(), [37, 32]);
        *text = "原文と台詞".into();
        editor.apply_ocr(result);
        assert_eq!(editor.regions[0].source, "原文と台詞");
        assert_eq!(editor.lettering, previous_lettering);
        editor.undo();
        assert_eq!(editor.regions[0].source, "ต้นฉบับเดิม");
        editor.redo();
        editor.remember_edits();
        let output = temp.path().join("google-read.mzk");
        project::save_new(&output, &editor.pages, ocr::Reader::default(), None)?;
        let (pages, _) = project::open(&output)?;
        assert_eq!(pages[0].regions[0].source, "原文と台詞");
        assert_eq!(pages[0].lettering, previous_lettering);
        Ok(())
    }

    #[tokio::test]
    async fn overview_is_opt_in_and_empty_readings_keep_the_crop_available() -> Result<()> {
        let region = SourceRegion {
            id: Uuid::new_v4(),
            x: 1740,
            y: 90,
            width: 10,
            height: 10,
            source: String::new(),
            lettering_id: None,
            detection: None,
        };
        let id = region.id;
        let input = CropInput {
            page: Uuid::new_v4(),
            region,
            artwork: Arc::new(Artwork {
                name: "fixture".into(),
                pixels: RgbaImage::from_pixel(1750, 100, Rgba([23, 41, 71, 255])),
            }),
        };
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        prefs.read_overview = true;
        let (base, handle) = server(vec![Box::new(move |_, body| {
            let request: Value = serde_json::from_slice(body).unwrap();
            assert_eq!(request["model"], "gemini-3.8-flash");
            let parts = request["input"].as_array().unwrap();
            assert_eq!(parts.len(), 5);
            assert_eq!(decoded_part(&parts[2]).dimensions(), (18, 18));
            assert_eq!(parts[3]["text"], "Original page overview, context only.");
            let overview = decoded_part(&parts[4]);
            assert_eq!(overview.dimensions(), (1600, 91));
            assert_eq!(overview.get_pixel(5, 8).0, [23, 41, 71, 255]);
            (200, mock_reading(id, "empty", ""))
        })])?;
        let result = input
            .read(&prefs, &replay_client(&base)?, &AtomicBool::new(false))
            .await?;
        handle.join().unwrap();
        assert!(result.text.is_empty());
        assert_eq!(result.preview.dimensions(), (18, 18));
        Ok(())
    }

    #[tokio::test]
    async fn request_budget_splits_a_group_and_keeps_readings_before_later_failure() -> Result<()> {
        let mut seed = 0x71a8_b2c3u32;
        let image = RgbaImage::from_fn(470, 390, |_, _| {
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            Rgba(seed.to_le_bytes())
        });
        let artwork = Artwork {
            name: "noise".into(),
            pixels: image,
        };
        let first = Uuid::new_v4();
        let second = Uuid::new_v4();
        let regions = [first, second].map(|id| SourceRegion {
            id,
            x: 8,
            y: 8,
            width: 440,
            height: 360,
            source: String::new(),
            lettering_id: None,
            detection: None,
        });
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        prefs.image_request_mib = 1;
        let check = move |body: &[u8], id: Uuid| {
            assert!(body.len() <= 1024 * 1024);
            let request: Value = serde_json::from_slice(body).unwrap();
            let parts = request["input"].as_array().unwrap();
            assert_eq!(parts.len(), 3);
            let scope: Value = serde_json::from_str(parts[0]["text"].as_str().unwrap()).unwrap();
            assert_eq!(scope["regions"], json!([{"id":id}]));
        };
        let (base, handle) = server(vec![
            Box::new(move |_, body| {
                check(body, first);
                (200, mock_reading(first, "readable", "ร่างชุดแรก"))
            }),
            Box::new(move |_, body| {
                check(body, second);
                (200, mock_reading(first, "readable", "ID ผิด"))
            }),
        ])?;
        let result = read_group(
            &artwork,
            &regions,
            &prefs,
            &replay_client(&base)?,
            &AtomicBool::new(false),
        )
        .await?;
        handle.join().unwrap();
        assert!(result.pause);
        assert_eq!(result.items[0].0, first);
        assert!(matches!(&result.items[0].1, Ok(draft) if draft.text == "ร่างชุดแรก"));
        assert_eq!(result.items[1].0, second);
        assert!(result.items[1].1.is_err());
        Ok(())
    }

    #[test]
    fn image_encoding_stops_at_the_request_budget_and_honors_cancellation() {
        let image = RgbaImage::new(100, 80);
        let cancel = AtomicBool::new(false);
        assert!(
            encode_png(&image, 16, &cancel)
                .unwrap_err()
                .to_string()
                .contains(google::IMAGE_TOO_LARGE)
        );
        cancel.store(true, Ordering::Relaxed);
        assert!(
            encode_png(&image, 65536, &cancel)
                .unwrap_err()
                .to_string()
                .contains(google::CANCELLED)
        );
        assert!(
            crop_bounds(
                PixelRect {
                    x: u32::MAX,
                    y: 0,
                    width: 5,
                    height: 1
                },
                100,
                80
            )
            .is_err()
        );
    }
}
