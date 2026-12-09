use super::{document::Result, google, google_credential as credential};
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeMap, HashSet},
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    path::{Path, PathBuf},
};
use uuid::Uuid;

pub const MAX_PROFILES: usize = 24;
pub const MAX_PROFILE_NAME: usize = 40;

#[derive(Clone, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Profile {
    pub id: Uuid,
    pub name: String,
}

#[derive(Clone, PartialEq, Serialize, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct Preferences {
    pub model: String,
    pub thinking: String,
    pub language: google::Language,
    pub reading_model: String,
    #[serde(default)]
    pub reading_thinking: Option<String>,
    pub timeout_seconds: u64,
    pub image_request_mib: u8,
    pub crops_per_request: u8,
    pub read_overview: bool,
    pub translate_page_image: bool,
    pub profiles: Vec<Profile>,
    pub active_profile: Uuid,
    revision: Uuid,
}

impl Default for Preferences {
    fn default() -> Self {
        Self {
            model: String::new(),
            thinking: "low".into(),
            language: google::Language::Thai,
            reading_model: String::new(),
            reading_thinking: Some("low".into()),
            timeout_seconds: 300,
            image_request_mib: 8,
            crops_per_request: 4,
            read_overview: false,
            translate_page_image: false,
            profiles: vec![Profile {
                id: Uuid::nil(),
                name: "ค่าเริ่มต้น".into(),
            }],
            active_profile: Uuid::nil(),
            revision: Uuid::nil(),
        }
    }
}

impl Preferences {
    pub fn check(&self) -> Result<()> {
        let mut ids = HashSet::new();
        let mut names = HashSet::new();
        if self.profiles.is_empty()
            || self.profiles.len() > MAX_PROFILES
            || self.profiles.iter().any(|profile| {
                let trimmed = profile.name.trim();
                trimmed.is_empty()
                    || profile.name.encode_utf16().count() > MAX_PROFILE_NAME
                    || profile.name.chars().any(char::is_control)
                    || !ids.insert(profile.id)
                    || !names.insert(trimmed.to_lowercase())
            })
            || !ids.contains(&self.active_profile)
        {
            return Err("ชื่อโปรไฟล์ API ต้องไม่ว่างหรือซ้ำกัน และต้องเลือกโปรไฟล์ที่มีอยู่".into());
        }
        let (reader, reading_level) = self.reader();
        if !(30..=600).contains(&self.timeout_seconds)
            || !(1..=16).contains(&self.image_request_mib)
            || !(1..=8).contains(&self.crops_per_request)
            || !valid_choice(&self.model, &self.thinking)
            || !valid_choice(reader, reading_level)
        {
            return Err("ตรวจโมเดล ระดับความคิด เวลารอ และขีดจำกัดรูปที่ตั้งไว้".into());
        }
        Ok(())
    }

    pub fn reader(&self) -> (&str, &str) {
        let (model, inherited_level) = if self.reading_model.is_empty() {
            (self.model.as_str(), self.thinking.as_str())
        } else {
            (
                self.reading_model.as_str(),
                default_level(&self.reading_model),
            )
        };
        (
            model,
            self.reading_thinking.as_deref().unwrap_or(inherited_level),
        )
    }

    pub fn adjust_thinking(&mut self) {
        if (self.model.is_empty() || google::valid_model(&self.model))
            && !levels(&self.model).contains(&self.thinking.as_str())
        {
            self.thinking = default_level(&self.model).into();
        }
        let (model, level) = self.reader();
        if (model.is_empty() || google::valid_model(model)) && !levels(model).contains(&level) {
            self.reading_thinking = Some(default_level(model).into());
        }
    }
}

pub fn levels(model: &str) -> &'static [&'static str] {
    if model.is_empty() {
        &["default", "low"]
    } else {
        google::thinking_levels(model)
    }
}

fn valid_choice(model: &str, level: &str) -> bool {
    (model.is_empty() || google::valid_model(model)) && levels(model).contains(&level)
}

fn default_level(model: &str) -> &'static str {
    if levels(model).contains(&"low") {
        "low"
    } else {
        "default"
    }
}

pub fn preferences_path() -> Result<PathBuf> {
    let dir = std::env::var_os("LOCALAPPDATA")
        .filter(|p| !p.is_empty())
        .ok_or("ไม่พบโฟลเดอร์ตั้งค่า Google")?;
    Ok(PathBuf::from(dir)
        .join("Moxzk")
        .join("Rust")
        .join("google.json"))
}

pub fn read_preferences(path: &Path) -> Result<Preferences> {
    let file = match File::open(path) {
        Ok(file) => file,
        Err(error) if error.kind() == io::ErrorKind::NotFound => return Ok(Preferences::default()),
        Err(error) => return Err(error.into()),
    };
    let mut bytes = Vec::new();
    file.take(16_385).read_to_end(&mut bytes)?;
    if bytes.len() > 16_384 {
        return Err("ไฟล์ตั้งค่า Google มีขนาดเกินขอบเขต".into());
    }
    let prefs: Preferences =
        serde_json::from_slice(&bytes).map_err(|_| "อ่านไฟล์ตั้งค่า Google ไม่สำเร็จ")?;
    prefs.check()?;
    Ok(prefs)
}

pub fn credential_target(prefix: &str, id: Uuid) -> String {
    if id.is_nil() {
        prefix.into()
    } else {
        format!("{prefix}.Profile.{}", id.simple())
    }
}

pub fn saved_translation() -> Result<Option<(Preferences, google::Google)>> {
    saved_connection(|prefs| !prefs.model.is_empty())
}

pub fn saved_reading() -> Result<Option<(Preferences, google::Google)>> {
    saved_connection(|prefs| !prefs.reader().0.is_empty())
}

fn saved_connection(
    ready: impl FnOnce(&Preferences) -> bool,
) -> Result<Option<(Preferences, google::Google)>> {
    let path = preferences_path()?;
    if !path.try_exists()? {
        return Ok(None);
    }
    let _lock = lock_settings(&path)?;
    let prefs = read_preferences(&path)?;
    if !ready(&prefs) {
        return Ok(None);
    }
    let client = client_for_profile(&prefs, credential::GOOGLE, prefs.active_profile)?;
    Ok(client.map(|client| (prefs, client)))
}

pub fn saved_client(profile: Uuid) -> Result<Option<google::Google>> {
    let path = preferences_path()?;
    if !path.try_exists()? {
        return Ok(None);
    }
    let _lock = lock_settings(&path)?;
    client_for_profile(&read_preferences(&path)?, credential::GOOGLE, profile)
}

fn client_for_profile(
    prefs: &Preferences,
    prefix: &str,
    profile: Uuid,
) -> Result<Option<google::Google>> {
    if !prefs.profiles.iter().any(|entry| entry.id == profile) {
        return Ok(None);
    }
    credential::read(&credential_target(prefix, profile))?
        .map(|key| google::Google::new(&key))
        .transpose()
}

fn lock_settings(path: &Path) -> Result<File> {
    let lock = OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(path.with_extension("lock"))?;
    lock.try_lock()
        .map_err(|_| "อีกหน้าต่างกำลังบันทึกการตั้งค่า Google · ลองใหม่อีกครั้ง")?;
    Ok(lock)
}

pub fn save_preferences(
    path: &Path,
    before: &Preferences,
    prefs: &Preferences,
    prefix: &str,
    keys: &BTreeMap<Uuid, Option<String>>,
) -> Result<()> {
    prefs.check()?;
    let directory = path.parent().ok_or("ไม่พบโฟลเดอร์ตั้งค่า Google")?;
    fs::create_dir_all(directory)?;
    let _lock = lock_settings(path)?;
    if read_preferences(path)? != *before {
        return Err("การตั้งค่า Google เปลี่ยนในอีกหน้าต่าง · เปิดการตั้งค่าใหม่ก่อนบันทึก".into());
    }

    let mut changes: BTreeMap<_, _> = keys
        .iter()
        .filter(|(id, _)| prefs.profiles.iter().any(|profile| &profile.id == *id))
        .map(|(&id, key)| (id, key.as_deref()))
        .collect();
    for profile in &before.profiles {
        if !prefs.profiles.iter().any(|p| p.id == profile.id) {
            changes.insert(profile.id, None);
        }
    }
    let mut staged = tempfile::NamedTempFile::new_in(directory)?;
    let mut saved = prefs.clone();
    saved.revision = Uuid::new_v4();
    serde_json::to_writer(&mut staged, &saved)?;
    staged.flush()?;
    staged.as_file().sync_all()?;
    update_credentials(prefix, changes, || {
        staged.persist(path)?;
        Ok(())
    })
}

fn update_credentials(
    prefix: &str,
    changes: BTreeMap<Uuid, Option<&str>>,
    publish: impl FnOnce() -> Result<()>,
) -> Result<()> {
    let mut updates = Vec::new();
    for (id, key) in changes {
        if key.is_some_and(|value| !google::valid_key(value)) {
            return Err("Google API key มีรูปแบบไม่ถูกต้อง".into());
        }
        let target = credential_target(prefix, id);
        let old = credential::read(&target)?;
        if old.as_deref() != key {
            updates.push((target, old, key));
        }
    }
    let mut updated = 0;
    let result = (|| {
        for (target, _, key) in &updates {
            credential::write(target, *key)?;
            updated += 1;
        }
        publish()
    })();
    if result.is_err() {
        let mut rollback_failed = false;
        for (target, old, _) in updates[..updated].iter().rev() {
            rollback_failed |= credential::write(target, old.as_deref()).is_err();
        }
        if rollback_failed {
            return Err(
                "บันทึกการตั้งค่าไม่สำเร็จและคืน API key เดิมไม่ครบ · ตรวจ Credential Manager".into(),
            );
        }
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn old_ocr_overview_setting_does_not_enable_visual_translation() -> Result<()> {
        let prefs: Preferences = serde_json::from_str(r#"{"read_overview":true}"#)?;
        assert!(prefs.read_overview);
        assert!(!prefs.translate_page_image);
        let prefs: Preferences = serde_json::from_str(r#"{"translate_page_image":true}"#)?;
        assert!(!prefs.read_overview);
        assert!(prefs.translate_page_image);
        Ok(())
    }

    #[test]
    fn loads_single_connection_and_validates_profiles_and_independent_reading_options() -> Result<()>
    {
        let folder = tempfile::tempdir()?;
        let path = folder.path().join("google.json");
        fs::write(
            &path,
            r#"{"model":"gemini-3.8-flash","thinking":"high","timeout_seconds":480}"#,
        )?;
        let mut prefs = read_preferences(&path)?;
        assert_eq!(prefs.reader(), ("gemini-3.8-flash", "high"));
        assert!(prefs.language == google::Language::Thai);
        assert_eq!(
            (
                prefs.timeout_seconds,
                prefs.image_request_mib,
                prefs.crops_per_request
            ),
            (480, 8, 4)
        );
        assert_eq!(prefs.active_profile, Uuid::nil());
        assert_eq!(
            credential_target("fixture", prefs.active_profile),
            "fixture"
        );

        prefs.reading_model = "gemini-3.1-flash-lite".into();
        prefs.reading_thinking = Some("minimal".into());
        prefs.check()?;
        assert_eq!(prefs.reader(), ("gemini-3.1-flash-lite", "minimal"));
        assert_eq!(prefs.thinking, "high");

        prefs.reading_model = "gemini-3-pro".into();
        prefs.adjust_thinking();
        assert_eq!(prefs.reader(), ("gemini-3-pro", "low"));
        prefs.check()?;

        let another = Uuid::new_v4();
        prefs.active_profile = another;
        assert!(prefs.check().is_err());
        prefs.profiles.push(Profile {
            id: another,
            name: "Studio".into(),
        });
        prefs.check()?;
        prefs.profiles.push(Profile {
            id: Uuid::new_v4(),
            name: " studio ".into(),
        });
        assert!(prefs.check().is_err());
        Ok(())
    }

    #[cfg(windows)]
    #[test]
    fn saves_isolated_credentials_deletes_only_the_confirmed_target_and_rejects_stale_saves()
    -> Result<()> {
        let folder = tempfile::tempdir()?;
        let path = folder.path().join("google.json");
        let mut prefs = read_preferences(&path)?;
        let initial = prefs.clone();
        let prefix = format!("{}.Test.{}", credential::GOOGLE, Uuid::new_v4());
        let id = Uuid::new_v4();
        let other_target = credential_target(&prefix, id);
        let result = (|| {
            credential::write(&prefix, Some("fixture-old-key"))?;
            prefs.profiles.push(Profile {
                id,
                name: "Studio".into(),
            });
            prefs.active_profile = id;
            prefs.language = google::Language::Japanese;
            prefs.model = "gemini-3.8-flash".into();
            prefs.reading_model = "gemini-3.1-flash-lite".into();
            prefs.reading_thinking = Some("minimal".into());
            let keys = BTreeMap::from([(id, Some("fixture-second-key".into()))]);
            save_preferences(&path, &initial, &prefs, &prefix, &keys)?;
            assert!(
                save_preferences(
                    &path,
                    &initial,
                    &prefs,
                    &prefix,
                    &BTreeMap::from([(Uuid::nil(), Some("stale-key".into()))])
                )
                .is_err()
            );
            let serialized = fs::read_to_string(&path)?;
            assert!(
                !serialized.contains("fixture-old-key")
                    && !serialized.contains("fixture-second-key")
            );
            let saved = read_preferences(&path)?;
            assert_eq!(saved.active_profile, id);
            assert!(client_for_profile(&saved, &prefix, Uuid::nil())?.is_some());
            assert!(saved.language == google::Language::Japanese);
            assert_eq!(saved.reader(), ("gemini-3.1-flash-lite", "minimal"));
            if credential::read(&prefix)?.as_deref() != Some("fixture-old-key")
                || credential::read(&other_target)?.as_deref() != Some("fixture-second-key")
            {
                return Err("saved fixture credentials were not isolated".into());
            }
            prefs.active_profile = Uuid::nil();
            prefs.profiles.retain(|profile| profile.id.is_nil());
            save_preferences(&path, &saved, &prefs, &prefix, &BTreeMap::new())?;
            assert!(credential::read(&other_target)?.is_none());
            let after = read_preferences(&path)?;
            assert_eq!(after.active_profile, Uuid::nil());
            assert!(client_for_profile(&after, &prefix, id)?.is_none());
            if credential::read(&prefix)?.as_deref() != Some("fixture-old-key") {
                return Err("profile deletion changed the remaining credential".into());
            }
            Ok(())
        })();
        credential::write(&prefix, None)?;
        credential::write(&other_target, None)?;
        result
    }

    #[cfg(windows)]
    #[test]
    fn restores_both_credentials_when_settings_publication_fails() -> Result<()> {
        let prefix = format!("{}.Test.{}", credential::GOOGLE, Uuid::new_v4());
        let id = Uuid::new_v4();
        let other_target = credential_target(&prefix, id);
        let result = (|| {
            credential::write(&prefix, Some("fixture-first"))?;
            credential::write(&other_target, Some("fixture-second"))?;
            let failed = update_credentials(
                &prefix,
                BTreeMap::from([(Uuid::nil(), Some("fixture-updated")), (id, None)]),
                || {
                    if credential::read(&prefix)?.as_deref() != Some("fixture-updated")
                        || credential::read(&other_target)?.is_some()
                    {
                        return Err("fixture did not reach the publication boundary".into());
                    }
                    Err("publish blocked".into())
                },
            );
            assert_eq!(failed.unwrap_err().to_string(), "publish blocked");
            if credential::read(&prefix)?.as_deref() != Some("fixture-first")
                || credential::read(&other_target)?.as_deref() != Some("fixture-second")
            {
                return Err("fixture credentials were not restored".into());
            }
            Ok(())
        })();
        credential::write(&prefix, None)?;
        credential::write(&other_target, None)?;
        result
    }
}
