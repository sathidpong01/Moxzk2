use moxzk_translation_spike::{
    OllamaConfig, PageState, TranslationRequest, apply_result, translate,
};
use moxzk_translation_spike::{
    TextBlock,
    context::{ContextInput, build_context},
    providers::{CustomConfig, GeminiConfig, Provider},
    service::{TranslationCache, TranslationOptions, translate_page},
};
use serde::Deserialize;
use std::{
    io::{self, Read},
    sync::atomic::AtomicBool,
};

#[derive(Deserialize)]
struct Input {
    config: CliConfig,
    request: TranslationRequest,
    options: Option<TranslationOptions>,
}
#[derive(Deserialize)]
#[serde(untagged)]
enum CliConfig {
    Online(OnlineConfig),
    Ollama(OllamaConfig),
}
#[derive(Deserialize)]
#[serde(tag = "provider", rename_all = "snake_case")]
enum OnlineConfig {
    Gemini(GeminiConfig),
    Custom(CustomConfig),
}
#[derive(Deserialize)]
struct ContextOnly {
    page_id: String,
    blocks: Vec<TextBlock>,
    context: ContextInput,
}

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let mut raw = String::new();
    io::stdin()
        .take(1024 * 1024)
        .read_to_string(&mut raw)
        .map_err(|_| "Could not read translation input.")?;
    if std::env::args().nth(1).as_deref() == Some("--context") {
        let input: ContextOnly =
            serde_json::from_str(&raw).map_err(|_| "Invalid context input JSON.")?;
        let context = build_context(&input.page_id, &input.blocks, &input.context)?;
        println!(
            "{}",
            serde_json::to_string(&context).map_err(|_| "Could not encode context output.")?
        );
        return Ok(());
    }
    let input: Input = serde_json::from_str(&raw).map_err(|_| "Invalid translation input JSON.")?;
    let cancel = AtomicBool::new(false);
    let provider = match &input.config {
        CliConfig::Ollama(c) => Provider::Ollama(c),
        CliConfig::Online(OnlineConfig::Gemini(c)) => Provider::Gemini(c),
        CliConfig::Online(OnlineConfig::Custom(c)) => Provider::Custom(c),
    };
    let result = if input.options.is_some() || !matches!(provider, Provider::Ollama(_)) {
        let options = input.options.unwrap_or_else(|| TranslationOptions {
            temperature: if matches!(provider, Provider::Ollama(_)) {
                0.2
            } else {
                1.0
            },
            ..TranslationOptions::default()
        });
        translate_page(
            &input.request,
            provider,
            &options,
            &mut TranslationCache::new(32, 512 * 1024)?,
            &cancel,
        )?
        .result
    } else {
        match provider {
            Provider::Ollama(c) => translate(&input.request, c, &cancel)?,
            _ => return Err("Invalid provider configuration.".into()),
        }
    };
    let mut page = PageState {
        page_id: input.request.page_id,
        revision: input.request.revision,
        blocks: input.request.blocks,
    };
    apply_result(&mut page, &result, &cancel)?;
    println!(
        "{}",
        serde_json::to_string(&page).map_err(|_| "Could not encode translation output.")?
    );
    Ok(())
}
fn main() {
    if let Err(error) = run() {
        eprintln!("{error}");
        std::process::exit(1);
    }
}
