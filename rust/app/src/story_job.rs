//! Automatic source checkpoints retain successful translations and publish one group at a time.
use crate::{ProcessingJob, ProcessingStamp, translation_context, translation_job};
use anyhow::Result;
use moxzk_document_spike::DocumentPage;
use moxzk_translation_spike::{
    service::TranslationOptions,
    story::{StoryGroup, prepare_incremental},
};
use std::collections::VecDeque;

pub struct Settings {
    config: translation_job::Config,
    options: TranslationOptions,
    target_lang: String,
}

impl Settings {
    pub fn for_translation(
        config: &translation_job::Config,
        options: &TranslationOptions,
        target_lang: &str,
    ) -> Option<Self> {
        if options.selected_ids.is_some() {
            return None;
        }
        let mut options = options.clone();
        options.image_input_enabled = false;
        options.image_context = None;
        options.context = Default::default();
        Some(Self {
            config: config.clone(),
            options,
            target_lang: target_lang.into(),
        })
    }
}

pub enum Plan {
    Off,
    Waiting,
    Ready(Box<Job>),
}

pub struct Job {
    groups: VecDeque<StoryGroup>,
    settings: Settings,
    notes: String,
    pub committed_pages: usize,
}

pub fn prepare(document: &DocumentPage, settings: Settings, flush: bool) -> Result<Plan> {
    if !document.auto_story_memory_enabled()? {
        return Ok(Plan::Off);
    }
    let context = translation_context::snapshot(
        document,
        "",
        settings.options.num_ctx,
        &settings.options.context.continuity,
    )?;
    let groups = prepare_incremental(&context.pages, &document.page().key, flush)?;
    if groups.is_empty() {
        return Ok(Plan::Waiting);
    }
    Ok(Plan::Ready(Box::new(Job {
        groups: groups.into(),
        settings,
        notes: context.story_notes,
        committed_pages: 0,
    })))
}

impl Job {
    pub fn spawn_next(
        &mut self,
        stamp: ProcessingStamp,
        service: translation_job::TranslationService,
    ) -> Result<Option<ProcessingJob>> {
        let Some(group) = self.groups.pop_front() else {
            return Ok(None);
        };
        Ok(Some(ProcessingJob::spawn_story_checkpoint(
            stamp,
            group,
            self.settings.target_lang.clone(),
            self.notes.clone(),
            self.settings.config.clone(),
            self.settings.options.clone(),
            service,
        )?))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::processing_job::ProcessingOutput;
    use anyhow::{Context, ensure};
    use moxzk_translation_spike::{HostMode, OllamaConfig};
    use serde_json::{Value, json};
    use std::{
        io::{Read, Write},
        net::TcpListener,
        thread,
        time::{Duration, Instant},
    };

    fn settings(host: &str) -> Settings {
        Settings {
            config: translation_job::Config::Ollama(OllamaConfig {
                mode: HostMode::Remote,
                host: host.into(),
                model: "fixture-model".into(),
                api_key: None,
                timeout_seconds: 3,
            }),
            options: TranslationOptions {
                start_local_service: false,
                ..Default::default()
            },
            target_lang: "Thai".into(),
        }
    }

    fn document(count: usize, enabled: bool) -> Result<(tempfile::TempDir, DocumentPage)> {
        let directory = tempfile::tempdir()?;
        let mut images = Vec::new();
        for i in 0..count {
            let image = directory.path().join(format!("page-{i}.png"));
            let mut bytes = b"\x89PNG\r\n\x1a\nfixture-".to_vec();
            bytes.extend_from_slice(i.to_string().as_bytes());
            std::fs::write(&image, bytes)?;
            images.push(image);
        }
        let path = directory.path().join("checkpoint.mxpr");
        moxzk_storage_spike::create_project_from_rasters(
            &path,
            &images,
            "English",
            "Thai",
            |_| Ok((2, 3)),
        )?;
        let mut document = DocumentPage::open(&path, 0)?;
        for i in 0..count {
            document.navigate(i)?;
            let value = json!({"object_id":"text","text":"Protected legacy translation"});
            let item = crate::stored(&value)?;
            let block = crate::stored(
                &json!({"type":"textblock","data":{"object_id":"text","text":format!("Source page {}", i+1),
                "translation":"Protected legacy translation","story_generated_translation":null}}),
            )?;
            document.add_manual_text(item, block)?;
            let source_block = crate::stored(&json!({"type":"textblock","data":{
                "object_id":"ocr-source", "xyxy":[0,0,2,3],
                "text":format!("OCR source page {}", i+1),
                "translation":"Protected old story translation",
                "story_generated_translation":"Protected old story translation"
            }}))?;
            assert_eq!(document.add_detected_blocks(vec![source_block])?, 1);
        }
        if enabled {
            document.edit_auto_story_memory_enabled(true)?
        }
        Ok((directory, document))
    }

    #[test]
    fn saved_false_and_three_pending_pages_start_no_automatic_job() -> Result<()> {
        let (_directory, document) = document(4, false)?;
        assert!(matches!(
            prepare(&document, settings("http://127.0.0.1:1"), false)?,
            Plan::Off
        ));
        assert!(matches!(
            prepare(&document, settings("http://127.0.0.1:1"), true)?,
            Plan::Off
        ));
        let (_directory, document) = self::document(3, true)?;
        assert!(matches!(
            prepare(&document, settings("http://127.0.0.1:1"), false)?,
            Plan::Waiting
        ));
        Ok(())
    }

    #[test]
    fn selected_block_requests_never_schedule_memory_even_when_forced() {
        let options = TranslationOptions {
            selected_ids: Some(vec!["block-0".into()]),
            force_retranslate: true,
            ..Default::default()
        };
        let config = settings("http://127.0.0.1:1").config;
        assert!(Settings::for_translation(&config, &options, "Thai").is_none());
    }

    #[test]
    fn ordinary_updates_wait_for_four_but_flush_accepts_one_two_or_three_pages() -> Result<()> {
        for count in 1..=4 {
            let (_directory, document) = document(count, true)?;
            let ordinary = prepare(&document, settings("http://127.0.0.1:1"), false)?;
            if count < 4 {
                assert!(matches!(ordinary, Plan::Waiting));
            } else {
                assert!(matches!(ordinary, Plan::Ready(_)));
            }
            let Plan::Ready(job) = prepare(&document, settings("http://127.0.0.1:1"), true)? else {
                anyhow::bail!("Expected flush for {count} pending pages")
            };
            assert_eq!(job.groups.len(), 1);
            let records = moxzk_translation_spike::story::decode_checkpoint(
                &job.groups[0],
                r#"{"facts":[],"scene":"Tail scene","uncertain":[]}"#,
            )?;
            assert_eq!(records.len(), count);
        }
        Ok(())
    }

    #[test]
    fn tail_flush_preserves_prior_checkpoints_manual_context_and_translations() -> Result<()> {
        for tail in 1..=3 {
            let (_directory, mut document) = document(4 + tail, true)?;
            let blocks = document.translation_blocks()?;
            assert_eq!(blocks.len(), 2);
            assert_eq!(blocks[0].translation, "Protected legacy translation");
            assert_eq!(blocks[0].story_generated_translation, None);
            assert_eq!(blocks[1].translation, "Protected old story translation");
            assert_eq!(
                blocks[1].story_generated_translation.as_deref(),
                Some("Protected old story translation")
            );
            let context = moxzk_document_spike::StoryContext {
                rules: "Owner rules".into(),
                glossary: "Owner term -> Owner translation".into(),
                notes: "Owner notes".into(),
            };
            document.edit_story_context(&context)?;
            document.navigate(3)?;
            let Plan::Ready(job) = prepare(&document, settings("http://127.0.0.1:1"), false)?
            else {
                anyhow::bail!("Expected initial checkpoint")
            };
            let records = moxzk_translation_spike::story::decode_checkpoint(
                &job.groups[0],
                r#"{"facts":[],"scene":"Earlier scene","uncertain":[]}"#,
            )?;
            document.apply_story_checkpoint(&records)?;
            document.navigate(3 + tail)?;
            let before = (0..document.page_count())
                .map(|index| document.page_snapshot(index).map(|page| page.row))
                .collect::<Result<Vec<_>>>()?;
            let manifest = document.manifest().clone();
            let revision = document.revision();
            assert!(matches!(
                prepare(&document, settings("http://127.0.0.1:1"), false)?,
                Plan::Waiting
            ));
            let Plan::Ready(job) = prepare(&document, settings("http://127.0.0.1:1"), true)? else {
                anyhow::bail!("Expected final checkpoint")
            };
            assert_eq!(job.groups.len(), 1);
            assert_eq!(document.manifest(), &manifest);
            assert_eq!(document.revision(), revision);
            for (index, row) in before.iter().enumerate() {
                assert_eq!(&document.page_snapshot(index)?.row, row);
            }
            let records = moxzk_translation_spike::story::decode_checkpoint(
                &job.groups[0],
                r#"{"facts":[],"scene":"Tail scene","uncertain":[]}"#,
            )?;
            assert_eq!(records.len(), tail);
            assert_eq!(document.apply_story_checkpoint(&records)?, tail);
            assert_eq!(document.story_context()?, context);
            let retained_metadata = |value: &rmpv::Value| -> Result<Vec<_>> {
                let rmpv::Value::Map(fields) = value else {
                    anyhow::bail!("Expected manifest map");
                };
                Ok(fields
                    .iter()
                    .filter(|(key, _)| {
                        !matches!(
                            key.as_str(),
                            Some("auto_story_memory" | "summarized_story_pages")
                        )
                    })
                    .cloned()
                    .collect::<Vec<_>>())
            };
            assert_eq!(
                retained_metadata(document.manifest())?,
                retained_metadata(&manifest)?
            );
            for (index, row) in before.iter().enumerate() {
                let after = document.page_snapshot(index)?.row;
                if index < 4 {
                    assert_eq!(&after, row);
                } else {
                    let mut expected = moxzk_qt_text_spike::page::neutral_text_json(row)?;
                    let mut actual = moxzk_qt_text_spike::page::neutral_text_json(&after)?;
                    expected["image_state"]
                        .as_object_mut()
                        .context("Expected fixture image state")?
                        .remove("story_facts");
                    actual["image_state"]
                        .as_object_mut()
                        .context("Missing resulting image state")?
                        .remove("story_facts");
                    assert_eq!(actual, expected);
                }
            }
            assert!(matches!(
                prepare(&document, settings("http://127.0.0.1:1"), true)?,
                Plan::Waiting
            ));
        }
        Ok(())
    }

    #[test]
    fn flush_stops_at_current_page_even_with_future_source_pages() -> Result<()> {
        let (_directory, mut document) = document(7, true)?;
        document.navigate(1)?;
        let Plan::Ready(job) = prepare(&document, settings("http://127.0.0.1:1"), true)? else {
            anyhow::bail!("Expected selected prefix checkpoint")
        };
        assert_eq!(job.groups.len(), 1);
        let records = moxzk_translation_spike::story::decode_checkpoint(
            &job.groups[0],
            r#"{"facts":[],"scene":"Prefix scene","uncertain":[]}"#,
        )?;
        let expected = (0..2)
            .map(|index| document.page_snapshot(index).map(|page| page.key))
            .collect::<Result<Vec<_>>>()?;
        assert_eq!(
            records.iter().map(|(key, _)| key).collect::<Vec<_>>(),
            expected.iter().collect::<Vec<_>>()
        );
        Ok(())
    }

    #[test]
    fn checkpoint_chain_keeps_committed_group_and_dialogue_when_later_request_fails() -> Result<()>
    {
        let (_directory, mut document) = document(8, true)?;
        let listener = TcpListener::bind("127.0.0.1:0")?;
        listener.set_nonblocking(true)?;
        let host = format!("http://{}", listener.local_addr()?);
        let server = thread::spawn(move || -> Result<Vec<Value>> {
            let mut bodies = Vec::new();
            for index in 0..2 {
                let deadline = Instant::now() + Duration::from_secs(5);
                let (mut socket, _) = loop {
                    match listener.accept() {
                        Ok(connection) => break connection,
                        Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                            ensure!(Instant::now() < deadline, "Checkpoint fixture timed out");
                            thread::sleep(Duration::from_millis(2));
                        }
                        Err(error) => return Err(error.into()),
                    }
                };
                socket.set_nonblocking(false)?;
                socket.set_read_timeout(Some(Duration::from_secs(2)))?;
                let mut data = Vec::new();
                let mut buffer = [0; 4096];
                loop {
                    let count = socket.read(&mut buffer)?;
                    ensure!(count > 0, "Incomplete checkpoint fixture request");
                    data.extend_from_slice(&buffer[..count]);
                    if let Some(offset) = data.windows(4).position(|part| part == b"\r\n\r\n") {
                        let headers = String::from_utf8_lossy(&data[..offset]);
                        let length = headers
                            .lines()
                            .find_map(|line| {
                                let (name, value) = line.split_once(':')?;
                                name.eq_ignore_ascii_case("content-length")
                                    .then(|| value.trim().parse::<usize>().ok())
                                    .flatten()
                            })
                            .context("Missing fixture content length")?;
                        if data.len() >= offset + 4 + length {
                            bodies.push(serde_json::from_slice::<Value>(
                                &data[offset + 4..offset + 4 + length],
                            )?);
                            break;
                        }
                    }
                }
                let (status, body) = if index == 0 {
                    ("200 OK", json!({"done":true,"done_reason":"stop","message":{"content":json!({"facts":[],"scene":"First scene","uncertain":[]}).to_string()}}).to_string())
                } else {
                    ("500 Internal Server Error", "{}".into())
                };
                write!(
                    socket,
                    "HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
                    body.len()
                )?;
                socket.flush()?;
            }
            Ok(bodies)
        });
        let Plan::Ready(mut job) = prepare(&document, settings(&host), false)? else {
            anyhow::bail!("Expected two checkpoints")
        };
        let service = translation_job::TranslationService::default();
        let row = document.page().row.clone();
        let stamp = |document: &DocumentPage| ProcessingStamp {
            project_epoch: 1,
            page_key: document.page().key.clone(),
            revision: document.revision(),
        };
        let mut worker = job
            .spawn_next(stamp(&document), service.clone())?
            .context("Missing first checkpoint")?;
        let wait = |worker: &mut ProcessingJob| -> Result<_> {
            let deadline = Instant::now() + Duration::from_secs(5);
            loop {
                if let Some(completion) = worker.poll() {
                    return Ok(completion);
                }
                ensure!(Instant::now() < deadline, "Checkpoint worker timed out");
                thread::sleep(Duration::from_millis(2));
            }
        };
        let ProcessingOutput::StoryCheckpoint(records) = wait(&mut worker)?.result? else {
            anyhow::bail!("Wrong checkpoint output")
        };
        assert_eq!(document.apply_story_checkpoint(&records)?, 4);
        let first_memory = document.automatic_story_memory()?;
        let first_manifest = document.manifest().clone();
        let first_revision = document.revision();
        let mut worker = job
            .spawn_next(stamp(&document), service)?
            .context("Missing second checkpoint")?;
        assert!(wait(&mut worker)?.result.is_err());
        assert_eq!(document.automatic_story_memory()?, first_memory);
        assert_eq!(document.manifest(), &first_manifest);
        assert_eq!(document.revision(), first_revision);
        assert_eq!(document.page().row, row);
        let bodies = server
            .join()
            .map_err(|_| anyhow::anyhow!("Checkpoint fixture panicked"))??;
        assert_eq!(bodies.len(), 2);
        assert!(bodies.iter().all(
            |body| !body.to_string().contains("Protected legacy translation")
                && body["messages"].as_array().is_some_and(|messages| {
                    messages
                        .iter()
                        .all(|message| message.get("images").is_none())
                })
        ));
        Ok(())
    }
}
