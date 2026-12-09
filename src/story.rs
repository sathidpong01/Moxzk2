use crate::document::Result;
use serde::{Deserialize, Serialize};
use serde_json::json;

pub const MAX_TEXT: usize = 8_000;
pub const MAX_JSON_BYTES: usize = 64 * 1024;

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize)]
pub struct Story {
    pub notes: String,
    pub glossary: String,
}

#[derive(Default, Deserialize)]
#[serde(default, deny_unknown_fields)]
struct Notes {
    notes: String,
}

impl Story {
    pub fn is_empty(&self) -> bool {
        self.notes.is_empty() && self.glossary.is_empty()
    }

    pub fn validate(&self) -> Result<()> {
        if self.notes.encode_utf16().count() > MAX_TEXT
            || self.glossary.encode_utf16().count() > MAX_TEXT
        {
            return Err("บริบทเรื่องและคลังคำศัพท์จำกัดช่องละ 8,000 หน่วยข้อความ".into());
        }
        Ok(())
    }

    pub fn decode(notes: &str, glossary: &str) -> Result<Self> {
        if !notes.trim_start().starts_with('{') {
            return Err("รูปแบบโน้ตบริบทเรื่องไม่ถูกต้อง".into());
        }
        let Notes { notes } = serde_json::from_str(notes)?;
        let glossary: Vec<String> = serde_json::from_str(glossary)?;
        if glossary.iter().any(|line| line.contains('\n')) {
            return Err("รูปแบบบรรทัดในคลังคำศัพท์ไม่ถูกต้อง".into());
        }
        let story = Self {
            notes,
            glossary: glossary.join("\n"),
        };
        story.validate()?;
        Ok(story)
    }

    pub fn encode(&self) -> Result<(String, String)> {
        self.validate()?;
        let notes = if self.notes.is_empty() {
            "{}".to_owned()
        } else {
            json!({ "notes": self.notes }).to_string()
        };
        let lines: Vec<_> = if self.glossary.is_empty() {
            Vec::new()
        } else {
            self.glossary.split('\n').collect()
        };
        Ok((notes, serde_json::to_string(&lines)?))
    }
}
