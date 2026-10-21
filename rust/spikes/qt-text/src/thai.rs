//! Retained NewMM tokenization over the original bundled PyThaiNLP dictionary.
use anyhow::{Result, ensure};
use nlpo3::tokenizer::newmm::NewmmTokenizer;
use std::sync::OnceLock;

static TOKENIZER: OnceLock<NewmmTokenizer> = OnceLock::new();

/// Normalize line endings, retaining every token and typed space in each paragraph.
pub fn paragraphs(text: &str) -> Result<Vec<Vec<String>>> {
    ensure!(text.len() <= 16384, "Thai lettering exceeds 16 KiB");
    let tokenizer = TOKENIZER.get_or_init(|| {
        NewmmTokenizer::from_word_list(
            include_str!("../assets/thai/words_th.txt")
                .lines()
                .map(str::trim)
                .filter(|word| !word.is_empty())
                .map(str::to_owned)
                .collect(),
        )
    });
    let normalized = text.replace("\r\n", "\n").replace('\r', "\n");
    let mut parts = Vec::new();
    let mut tokens = 0;
    for paragraph in normalized.split('\n') {
        let segmented = tokenizer.segment(paragraph)?;
        tokens += segmented.len();
        ensure!(
            parts.len() < 4096 && tokens <= 4096,
            "excessive Thai lettering tokens"
        );
        ensure!(
            segmented.concat() == paragraph,
            "native Thai tokenization changed content"
        );
        parts.push(segmented);
    }
    Ok(parts)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::Value;

    #[test]
    fn native_tokens_and_clusters_match_retained_python_exactly() -> Result<()> {
        let fixture: Value = serde_json::from_str(include_str!(
            "../../../../docs/rust-migration/fixtures/native-thai-tokens.json"
        ))?;
        for (index, case) in fixture["cases"]
            .as_array()
            .ok_or_else(|| anyhow::anyhow!("missing token fixtures"))?
            .iter()
            .enumerate()
        {
            let text = case["text"]
                .as_str()
                .ok_or_else(|| anyhow::anyhow!("missing token text"))?;
            assert_eq!(
                serde_json::to_value(paragraphs(text)?)?,
                case["paragraphs"],
                "tokens case {index}: {text:?}"
            );
            for (paragraph, expected) in text
                .replace("\r\n", "\n")
                .replace('\r', "\n")
                .split('\n')
                .zip(
                    case["clusters"]
                        .as_array()
                        .ok_or_else(|| anyhow::anyhow!("missing clusters"))?,
                )
            {
                let mut flags = vec![0u8; paragraph.chars().count() + 1];
                for end in nlpo3::tokenizer::tcc::tcc_tokenizer::tcc_pos(paragraph)? {
                    flags[end] = 1;
                }
                assert_eq!(
                    serde_json::to_value(flags)?,
                    *expected,
                    "clusters case {index}: {paragraph:?}"
                );
            }
        }
        assert!(paragraphs(&"x".repeat(16385)).is_err());
        Ok(())
    }
}
