//! A Windows-only measurement experiment, independent of the Parley renderer.
use super::*;
use windows::{Win32::Graphics::DirectWrite::*, core::HSTRING};

#[derive(Serialize)]
struct Line {
    length_utf16: u32,
    trailing_whitespace_utf16: u32,
    newline_utf16: u32,
    height: f32,
    baseline: f32,
}

#[derive(Serialize)]
struct Measurement {
    text: String,
    family: String,
    mode: String,
    width: f32,
    height: f32,
    lines: Vec<Line>,
}

fn measure(text: &str, family: &str, natural: bool) -> Result<Measurement> {
    ensure!(
        !family.contains('\0') && text.len() <= 100_000,
        "invalid probe input"
    );
    let family_name = HSTRING::from(family);
    let locale = HSTRING::from("en-US");
    let utf16: Vec<u16> = text.encode_utf16().collect();
    // SAFETY: Windows owns COM object lifetimes through generated interface wrappers.
    // All strings/slices and output buffers remain alive for the calls, the transform
    // is absent, and the line buffer is bounded by UTF-16 units + the final empty line.
    unsafe {
        let factory: IDWriteFactory = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;
        let format = factory.CreateTextFormat(
            &family_name,
            None,
            DWRITE_FONT_WEIGHT_NORMAL,
            DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH_NORMAL,
            32.0,
            &locale,
        )?;
        let shaped = factory
            .CreateGdiCompatibleTextLayout(&utf16, &format, 540.0, 10_000.0, 1.0, None, natural)?;
        if let Some(start) = text.find("English") {
            let range = DWRITE_TEXT_RANGE {
                startPosition: text[..start].encode_utf16().count() as u32,
                length: 7,
            };
            shaped.SetFontWeight(DWRITE_FONT_WEIGHT_BOLD, range)?;
            shaped.SetUnderline(true, range)?;
        }
        let mut metrics = DWRITE_TEXT_METRICS::default();
        shaped.GetMetrics(&mut metrics)?;
        let mut lines = vec![DWRITE_LINE_METRICS::default(); utf16.len() + 1];
        let mut count = 0;
        shaped.GetLineMetrics(Some(&mut lines), &mut count)?;
        ensure!(
            count as usize <= lines.len(),
            "DirectWrite returned invalid line count"
        );
        lines.truncate(count as usize);
        Ok(Measurement {
            text: text.into(),
            family: family.into(),
            mode: if natural {
                "GDI natural"
            } else {
                "GDI classic"
            }
            .into(),
            width: metrics.width,
            height: metrics.height,
            lines: lines
                .iter()
                .map(|line| Line {
                    length_utf16: line.length,
                    trailing_whitespace_utf16: line.trailingWhitespaceLength,
                    newline_utf16: line.newlineLength,
                    height: line.height,
                    baseline: line.baseline,
                })
                .collect(),
        })
    }
}

pub(super) fn run(output: &Path, family: &str) -> Result<()> {
    ensure!(!output.exists(), "output directory already exists");
    let mut fonts = FontContext::new();
    ensure!(
        fonts.collection.family_by_name(family).is_some(),
        "requested font family is not installed"
    );
    let mut reports = Vec::new();
    for text in [
        "กิ กี กุ กู้ น้ำ เกื้อ เดี๋ยว ข้อความภาษาไทยที่ไม่มีช่องว่างระหว่างคำ",
        "ภาษาไทย English 👩‍👩‍👧‍👦 😀\n日本語（縦書き） 한국어",
        "หมุนข้อความ English น้ำ 45°",
    ] {
        for natural in [false, true] {
            reports.push(measure(text, family, natural)?);
        }
    }
    fs::create_dir_all(output.parent().context("output needs parent")?)?;
    fs::create_dir(output)?;
    fs::write(
        output.join("directwrite.json"),
        serde_json::to_vec_pretty(&reports)?,
    )?;
    println!("Measured {} native DirectWrite cases", reports.len());
    Ok(())
}
