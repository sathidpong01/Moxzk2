# แผนพัฒนาเพิ่มเติม: สถาปัตยกรรมไฟล์ Save ใหม่ (Moxzk Project v3)

> **สถานะ**: แผนพัฒนาเพิ่มเติม (Additional Track) นอกแผนหลัก ตามความต้องการของเจ้าของโปรเจกต์ (16 ตุลาคม 2026)  
> **เป้าหมาย**: เพิ่มระบบตรวจจับเวอร์ชันไฟล์ `.mxpr`, รองรับการเปิดไฟล์เก่าจาก Python ทุกรุ่น (v1/v2), ออกแบบโครงสร้างไฟล์ save ใหม่ (v3) ที่เหมาะกับภาษา Rust (ละเอียดแบบแยกเลเยอร์คล้าย Photocraft), และกำหนดให้ไฟล์ save หลักในการบันทึกใหม่เป็นโครงสร้าง v3 ทั้งหมด

---

## สรุปภาพรวมข้อกำหนด 5 ข้อ

| ลำดับ | ข้อกำหนดจากเจ้าของ | แนวทางการออกแบบและพัฒนา |
|---|---|---|
| **1** | **ตรวจจับเวอร์ชันไฟล์ save `.mxpr`** | สร้าง `ProjectFormatSniffer` ตรวจสอบ Magic bytes, Table schema และ Container structure เพื่อระบุเวอร์ชันได้อย่างแม่นยำ (v1-ZIP, v2-interim, v2-multi-table, v3-Rust) |
| **2** | **เปิดไฟล์เวอร์ชันเก่าจาก Python ได้** | รักษาและปรับปรุง Native Legacy Reader เพื่อแปลงข้อมูลจาก Python v1 (`state.msgpack` ใน ZIP) และ v2 (`.mxpr` SQLite) เข้าสู่ Universal In-Memory Document Model โดยไม่สูญเสียข้อมูลแม้แต่ฟิลด์เดียว |
| **3** | **พัฒนาไฟล์ save ใหม่สำหรับ Rust / คล้าย Photocraft** | ออกแบบโครงสร้าง **Moxzk Project v3 (`.mxpr` v3)**: แยก Manifest, แยก Page Data รายหน้า, แยก Text/Vector Layers, แยก Inpaint Patches, และจัดเก็บรูปภาพแบบ Content-Addressed Blobs (SHA-256) |
| **4** | **เมื่อบันทึกใหม่ ต้องเป็นโครงสร้างใหม่เสมอ** | เมื่อสั่ง Save หรือ Save As ตัว Writer จะแปลงข้อมูลทั้งหมดลงในรูปแบบ v3 เสมอ พร้อมกลไก Atomic Temp-and-Replace ป้องกันไฟล์เสียหาย |
| **5** | **ไฟล์ save หลักต้องเป็นตัวใหม่ที่ออกแบบมา** | กำหนดให้ v3 เป็น Canonical Format หลักของแอป Rust สำหรับ New Project, Save, Reopen และ CI tests โดยจัด v1/v2 เป็น Legacy Read-Only Import Formats |

---

## 1. การตรวจจับเวอร์ชันของไฟล์ `.mxpr` (Version Sniffing Matrix)

ปัจจุบันในระบบมีไฟล์เซฟที่สร้างขึ้นในประวัติการพัฒนาของ Moxzk ดังนี้:
1. **v1.0 (Legacy Python ZIP)**: ไฟล์ ZIP ที่ภายในมี `state.msgpack`, โฟลเดอร์ `unique_images/` และ `unique_patches/`
2. **v2.0 Interim (Single-blob SQLite)**: ไฟล์ SQLite ที่มีตาราง `project_state` และเก็บข้อมูลทั้งหมดในคอลัมน์ `state_blob` ก้อนเดียว
3. **v2.0 Multi-table (Current SQLite)**: ไฟล์ SQLite ที่มีตาราง `meta`, `project_manifest`, `page_state`, `blobs`, `source_fingerprints` (ระบุ `project_format_version = '2'`)
4. **v3.0 (Target Rust Native / Photocraft-style Container)**: รูปแบบใหม่ที่แยกเลเยอร์และเพจชัดเจน

### แผนผังการตรวจจับ (Sniffing Logic)

```
                            [ อ่าน 16 ไบต์แรกของไฟล์ ]
                                        │
           ┌────────────────────────────┴────────────────────────────┐
           ▼                                                         ▼
   Magic = `PK\x03\x04`                                     Magic = `SQLite format 3\0`
    (ZIP-based Container)                                       (SQLite Database)
           │                                                         │
   ตรวจ Central Directory                                    ตรวจสอบ SQLite Tables
           │                                                         │
   ┌───────┴───────┐                                         ┌───────┴───────┐
   ▼               ▼                                         ▼               ▼
มี `moxzk.json`  มี `state.msgpack`                     มีตาราง `meta`      มีตาราง `project_state`
หรือ `manifest`         │                               และระบุ version=2     และคอลัมน์ `state_blob`
   │               ▼                                         │               ▼
   │          [ v1.0 Legacy ]                                ▼          [ v2.0 Interim ]
   ▼                                                   [ v2.0 SQLite ]
[ v3.0 Rust Native ]
```

### โครงสร้างข้อมูล Rust สำหรับผลการตรวจจับ
```rust
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ProjectFormatVersion {
    V1LegacyZip,
    V2InterimSqlite,
    V2MultiTableSqlite,
    V3RustNative,
    Unknown,
}

pub struct ProjectFormatInfo {
    pub version: ProjectFormatVersion,
    pub container: &'static str,
    pub schema_version: String,
    pub is_legacy: bool,
    pub page_count: Option<usize>,
    pub requires_migration: bool,
}
```

---

## 2. การเปิดและอ่านไฟล์เก่าจาก Python (Backward Compatibility)

### หลักการคงความสมบูรณ์ของข้อมูล (Data Preservation)
1. **Zero Data Loss**: แปลงข้อมูลจากโครงสร้างเก่าเข้าสู่ In-Memory State ของ Rust โดยยังคง:
   - ข้อความต้นฉบับ (source text), ข้อความแปล (translation)
   - ฟอนต์, ขนาด, สี, การจัดชิดขอบ (alignment), ทิศทาง (direction), ระยะบรรทัด (line spacing)
   - ขอบตัวหนังสือ (outlines) ทั้งแบบ Full Document และ Selection Outlines
   - มุมหมุน (rotation), กล่องคำพูด (bubble_xyxy), ตำแหน่งกล่อง (xyxy)
   - ภาพ Patch ลบคำ (inpaint patches) และภาพต้นฉบับ
   - ข้อมูล Story Context, Glossary, และโมเดล AI ที่เคยเลือกไว้
2. **Preserve Unknown Fields**: ข้อมูลส่วนขยายหรือ metadata ของ Python ที่ Rust ยังไม่ได้นำมาใช้ใน UI จะถูกเก็บไว้ใน `legacy_metadata` เพื่อไม่ให้ข้อมูลสูญหายเมื่อบันทึกเป็น v3
3. **No External Python Dependency**: ตัวอ่านไฟล์เก่าทั้งหมดทำงานด้วย **Pure Native Rust** (`rusqlite` + `rmpv` + `zip`) ไม่ต้องเรียก Python runtime

---

## 3. การออกแบบสถาปัตยกรรมไฟล์ Save ใหม่ (Moxzk Project v3)

โครงสร้าง v3 ได้รับแรงบันดาลใจจากสถาปัตยกรรม Container ของ Photocraft และความต้องการเฉพาะทางของ Moxzk (การแปลการ์ตูนหลายหน้าและการจัดการ Layer ที่รวดเร็ว):

### โครงสร้างภายในของไฟล์ `.mxpr` (v3)

ไฟล์ `.mxpr` v3 จะเป็น Container Archive (ZIP package พร้อม Zip Directory ที่ Optimized หรือ Folder Package ในโหมด Dev) ที่มีโครงสร้างดังนี้:

```text
project.mxpr (Container)
├── moxzk.json                  # Top-level manifest ของโปรเจกต์
├── pages/                      # ข้อมูลระดับหน้า แยกแต่ละไฟล์เพื่อความเร็วและ modularity
│   ├── page_0000.json          # ข้อมูลพื้นฐานของหน้า 0 (ขนาด, hash ภาพ, ภาษา)
│   ├── page_0000_text.json     # เลเยอร์ตัวอักษรทั้งหมดของหน้า 0
│   ├── page_0000_clean.json    # เลเยอร์การลบคำและ Inpaint patches ของหน้า 0
│   ├── page_0001.json
│   ├── page_0001_text.json
│   └── page_0001_clean.json
├── blobs/                      # คลังเก็บ Raw Assets แบบ Content-Addressed (SHA-256)
│   ├── a1b2c3d4...webp         # ไฟล์ภาพต้นฉบับ (Deduplicated)
│   ├── e5f60718...png          # ไฟล์ภาพ Patch การคลีน (Deduplicated)
│   └── ...
└── meta/
    └── preserved_tags.json     # เก็บ Custom/Legacy Metadata สำหรับความเข้ากันได้
```

### รายละเอียด Schema ของไฟล์หลัก

#### 1) `moxzk.json` (Project Manifest)
```json
{
  "format_version": "3.0",
  "generator": "Moxzk Rust Native 3.0",
  "created_at": "2026-10-16T22:00:00Z",
  "modified_at": "2026-10-16T22:30:00Z",
  "project_title": "Passing love",
  "page_order": [
    "page_0000",
    "page_0001",
    "page_0002"
  ],
  "languages": {
    "default_source": "ja",
    "default_target": "th"
  },
  "translation_context": {
    "glossary": "",
    "story_memory": "",
    "auto_story_memory": false,
    "llm_model": "gemma4:31b-cloud"
  }
}
```

#### 2) `pages/page_0000.json` (Page Record)
```json
{
  "page_id": "page_0000",
  "ordinal": 0,
  "original_file_name": "01.png",
  "dimensions": {
    "width": 1075,
    "height": 1518
  },
  "source_image_blob": "88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5",
  "languages": {
    "source": "ja",
    "target": "th"
  }
}
```

#### 3) `pages/page_0000_text.json` (Text Layers & Typography)
```json
{
  "version": "3.0",
  "text_blocks": [
    {
      "id": "block_001",
      "z_order": 0,
      "bounds": [120, 340, 180, 220],
      "bubble_bounds": [115, 330, 190, 235],
      "source_text": "こんにちは",
      "translation": "สวัสดีครับ",
      "rendered_html": "<p style=\"font-family:Tahoma;font-size:24pt;color:#000000\">สวัสดีครับ</p>",
      "style": {
        "font_family": "Tahoma",
        "font_size": 24.0,
        "text_color": "#000000",
        "bold": false,
        "italic": false,
        "underline": false,
        "alignment": 4,
        "direction": 0,
        "line_spacing": 1.25,
        "rotation": 0.0,
        "emotion": "normal"
      },
      "outlines": [
        {
          "type": "full_document",
          "start": 0,
          "end": 9,
          "color": "#ffffff",
          "width": 3.0
        }
      ]
    }
  ]
}
```

#### 4) `pages/page_0000_clean.json` (Inpaint Patches)
```json
{
  "version": "3.0",
  "patches": [
    {
      "id": "patch_001",
      "bounds": [115, 330, 190, 235],
      "png_blob_hash": "3f1a29b47e8c1092a488f28c502b4129e92841029c7821bc1920831092a83109"
    }
  ]
}
```

### ข้อดีของโครงสร้าง v3 เมื่อเทียบกับ SQLite v2
1. **เป็นมิตรกับ Rust (Zero-Cost Serde)**: ข้อมูลทุกหน้า serialize/deserialize ตรงเข้า struct ของ Rust ได้ทันทีโดยไม่ต้องแกะ MsgPack maps ซ้อนกันหลายชั้น
2. **Streaming & Lazy Loading**: โหลดเฉพาะหน้าที่ผู้ใช้กำลังดู โดยอ่านเฉพาะ `page_XXXX.json` และ blob ที่เกี่ยวข้อง ไม่ต้องโหลด MessagePack ของทั้ง 88 หน้าขึ้น RAM พร้อมกัน
3. **Atomic File Safety**: ใช้เทคนิค `AtomicFs` ของ Photocraft (เขียนไฟล์ลง `.mxpr.tmp` -> flush sync_all -> rename ทับ) ทำให้ปลอดภัยจากการปิดโปรแกรมกะทันหัน
4. **ความโปร่งใสและตรวจสอบง่าย (Debuggability)**: ผู้ใช้หรือผู้พัฒนาสามารถเปิดดูไฟล์ JSON และภาพใน archive ด้วยโปรแกรมทั่วไปเพื่อตรวจสอบความถูกต้องได้

---

## 4. กลไกการย้ายข้อมูลอัตโนมัติเมื่อบันทึก (Save Migration Workflow)

```
[ ผู้ใช้กด Save / Ctrl+S ]
           │
           ▼
[ ตรวจสอบ format ต้นทางของไฟล์ ]
           │
  ┌────────┴──────────────────────────┐
  ▼                                   ▼
[ ไฟล์เดิมเป็น v1 หรือ v2 ]       [ ไฟล์เดิมเป็น v3 อยู่แล้ว ]
  │                                   │
  ├─ 1. สร้าง Backup ไฟล์เดิม          └─ บันทึกลง Temp file (.mxpr.tmp)
  │     (เช่น `project.mxpr.v2.bak`)            │
  │                                            │
  ├─ 2. ทำการ Convert ข้อมูลใน RAM              │
  │     เข้าสู่ v3 Document Structure          │
  │                                            │
  └─ 3. บันทึกลง Temp file (.mxpr.tmp)         │
           │                                   │
           └──────────────────┬────────────────┘
                              ▼
        [ Flush & fsync ข้อมูลลงดิสก์ ]
                              ▼
   [ Atomic Rename / Replace ไปยังไฟล์เป้าหมาย ]
                              ▼
            [ อัปเดตสถานะ Project เป็น v3 สำเร็จ ]
```

---

## 5. แผนการดำเนินงานและ Milestones (Implementation Steps)

### Phase A: Sniffer & Inspection Tooling
- [ ] พัฒนาฟังก์ชัน `detect_project_version(path: &Path) -> Result<ProjectFormatInfo>` ใน `rust/spikes/storage/src/sniffer.rs`
- [ ] เพิ่ม Unit tests สำหรับตรวจจับไฟล์จริง: `Passing love.mxpr` (v2), synthetic v1 (ZIP), synthetic v2 (Interim), และ v3
- [ ] สร้าง CLI subcommand `moxzk inspect <file.mxpr>` แสดงเวอร์ชันและสถิติข้อมูล

### Phase B: v3 Format Data Structures & Serde
- [ ] กำหนด Rust Typed Structs ใน `rust/spikes/storage/src/v3/mod.rs` (Manifest, PageRecord, TextBlock, CleanPatch)
- [ ] เขียน Serializer / Deserializer ด้วย `serde_json` และ `zip`
- [ ] พัฒนาโมดูล `AtomicWriter` สำหรับเขียน ZIP container แบบ safe atomic replacement

### Phase C: Dual-Engine Reader & Conversion Pipeline
- [ ] สร้าง Converter จาก `PageSnapshot` (v1/v2 neutral representation) -> `v3::PageRecord`
- [ ] ทดสอบ Roundtrip: เปิดไฟล์เก่า v2 (Passing love.mxpr 88 หน้า) -> แปลงเป็น v3 -> บันทึกเป็น `.mxpr` ใหม่ -> เปิดกลับมาเทียบพิกเซลและข้อความว่าเหมือนเดิม 100%

### Phase D: Native App Integration
- [ ] ปรับแก้ `App::save_project` และ `DocumentPage::save` ใน `rust/app/src/main.rs`:
  - ให้การบันทึกใหม่ทุกครั้งส่งออกเป็น v3 format
  - มี option สำรองไฟล์เดิม `.bak` หากผู้ใช้เซฟทับไฟล์ v1/v2
- [ ] อัปเดต New Project flow ให้สร้างไฟล์เริ่มต้นเป็น v3
- [ ] รันชุดทดสอบ regression และบันทึกหลักฐานลงใน `docs/rust-migration/PROGRESS.md`
