// SPDX-FileCopyrightText: 2016-2026 PyThaiNLP Project
// SPDX-License-Identifier: Apache-2.0
// Moxzk compatibility patch; see UPSTREAM.md and upstream-originals/.
use super::tcc_rules::PATTERNS;
use anyhow::{Result, anyhow};
use regex::Regex;
use std::sync::OnceLock;

static RULES: OnceLock<Result<Vec<Regex>, String>> = OnceLock::new();

/// Ending Unicode-scalar positions, following PyThaiNLP5.3.7 tcc_p priority.
pub fn tcc_pos(text: &str) -> Result<Vec<usize>> {
    let rules = RULES.get_or_init(|| {
        PATTERNS
            .iter()
            .map(|pattern| Regex::new(pattern).map_err(|error| error.to_string()))
            .collect()
    });
    let rules = rules
        .as_ref()
        .map_err(|_| anyhow!("invalid native Thai cluster rules"))?;
    let mut positions = Vec::new();
    let mut remaining = text;
    let mut position = 0;
    while !remaining.is_empty() {
        let mut bytes = 0;
        for rule in rules {
            if let Some(captures) = rule.captures(remaining) {
                if let Some(boundary) = captures.name("boundary") {
                    let after = &remaining[boundary.end()..];
                    // Python $ also accepts the position before a final newline.
                    if !after.is_empty()
                        && after != "\n"
                        && !after
                            .chars()
                            .next()
                            .is_some_and(|c| matches!(c, 'เ'..='ไ' | 'ก'..='ฮ'))
                    {
                        continue;
                    }
                }
                bytes = captures
                    .get(0)
                    .ok_or_else(|| anyhow!("missing native Thai cluster match"))?
                    .end();
                break;
            }
        }
        if bytes == 0 {
            bytes = remaining
                .chars()
                .next()
                .ok_or_else(|| anyhow!("missing native Thai character"))?
                .len_utf8();
        }
        position += remaining[..bytes].chars().count();
        positions.push(position);
        remaining = &remaining[bytes..];
    }
    Ok(positions)
}
