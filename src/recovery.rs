use crate::{
    document::Result,
    project::{self, ProjectPage, SaveMetadata, SavedProject},
};
use std::{
    env,
    fs::{self, File, Metadata, OpenOptions, TryLockError},
    io::{self, Read},
    path::{Path, PathBuf},
    time::SystemTime,
};
use uuid::Uuid;

const DRAFT: &str = "draft.mzk";
const LEASE: &str = "session.lock";
const TITLE: &str = "title.txt";
const DISCARDED: &str = "discarded";

pub fn root() -> Option<PathBuf> {
    if let Some(override_path) =
        env::var_os("MOXZK_RUST_RECOVERY_DIR").filter(|path| !path.is_empty())
    {
        return Some(override_path.into());
    }
    env::var_os("LOCALAPPDATA")
        .filter(|path| !path.is_empty())
        .map(|base| {
            PathBuf::from(base)
                .join("Moxzk")
                .join("Rust")
                .join("recovery")
        })
}

pub fn owns_path(root: &Path, path: &Path) -> bool {
    let Ok(root) = root.canonicalize() else {
        return false;
    };
    path.canonicalize()
        .is_ok_and(|absolute| absolute.starts_with(&root))
        || path
            .parent()
            .and_then(|parent| parent.canonicalize().ok())
            .is_some_and(|parent| parent.starts_with(root))
}

pub struct Entry {
    pub id: Uuid,
    pub title: String,
    pub updated: SystemTime,
    pub size: u64,
}

pub struct Slot {
    pub id: Uuid,
    pub title: String,
    directory: PathBuf,
    _lease: File,
}

impl Slot {
    pub fn create(root: &Path, title: &str) -> Result<Self> {
        fs::create_dir_all(root)?;
        let id = Uuid::new_v4();
        let directory = root.canonicalize()?.join(id.simple().to_string());
        fs::create_dir(&directory)?;
        let lease = OpenOptions::new()
            .read(true)
            .write(true)
            .create_new(true)
            .open(directory.join(LEASE))?;
        lease.try_lock()?;
        let title: String = title
            .chars()
            .filter(|ch| !ch.is_control())
            .take(160)
            .collect();
        fs::write(directory.join(TITLE), &title)?;
        Ok(Self {
            id,
            title,
            directory,
            _lease: lease,
        })
    }

    pub fn path(&self) -> PathBuf {
        self.directory.join(DRAFT)
    }

    pub fn claim(root: &Path, id: Uuid) -> Result<Self> {
        let directory = root.canonicalize()?.join(id.simple().to_string());
        let lease = lock_existing(&directory)?.ok_or("สำเนานี้กำลังใช้งานโดยหน้าต่างอื่นหรือไม่มีอยู่แล้ว")?;
        let title = read_title(&directory);
        Ok(Self {
            id,
            title,
            directory,
            _lease: lease,
        })
    }

    pub fn checkpoint<'a>(
        &self,
        pages: &[ProjectPage],
        metadata: impl Into<SaveMetadata<'a>>,
        source: Option<&SavedProject>,
        previous: Option<SavedProject>,
    ) -> Result<SavedProject> {
        match previous {
            Some(saved) => project::save_with_source(saved, pages, metadata, source),
            None => project::save_new(&self.path(), pages, metadata, source),
        }
    }

    pub fn discard(&self) -> Result<()> {
        if !regular_directory(&self.directory) {
            return Err("ตำแหน่งสำเนากู้คืนไม่ถูกต้อง".into());
        }
        // A finalized Save or confirmed discard must stay retired even if Windows still has the draft open.
        let discarded = self.directory.join(DISCARDED);
        let _ = File::create_new(&discarded).and_then(|file| file.sync_all());
        // Only remove this slot's known files while its lease is held.
        for name in [DRAFT, "draft.mzk-journal", "draft.mzk-wal", "draft.mzk-shm"] {
            match fs::remove_file(self.directory.join(name)) {
                Ok(()) => {}
                Err(error) if error.kind() == io::ErrorKind::NotFound => {}
                Err(error) => return Err(error.into()),
            }
        }
        let _ = fs::remove_file(self.directory.join(TITLE));
        let _ = fs::remove_file(discarded);
        let _ = fs::remove_file(self.directory.join(LEASE));
        let _ = fs::remove_dir(&self.directory);
        Ok(())
    }
}

pub fn abandoned(root: &Path) -> Result<Vec<Entry>> {
    let dir = match fs::read_dir(root) {
        Ok(dir) => dir,
        Err(error) if error.kind() == io::ErrorKind::NotFound => return Ok(Vec::new()),
        Err(error) => return Err(error.into()),
    };
    let mut entries = Vec::new();
    for child in dir {
        let child = child?;
        let name = child.file_name();
        let Some(name) = name.to_str() else { continue };
        let Ok(id) = Uuid::parse_str(name) else {
            continue;
        };
        if id.is_nil() || id.simple().to_string() != name {
            continue;
        }
        let path = child.path();
        let Ok(Some(_lease)) = lock_existing(&path) else {
            continue;
        };
        let meta = fs::symlink_metadata(path.join(DRAFT))?;
        entries.push(Entry {
            id,
            title: read_title(&path),
            updated: meta.modified().unwrap_or(SystemTime::UNIX_EPOCH),
            size: meta.len(),
        });
    }
    entries.sort_by(|left, right| {
        right
            .updated
            .cmp(&left.updated)
            .then(left.id.cmp(&right.id))
    });
    Ok(entries)
}

fn lock_existing(directory: &Path) -> Result<Option<File>> {
    if !regular_directory(directory)
        || !regular_file(&directory.join(DRAFT))
        || !regular_file(&directory.join(LEASE))
        || regular_file(&directory.join(DISCARDED))
    {
        return Ok(None);
    }
    let lease = OpenOptions::new()
        .read(true)
        .write(true)
        .open(directory.join(LEASE))?;
    match lease.try_lock() {
        Ok(())
            if regular_file(&directory.join(DRAFT))
                && !regular_file(&directory.join(DISCARDED)) =>
        {
            Ok(Some(lease))
        }
        Ok(()) | Err(TryLockError::WouldBlock) => Ok(None),
        Err(error) => Err(error.into()),
    }
}

fn regular_directory(path: &Path) -> bool {
    fs::symlink_metadata(path).is_ok_and(|meta| meta.is_dir() && !reparse(&meta))
}

fn regular_file(path: &Path) -> bool {
    fs::symlink_metadata(path).is_ok_and(|meta| meta.is_file() && !reparse(&meta))
}

#[cfg(windows)]
fn reparse(meta: &Metadata) -> bool {
    use std::os::windows::fs::MetadataExt;
    const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x400;
    meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
}

#[cfg(not(windows))]
fn reparse(meta: &Metadata) -> bool {
    meta.file_type().is_symlink()
}

fn read_title(directory: &Path) -> String {
    let file = directory.join(TITLE);
    let mut title = String::new();
    if regular_file(&file)
        && File::open(file)
            .and_then(|input| input.take(1024).read_to_string(&mut title))
            .is_ok()
        && !title.trim().is_empty()
    {
        return title
            .chars()
            .filter(|ch| !ch.is_control())
            .take(160)
            .collect();
    }
    "โปรเจกต์ยังไม่ได้บันทึก".into()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::document::{Lettering, SourceRegion};
    use crate::ocr::Reader;
    use image::RgbaImage;
    use std::sync::Arc;

    fn import(root: &Path, name: &str) -> Result<ProjectPage> {
        let file = root.join(name);
        RgbaImage::new(300, 240).save(&file)?;
        ProjectPage::import(&file)
    }

    #[test]
    fn lease_releases_after_exit_and_restored_copy_preserves_the_saved_project() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let root = dir.path().join("recovery");
        let original = dir.path().join("ต้นทาง.mzk");
        let page = import(dir.path(), "ต้นฉบับ.png")?;
        project::save_new(&original, &[page], Reader::default(), None)?;
        let original_bytes = fs::read(&original)?;
        let (mut pages, saved) = project::open(&original)?;
        let mut lettering = Lettering::at(300, 240, 20, 20);
        lettering.text = "แก้คำก่อนโปรแกรมปิด".into();
        pages[0].lettering.push(lettering.clone());

        let live = Slot::create(&root, "ต้นทาง.mzk")?;
        let story = Arc::new(crate::story::Story {
            notes: "บันทึกจากฉบับกู้คืน".into(),
            glossary: "A → เอ".into(),
            ..Default::default()
        });
        let first = live.checkpoint(&pages, (Reader::English, &story), Some(&saved), None)?;
        let second_story = Arc::new(crate::story::Story {
            notes: "แก้บริบทในรอบถัดไป".into(),
            glossary: story.glossary.clone(),
            ..Default::default()
        });
        live.checkpoint(
            &pages,
            (Reader::Chinese, &second_story),
            Some(&saved),
            Some(first),
        )?;
        assert_eq!(project::open(&live.path())?.1.story, second_story);
        let id = live.id;
        let checkpoint_path = live.path();
        assert!(abandoned(&root)?.is_empty());
        assert!(Slot::claim(&root, id).is_err());
        drop(live);

        let mut found = abandoned(&root)?;
        assert_eq!(found.len(), 1);
        assert_eq!(found.remove(0).id, id);
        let resumed = Slot::claim(&root, id)?;
        assert!(abandoned(&root)?.is_empty());
        let (restored, backing) = project::open(&resumed.path())?;
        assert_eq!(restored[0].lettering.as_slice(), &[lettering.clone()]);
        assert_eq!(backing.reader, Reader::Chinese);
        let new_path = dir.path().join("งานกู้คืนแล้ว.mzk");
        project::save_new(&new_path, &restored, backing.reader, Some(&backing))?;
        assert!(
            project::save_new(
                &checkpoint_path,
                &restored,
                Reader::default(),
                Some(&backing)
            )
            .is_err()
        );
        resumed.discard()?;
        assert!(!checkpoint_path.exists());
        assert_eq!(fs::read(original)?, original_bytes);
        let (copied, reopened) = project::open(&new_path)?;
        assert_eq!(copied[0].lettering, [lettering]);
        assert_eq!(reopened.reader, Reader::Chinese);
        assert!(abandoned(&root)?.is_empty());
        Ok(())
    }

    #[test]
    fn next_checkpoint_updates_order_and_adds_artwork_from_a_manual_save() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let root = dir.path().join("recovery");
        let original = dir.path().join("งาน.mzk");
        let first = import(dir.path(), "หน้าแรก.png")?;
        let id = first.id;
        let source = project::save_new(&original, &[first], Reader::default(), None)?;
        let (mut pages, _) = project::open(&original)?;
        let slot = Slot::create(&root, "งาน.mzk")?;
        let checkpoint = slot.checkpoint(&pages, Reader::default(), Some(&source), None)?;

        let second = import(dir.path(), "หน้าที่เพิ่ม.png")?;
        let second_id = second.id;
        pages.insert(0, second);
        let saved_owner = project::save(source, &pages, Reader::default())?;
        for page in &mut pages {
            page.mark_saved();
        }
        let manual_bytes = fs::read(&original)?;
        let mut lettering = Lettering::at(300, 240, 20, 20);
        lettering.text = "การแก้ไขหลัง Save".into();
        pages[0].lettering.push(lettering.clone());
        let checkpoint = slot.checkpoint(
            &pages,
            Reader::default(),
            Some(&saved_owner),
            Some(checkpoint),
        )?;
        let region = SourceRegion {
            id: Uuid::new_v4(),
            x: 10,
            y: 30,
            width: 50,
            height: 70,
            source: "ข้อความต้นฉบับหลังรอบแรก".into(),
            lettering_id: Some(lettering.id),
            detection: None,
        };
        pages[0].regions.push(region.clone());
        slot.checkpoint(
            &pages,
            Reader::default(),
            Some(&saved_owner),
            Some(checkpoint),
        )?;

        assert_eq!(fs::read(&original)?, manual_bytes);
        let (restored, backing) = project::open(&slot.path())?;
        assert_eq!(
            restored.iter().map(|page| page.id).collect::<Vec<_>>(),
            [second_id, id]
        );
        assert_eq!(restored[0].lettering, [lettering]);
        assert_eq!(restored[0].regions, [region]);
        assert_eq!(
            project::load_artwork(&restored[0], Some(&backing))?
                .pixels
                .dimensions(),
            (300, 240)
        );
        slot.discard()?;
        Ok(())
    }
}
