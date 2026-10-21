use anyhow::{Context, Result, ensure};
use image::RgbaImage;
use moxzk_qt_text_spike::{export, page::*};
use serde_json::{Value, json};
use std::{env, fs, path::Path};

struct NativeSession;

impl Drop for NativeSession {
    fn drop(&mut self) {
        // SAFETY: the session is created and dropped on the sole calling thread.
        // All render calls have completed; no Qt object escapes the C ABI.
        unsafe { moxzk_qt_shutdown() };
    }
}

fn render(request: &Value) -> Result<(RgbaImage, Value)> {
    let input = serde_json::to_vec(request)?;
    let mut pixels = vec![0_u8; 800 * 400 * 4];
    let mut metadata = vec![0_u8; 100_000];
    let mut length = 0;
    // SAFETY: nonoverlapping live buffers, exact capacities, synchronous main-thread call.
    // The checked C bridge writes no more than those capacities and keeps no pointers.
    let status = unsafe {
        moxzk_qt_render(
            input.as_ptr(),
            input.len(),
            pixels.as_mut_ptr(),
            pixels.len(),
            metadata.as_mut_ptr(),
            metadata.len(),
            &mut length,
        )
    };
    ensure!(length <= metadata.len(), "invalid native metadata length");
    metadata.truncate(length);
    ensure!(
        status == 0,
        "native Qt error {status}: {}",
        String::from_utf8_lossy(&metadata)
    );
    let result = serde_json::from_slice(&metadata)?;
    let image = RgbaImage::from_raw(800, 400, pixels).context("invalid native pixel buffer")?;
    ensure!(
        image.pixels().any(|pixel| pixel.0 != [255; 4]),
        "empty native raster"
    );
    Ok((image, result))
}

fn run(output: &Path, family: &str) -> Result<()> {
    ensure!(!output.exists(), "output directory already exists");
    fs::create_dir_all(output.parent().context("output needs parent")?)?;
    fs::create_dir(output)?;
    let mut results = Vec::new();
    for (case, text) in [
        (
            "thai",
            "กิ กี กุ กู้ น้ำ เกื้อ เดี๋ยว ข้อความภาษาไทยที่ไม่มีช่องว่างระหว่างคำ",
        ),
        (
            "mixed-rich",
            "ภาษาไทย English 👩‍👩‍👧‍👦 😀\n日本語（縦書き） 한국어",
        ),
        ("rotation", "หมุนข้อความ English น้ำ 45°"),
        ("vertical-candidate", "日本語（縦書き）ABC。"),
    ] {
        let (image, result) = render(&json!({"case": case, "text": text, "family": family}))?;
        image.save(output.join(format!("{case}.png")))?;
        results.push(result);
    }
    fs::write(
        output.join("result.json"),
        serde_json::to_vec_pretty(&results)?,
    )?;
    println!("Rendered four native Qt fixtures");
    Ok(())
}

fn main() -> Result<()> {
    let _session = NativeSession;
    let args: Vec<_> = env::args().collect();
    if args
        .get(1)
        .is_some_and(|arg| arg == "--prepare-translation")
    {
        ensure!(
            args.len() == 4,
            "usage: --prepare-translation REQUEST_JSON NEW_RESULT_JSON"
        );
        ensure!(!Path::new(&args[3]).exists(), "output already exists");
        ensure!(
            fs::metadata(&args[2])?.len() <= 8 * 1024 * 1024,
            "translation input exceeds 8 MiB"
        );
        let request: Value = serde_json::from_slice(&fs::read(&args[2])?)?;
        let text = request["translation"]
            .as_str()
            .context("missing translation")?;
        let language = request["language"].as_str().context("missing language")?;
        let tokens = if language.to_lowercase().starts_with("th") {
            Some(moxzk_qt_text_spike::thai::paragraphs(text)?)
        } else {
            None
        };
        let result = moxzk_qt_text_spike::translation::prepare(
            &request["item"],
            text,
            language,
            tokens.as_deref(),
        )?;
        return fs::write(&args[3], serde_json::to_vec_pretty(&result)?).map_err(Into::into);
    }
    if args.get(1).is_some_and(|arg| arg == "--import") {
        ensure!(
            args.len() >= 6,
            "usage: --import NEW_PROJECT SOURCE_LANGUAGE TARGET_LANGUAGE INPUT_IMAGE..."
        );
        let sources: Vec<_> = args[5..].iter().map(std::path::PathBuf::from).collect();
        return moxzk_storage_spike::create_project_from_rasters(
            Path::new(&args[2]),
            &sources,
            &args[3],
            &args[4],
            |bytes| {
                let image = decode_background(bytes)?;
                Ok(image.dimensions())
            },
        );
    }
    if args.get(1).is_some_and(|arg| arg == "--format") {
        ensure!(
            args.len() == 4,
            "usage: --format REQUEST_JSON NEW_RESULT_JSON"
        );
        ensure!(!Path::new(&args[3]).exists(), "output already exists");
        ensure!(
            fs::metadata(&args[2])?.len() <= 8 * 1024 * 1024,
            "format request exceeds 8 MiB"
        );
        let request = serde_json::from_slice(&fs::read(&args[2])?)?;
        let result = moxzk_qt_text_spike::format::apply_format_json(&request)?;
        return fs::write(&args[3], serde_json::to_vec_pretty(&result)?).map_err(Into::into);
    }
    if args.get(1).is_some_and(|arg| arg == "--export-image") {
        ensure!(
            args.len() == 5,
            "usage: --export-image READ_ONLY_MXPR ZERO_BASED_PAGE NEW_IMAGE"
        );
        let project = moxzk_storage_spike::Project::open(Path::new(&args[2]))?;
        return export::image(&project, args[3].parse()?, Path::new(&args[4]));
    }
    if args.get(1).is_some_and(|arg| arg == "--export-zip") {
        ensure!(
            args.len() >= 5,
            "usage: --export-zip READ_ONLY_MXPR NEW_ZIP ZERO_BASED_PAGE..."
        );
        let project = moxzk_storage_spike::Project::open(Path::new(&args[2]))?;
        let selection = args[4..]
            .iter()
            .map(|value| value.parse())
            .collect::<std::result::Result<Vec<usize>, _>>()?;
        return export::archive(&project, &selection, Path::new(&args[3]));
    }
    if args
        .get(1)
        .is_some_and(|arg| arg == "--project-text" || arg == "--project-page")
    {
        let full_page = args[1] == "--project-page";
        ensure!(
            args.len() == 5,
            "usage: --project-text READ_ONLY_MXPR ZERO_BASED_PAGE NEW_OUTPUT_DIRECTORY"
        );
        let output = Path::new(&args[4]);
        ensure!(!output.exists(), "output directory already exists");
        let project = moxzk_storage_spike::Project::open(Path::new(&args[2]))?;
        let page = project.page(args[3].parse()?)?;
        let ProjectRaster {
            image,
            metadata,
            background,
            state,
        } = render_project_page(&project, &page, full_page)?;
        fs::create_dir_all(output)?;
        image.save(output.join("page.png"))?;
        background.save(output.join("background.png"))?;
        fs::write(
            output.join("state.json"),
            serde_json::to_vec_pretty(&state)?,
        )?;
        fs::write(
            output.join("result.json"),
            serde_json::to_vec_pretty(&metadata)?,
        )?;
        return Ok(());
    }
    if args.get(1).is_some_and(|arg| arg == "--page") {
        ensure!(
            args.len() == 5,
            "usage: --page STATE_JSON BACKGROUND_PNG NEW_OUTPUT_DIRECTORY"
        );
        let output = Path::new(&args[4]);
        ensure!(!output.exists(), "output directory already exists");
        let state = fs::read(&args[2])?;
        ensure!(
            state.len() <= 8 * 1024 * 1024,
            "page state exceeds 8 MiB limit"
        );
        ensure!(
            fs::metadata(&args[3])?.len() <= 256 * 1024 * 1024,
            "background exceeds 256 MiB"
        );
        let background = decode_background(&fs::read(&args[3])?)?;
        let (image, metadata) = compose(&serde_json::from_slice(&state)?, &background)?;
        fs::create_dir_all(output)?;
        image.save(output.join("page.png"))?;
        fs::write(
            output.join("result.json"),
            serde_json::to_vec_pretty(&metadata)?,
        )?;
        return Ok(());
    }
    ensure!(
        args.len() == 3,
        "usage: moxzk-qt-text-spike NEW_OUTPUT_DIRECTORY FONT_FAMILY"
    );
    run(Path::new(&args[1]), &args[2])
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn neutral_text_tags_preserve_color_and_outline_range() -> Result<()> {
        let color = rmpv::Value::Map(vec![
            ("type".into(), "qcolor".into()),
            ("data".into(), "#ff112233".into()),
        ]);
        ensure!(
            neutral_text_json(&color)? == json!("#ff112233"),
            "saved ARGB color changed"
        );
        let outline = rmpv::Value::Map(vec![
            ("type".into(), "selection_outline_info".into()),
            (
                "data".into(),
                rmpv::Value::Map(vec![
                    ("start".into(), 3.into()),
                    ("end".into(), 8.into()),
                    ("color".into(), color),
                ]),
            ),
        ]);
        ensure!(
            neutral_text_json(&outline)? == json!({"start":3,"end":8,"color":"#ff112233"}),
            "outline changed"
        );
        ensure!(
            neutral_text_json(&rmpv::Value::Binary(vec![1])).is_err(),
            "binary accepted as text state"
        );
        Ok(())
    }

    #[test]
    fn native_boundary_reports_invalid_font_and_empty_text() -> Result<()> {
        let _session = NativeSession;
        // One thread initializes and uses QGuiApplication for the entire test.
        let absent = render(&json!({"family": "Moxzk missing font 91827", "text": "Thai"}));
        ensure!(absent.is_err(), "missing requested font was accepted");
        let empty = render(&json!({"family": "Tahoma", "text": ""}));
        ensure!(empty.is_err(), "empty text was accepted");
        let background = RgbaImage::from_pixel(80, 40, image::Rgba([255; 4]));
        let (page, _) = compose(&json!({"text_items_state": []}), &background)?;
        ensure!(page == background, "empty page changed artwork");
        let vertical = compose(
            &json!({"text_items_state": [{"vertical": true,"text":"木啊","font_family":"Tahoma","font_size":12,"width":60,"height":35}]}),
            &background,
        )?;
        ensure!(
            vertical.1["items"][0]["bounds"] == json!([0, 0, 60, 35]),
            "vertical document dimensions changed"
        );
        ensure!(vertical.0 != background, "vertical glyphs were not drawn");
        let outline = compose(
            &json!({"text_items_state": [{"text":"a", "selection_outlines":
            [{"start":0,"end":100,"width":1}]}]}),
            &background,
        );
        ensure!(outline.is_err(), "invalid outline range was accepted");
        let patch = RgbaImage::from_pixel(5, 5, image::Rgba([12, 34, 56, 255]));
        let request = json!({"text_items_state": [], "patches": [{"position":[-2,3], "width":5,"height":5,"offset":background.as_raw().len()}],
            "brush_strokes": [{"kind":"mask","path":"M 0 20 L 70 20","pen":"#ff000000","width":5},
                {"kind":"repair","path":"M 0 15 L 70 15","pen":"#ffff0000","width":5}]});
        let (page, _) = compose_assets(&request, &background, patch.as_raw())?;
        ensure!(
            page.get_pixel(0, 4).0 == [12, 34, 56, 255] && page.get_pixel(4, 4).0 == [255; 4],
            "patch clipping changed"
        );
        ensure!(
            page.get_pixel(20, 15).0 == [255, 0, 0, 255] && page.get_pixel(20, 22).0 == [255; 4],
            "repair/mask policy changed"
        );
        let invalid = compose(
            &json!({"text_items_state":[],"brush_strokes":[{"kind":"repair","path":"M 0 0 C 1"}]}),
            &background,
        );
        ensure!(invalid.is_err(), "truncated repair path accepted");
        Ok(())
    }
}
