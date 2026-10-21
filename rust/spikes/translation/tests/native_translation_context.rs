#![expect(
    clippy::unwrap_used,
    reason = "Synthetic fixture construction and assertions fail loudly"
)]
use moxzk_translation_spike::{TextBlock, TranslationError, context::*};
use serde::Deserialize;

#[derive(Deserialize)]
struct Fixture {
    name: String,
    input: Input,
    expected: String,
}
#[derive(Deserialize)]
struct Input {
    page_id: String,
    blocks: Vec<TextBlock>,
    context: ContextInput,
}

#[test]
fn exact_python_multilingual_context_fixtures() {
    let fixtures: Vec<Fixture> = serde_json::from_str(include_str!(
        "../../../../docs/rust-migration/fixtures/native-translation-context.json"
    ))
    .unwrap();
    for fixture in fixtures {
        assert_eq!(
            build_context(
                &fixture.input.page_id,
                &fixture.input.blocks,
                &fixture.input.context
            )
            .unwrap(),
            fixture.expected,
            "{}",
            fixture.name
        );
    }
}

#[test]
fn unicode_casefold_glossary_duplicate_and_malformed_entries_fail() {
    for text in [
        "Straße -> road\nSTRASSE -> street",
        "hero -> \n",
        "unstructured term",
        "hero\tname\nHERO\tother",
    ] {
        assert_eq!(parse_glossary(text), Err(TranslationError::InvalidRequest));
    }
    assert_eq!(
        matching_glossary(
            &parse_glossary("Straße -> ถนน # setting").unwrap(),
            "STRASSE"
        ),
        "Project glossary (use these translations for matching terms):\nStraße → ถนน (setting)"
    );
}

#[test]
fn accepted_scoped_correction_changes_context_only_and_duplicates_are_rejected() {
    let input = ContextInput::default();
    let note = CorrectionSuggestion {
        kind: "note".into(),
        text: "Only in this scene: use older brother's casual speech.".into(),
    };
    let next = accept_correction(&input, &note).unwrap();
    assert!(input.story_notes.is_empty());
    assert_eq!(next.story_notes, note.text);
    assert_eq!(
        accept_correction(&next, &note).unwrap().story_notes,
        note.text
    );
    let glossary = accept_correction(
        &next,
        &CorrectionSuggestion {
            kind: "glossary".into(),
            text: "兄 -> พี่ชาย # older brother".into(),
        },
    )
    .unwrap();
    assert!(
        accept_correction(
            &glossary,
            &CorrectionSuggestion {
                kind: "glossary".into(),
                text: "兄 -> น้องชาย".into()
            }
        )
        .is_err()
    );
    assert!(
        accept_correction(
            &input,
            &CorrectionSuggestion {
                kind: "universal replacement".into(),
                text: "Everyone is female".into()
            }
        )
        .is_err()
    );
}

#[test]
fn unverified_quotes_and_changed_source_never_become_evidence() {
    let mut page = ContextPage {
        page_id: "p".into(),
        blocks: vec![ContextBlock {
            source: "He is my brother.".into(),
            translation: String::new(),
            text_class: "text_bubble".into(),
        }],
        story_facts: Some(StoryRecord {
            version: 1,
            digest: source_digest("He is my brother."),
            facts: vec![StoryFact {
                statement: "She is his lover".into(),
                quote: "She is his lover".into(),
            }],
            scene: String::new(),
            uncertain: Vec::new(),
        }),
    };
    assert_eq!(story_memory(&[page.clone()]), "");
    page.story_facts.as_mut().unwrap().facts[0].quote = "He is my brother.".into();
    let memory = story_memory(&[page.clone()]);
    assert!(memory.contains("[Page 1] She is his lover | Source: He is my brother."));
    let request_memory = memory_context(&memory, &[], 6000);
    assert!(request_memory.contains("[Page 1] Source: He is my brother."));
    assert!(!request_memory.contains("lover"));
    page.blocks[0].source = "She is my sister.".into();
    assert_eq!(story_memory(&[page]), "");
}

#[test]
fn oversized_authoritative_rules_are_rejected_without_truncation() {
    let input = ContextInput {
        story_rules: "authoritative ".repeat(2000),
        ..ContextInput::default()
    };
    assert_eq!(
        build_context("p", &[], &input),
        Err(TranslationError::InvalidRequest)
    );
}
