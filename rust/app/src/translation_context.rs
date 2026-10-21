//! Read source-backed translation context from current and unsaved project pages.
use anyhow::{Context, Result, ensure};
use moxzk_document_spike::DocumentPage;
use moxzk_storage_spike::PageSnapshot;
use moxzk_translation_spike::context::{
    ContextBlock, ContextInput, ContextPage, ContinuitySettings,
};
use rmpv::Value;

fn field<'a>(value: &'a Value, name: &str) -> Result<Option<&'a Value>> {
    let entries = value.as_map().context("translation context needs a map")?;
    let mut matches = entries.iter().filter(|(key, _)| key.as_str() == Some(name));
    let found = matches.next().map(|(_, value)| value);
    ensure!(
        matches.next().is_none(),
        "duplicate translation context field {name}"
    );
    Ok(found.filter(|value| !value.is_nil()))
}
fn text(value: &Value, name: &str) -> Result<String> {
    field(value, name)?
        .map(|value| {
            value
                .as_str()
                .context("translation context text has invalid type")
                .map(str::to_owned)
        })
        .transpose()
        .map(Option::unwrap_or_default)
}
fn boolean(value: &Value, name: &str, default: bool) -> Result<bool> {
    field(value, name)?
        .map(|value| {
            value
                .as_bool()
                .context("translation context toggle has invalid type")
        })
        .transpose()
        .map(|value| value.unwrap_or(default))
}
fn count(value: &Value, name: &str, default: usize) -> Result<usize> {
    field(value, name)?
        .map(|value| {
            value
                .as_u64()
                .and_then(|n| usize::try_from(n).ok())
                .context("translation context count has invalid type")
        })
        .transpose()
        .map(|value| value.unwrap_or(default))
}
fn page(page: &PageSnapshot) -> Result<ContextPage> {
    let state = field(&page.row, "image_state")?.context("missing translation page state")?;
    let mut blocks = Vec::new();
    if let Some(values) = field(state, "blk_list")? {
        for block in values
            .as_array()
            .context("translation context regions must be an array")?
        {
            ensure!(
                field(block, "type")?.and_then(Value::as_str) == Some("textblock"),
                "unknown translation context region"
            );
            let data = field(block, "data")?.context("missing translation context region data")?;
            blocks.push(ContextBlock {
                source: text(data, "text")?,
                translation: text(data, "translation")?,
                text_class: text(data, "text_class")?,
            });
        }
    }
    let story_facts = field(state, "story_facts")?
        .map(|value| {
            serde_json::from_value(moxzk_qt_text_spike::page::neutral_text_json(value)?)
                .context("invalid saved story facts")
        })
        .transpose()?;
    Ok(ContextPage {
        page_id: page.key.clone(),
        blocks,
        story_facts,
    })
}
fn continuity_settings(
    manifest: &Value,
    num_ctx: u32,
    defaults: &ContinuitySettings,
) -> Result<ContinuitySettings> {
    let empty = Value::Map(Vec::new());
    let settings = field(manifest, "llm_story_continuity")?.unwrap_or(&empty);
    Ok(ContinuitySettings {
        enabled: boolean(settings, "continuity_enabled", defaults.enabled)?,
        previous_pages: count(settings, "previous_context_pages", defaults.previous_pages)?,
        next_pages: count(settings, "next_preview_pages", defaults.next_pages)?,
        skip_empty: boolean(settings, "skip_empty_context_pages", defaults.skip_empty)?,
        skip_sfx_only: boolean(
            settings,
            "skip_sfx_only_context_pages",
            defaults.skip_sfx_only,
        )?,
        max_chars: (num_ctx as usize * 3 / 4).clamp(1000, 12000),
    })
}
pub fn snapshot(
    document: &DocumentPage,
    general_rules: &str,
    num_ctx: u32,
    defaults: &ContinuitySettings,
) -> Result<ContextInput> {
    ensure!(
        document.page_count() <= 10_000,
        "too many translation context pages"
    );
    let manifest = document.manifest();
    let continuity = continuity_settings(manifest, num_ctx, defaults)?;
    let pages = (0..document.page_count())
        .map(|ordinal| page(&document.page_snapshot(ordinal)?))
        .collect::<Result<_>>()?;
    Ok(ContextInput {
        general_rules: general_rules.into(),
        story_notes: text(manifest, "project_memory")?,
        story_rules: text(manifest, "llm_extra_context")?,
        glossary: text(manifest, "project_glossary")?,
        automatic_memory: text(manifest, "auto_story_memory")?,
        pages,
        continuity,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn unsaved_story_edits_reach_next_context_and_undo_restores_original() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let image = directory.path().join("page.png");
        std::fs::write(&image, b"\x89PNG\r\n\x1a\nsource")?;
        let source = directory.path().join("source.mxpr");
        moxzk_storage_spike::create_project_from_rasters(
            &source,
            &[image],
            "English",
            "Thai",
            |_| Ok((2, 3)),
        )?;
        let original = std::fs::read(&source)?;
        let mut document = DocumentPage::open(&source, 0)?;
        let defaults = ContinuitySettings::default();
        let before = snapshot(&document, "global", 8000, &defaults)?;
        let context = moxzk_document_spike::StoryContext {
            rules: "Use concise Thai dialogue.".into(),
            glossary: "hello -> สวัสดี # greeting".into(),
            notes: "Confirmed source-only scene.".into(),
        };
        document.edit_story_context(&context)?;
        let after = snapshot(&document, "global", 8000, &defaults)?;
        assert_eq!(after.story_rules, context.rules);
        assert_eq!(after.glossary, context.glossary);
        assert_eq!(after.story_notes, context.notes);
        assert_eq!(after.general_rules, before.general_rules);
        assert_eq!(after.automatic_memory, before.automatic_memory);
        assert_eq!(std::fs::read(&source)?, original);
        document.undo()?;
        let undone = snapshot(&document, "global", 8000, &defaults)?;
        assert_eq!(undone.story_rules, before.story_rules);
        assert_eq!(undone.glossary, before.glossary);
        assert_eq!(undone.story_notes, before.story_notes);
        Ok(())
    }

    #[test]
    fn missing_project_settings_inherit_global_defaults_with_context_budget() -> Result<()> {
        let defaults = ContinuitySettings {
            enabled: true,
            previous_pages: 7,
            next_pages: 4,
            skip_empty: false,
            skip_sfx_only: false,
            max_chars: 17,
        };
        for manifest in [
            Value::Map(vec![]),
            Value::Map(vec![("llm_story_continuity".into(), Value::Nil)]),
            Value::Map(vec![("llm_story_continuity".into(), Value::Map(vec![]))]),
            Value::Map(vec![(
                "llm_story_continuity".into(),
                Value::Map(vec![("continuity_enabled".into(), Value::Nil)]),
            )]),
        ] {
            for (num_ctx, max_chars) in [(0, 1000), (8000, 6000), (32000, 12000)] {
                let actual = continuity_settings(&manifest, num_ctx, &defaults)?;
                let expected = ContinuitySettings {
                    max_chars,
                    ..defaults.clone()
                };
                assert_eq!(
                    serde_json::to_value(actual)?,
                    serde_json::to_value(expected)?
                );
            }
        }
        Ok(())
    }

    #[test]
    fn explicit_project_false_and_zero_override_global_defaults() -> Result<()> {
        let defaults = ContinuitySettings::default();
        for (name, value, expected) in [
            (
                "continuity_enabled",
                Value::Boolean(false),
                ContinuitySettings {
                    enabled: false,
                    ..defaults.clone()
                },
            ),
            (
                "previous_context_pages",
                Value::from(0),
                ContinuitySettings {
                    previous_pages: 0,
                    ..defaults.clone()
                },
            ),
            (
                "next_preview_pages",
                Value::from(0),
                ContinuitySettings {
                    next_pages: 0,
                    ..defaults.clone()
                },
            ),
            (
                "skip_empty_context_pages",
                Value::Boolean(false),
                ContinuitySettings {
                    skip_empty: false,
                    ..defaults.clone()
                },
            ),
            (
                "skip_sfx_only_context_pages",
                Value::Boolean(false),
                ContinuitySettings {
                    skip_sfx_only: false,
                    ..defaults.clone()
                },
            ),
        ] {
            let manifest = Value::Map(vec![(
                "llm_story_continuity".into(),
                Value::Map(vec![(name.into(), value)]),
            )]);
            let actual = continuity_settings(&manifest, 8000, &defaults)?;
            assert_eq!(
                serde_json::to_value(actual)?,
                serde_json::to_value(expected)?,
                "{name}"
            );
        }
        Ok(())
    }

    #[test]
    fn continuity_rejects_invalid_and_duplicate_project_metadata() {
        let defaults = ContinuitySettings::default();
        for (name, valid, invalid) in [
            ("continuity_enabled", Value::Boolean(false), Value::from(0)),
            ("previous_context_pages", Value::from(0), Value::from(-1)),
            ("next_preview_pages", Value::from(0), Value::from("1")),
            (
                "skip_empty_context_pages",
                Value::Boolean(false),
                Value::from("false"),
            ),
            (
                "skip_sfx_only_context_pages",
                Value::Boolean(false),
                Value::from(1),
            ),
        ] {
            for fields in [
                vec![(name.into(), invalid)],
                vec![(name.into(), valid.clone()), (name.into(), valid)],
            ] {
                let manifest =
                    Value::Map(vec![("llm_story_continuity".into(), Value::Map(fields))]);
                assert!(
                    continuity_settings(&manifest, 8000, &defaults).is_err(),
                    "{name}"
                );
            }
        }
        for manifest in [
            Value::Map(vec![("llm_story_continuity".into(), Value::Boolean(false))]),
            Value::Map(vec![
                ("llm_story_continuity".into(), Value::Nil),
                ("llm_story_continuity".into(), Value::Map(vec![])),
            ]),
        ] {
            assert!(continuity_settings(&manifest, 8000, &defaults).is_err());
        }
    }

    #[test]
    fn context_retains_source_legacy_translation_and_rejects_ambiguous_metadata() -> Result<()> {
        let data = Value::Map(vec![
            ("text".into(), "source 😀".into()),
            ("translation".into(), "manual".into()),
        ]);
        let state = Value::Map(vec![(
            "blk_list".into(),
            Value::Array(vec![Value::Map(vec![
                ("type".into(), "textblock".into()),
                ("data".into(), data),
            ])]),
        )]);
        let mut snapshot = PageSnapshot {
            key: "page".into(),
            row: Value::Map(vec![("image_state".into(), state)]),
        };
        let result = page(&snapshot)?;
        assert_eq!(result.blocks[0].source, "source 😀");
        assert_eq!(result.blocks[0].translation, "manual");
        assert!(result.story_facts.is_none());
        if let Value::Map(fields) = &mut snapshot.row {
            fields.push(("image_state".into(), Value::Map(vec![])));
        }
        assert!(page(&snapshot).is_err());
        Ok(())
    }
}
