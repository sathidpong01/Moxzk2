use crate::{document::Result, ocr::Reader};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use uuid::Uuid;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Policy {
    Skip,
    Review,
    #[default]
    Automatic,
}

impl Policy {
    pub const ALL: [Self; 3] = [Self::Skip, Self::Review, Self::Automatic];

    pub fn label(self) -> &'static str {
        match self {
            Self::Skip => "ข้าม",
            Self::Review => "ตรวจผลก่อนใช้",
            Self::Automatic => "อัตโนมัติ",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Step {
    Detect,
    Read,
    Translate,
    Clean,
    Fit,
}

impl Step {
    pub const ALL: [Self; 5] = [
        Self::Detect,
        Self::Read,
        Self::Translate,
        Self::Clean,
        Self::Fit,
    ];

    pub fn label(self) -> &'static str {
        match self {
            Self::Detect => "ตรวจกรอบ",
            Self::Read => "อ่านต้นฉบับ",
            Self::Translate => "แปลภาษา",
            Self::Clean => "ลบข้อความต้นฉบับ",
            Self::Fit => "จัดข้อความให้พอดี",
        }
    }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Traversal {
    #[default]
    ByStage,
    ByPage,
}

impl Traversal {
    pub fn label(self) -> &'static str {
        match self {
            Self::ByStage => "ทีละขั้น",
            Self::ByPage => "ทีละหน้า",
        }
    }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Deserialize, Serialize)]
#[serde(default, deny_unknown_fields)]
pub struct Recipe {
    pub detect: Policy,
    pub read: Policy,
    pub translate: Policy,
    pub clean: Policy,
    pub fit: Policy,
    pub reader: Reader,
    pub read_overview: bool,
    pub translate_page_image: bool,
    pub traversal: Traversal,
}

impl Recipe {
    pub fn policy(&mut self, step: Step) -> &mut Policy {
        match step {
            Step::Detect => &mut self.detect,
            Step::Read => &mut self.read,
            Step::Translate => &mut self.translate,
            Step::Clean => &mut self.clean,
            Step::Fit => &mut self.fit,
        }
    }

    pub fn for_step(mut self, step: Step) -> Policy {
        *self.policy(step)
    }

    pub fn has_work(mut self) -> bool {
        Step::ALL
            .into_iter()
            .any(|step| *self.policy(step) != Policy::Skip)
    }
}

#[derive(Debug, PartialEq, Eq)]
pub(crate) enum ResultState {
    Waiting,
    Working,
    Review,
    Applied,
    NoInput,
    Stale,
    Failed(String),
    Skipped,
}

impl ResultState {
    pub fn label(&self) -> &str {
        match self {
            Self::Waiting => "รอทำงาน",
            Self::Working => "กำลังทำงาน",
            Self::Review => "รอตรวจ",
            Self::Applied => "ใช้ผลแล้ว",
            Self::NoInput => "ไม่มีงานในขั้นนี้",
            Self::Stale => "ข้าม · ข้อมูลเปลี่ยน",
            Self::Failed(_) => "ไม่สำเร็จ",
            Self::Skipped => "ไม่ใช้ผล",
        }
    }
}

#[derive(Debug)]
pub(crate) struct Job {
    pub page: Uuid,
    pub label: String,
    pub step: Step,
    pub state: ResultState,
}

pub(crate) fn plan(pages: &[(Uuid, String)], recipe: Recipe) -> Result<Vec<Job>> {
    let mut seen = HashSet::new();
    if pages.is_empty()
        || pages.len() > 1000
        || !recipe.has_work()
        || pages.iter().any(|(id, _)| id.is_nil() || !seen.insert(*id))
    {
        return Err("เลือก 1–1,000 หน้าและอย่างน้อยหนึ่งขั้นตอน".into());
    }
    let mut jobs = Vec::new();
    let mut push = |(page, label): &(Uuid, String), step| {
        if recipe.for_step(step) != Policy::Skip {
            jobs.push(Job {
                page: *page,
                label: label.clone(),
                step,
                state: ResultState::Waiting,
            });
        }
    };
    match recipe.traversal {
        Traversal::ByStage => {
            for step in Step::ALL {
                for page in pages {
                    push(page, step);
                }
            }
        }
        Traversal::ByPage => {
            for page in pages {
                for step in Step::ALL {
                    push(page, step);
                }
            }
        }
    }
    Ok(jobs)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn workflow_plan_preserves_page_order_and_excludes_skipped_steps() -> Result<()> {
        let first = Uuid::new_v4();
        let second = Uuid::new_v4();
        let pages = [(first, "First".into()), (second, "Second".into())];
        let mut recipe = Recipe {
            detect: Policy::Skip,
            translate: Policy::Skip,
            clean: Policy::Skip,
            ..Recipe::default()
        };
        let order = |recipe| -> Result<Vec<_>> {
            Ok(plan(&pages, recipe)?
                .into_iter()
                .map(|job| (job.page, job.step))
                .collect())
        };
        assert_eq!(
            order(recipe)?,
            [
                (first, Step::Read),
                (second, Step::Read),
                (first, Step::Fit),
                (second, Step::Fit)
            ]
        );
        recipe.traversal = Traversal::ByPage;
        assert_eq!(
            order(recipe)?,
            [
                (first, Step::Read),
                (first, Step::Fit),
                (second, Step::Read),
                (second, Step::Fit)
            ]
        );
        Ok(())
    }
}
