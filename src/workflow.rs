use crate::ocr::Reader;
use serde::{Deserialize, Serialize};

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

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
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

    pub fn has_work(mut self) -> bool {
        Step::ALL
            .into_iter()
            .any(|step| *self.policy(step) != Policy::Skip)
    }
}
