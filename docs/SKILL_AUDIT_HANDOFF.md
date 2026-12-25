# บันทึกส่งต่องาน Audit (Avalonia 12 & .NET Performance)

เอกสารนี้สรุปสถานะการตรวจและปรับปรุงโค้ด Moxzk Avalonia ตามแนวทาง [สกิล Avalonia](../.agents/skills/avalonia/SKILL.md) และ [สกิลวิเคราะห์ประสิทธิภาพ .NET](../.agents/skills/analyzing-dotnet-performance/SKILL.md) โดยขณะนี้ดำเนินการและตรวจยืนยันครบ **รอบที่ 1–4** แล้ว

---

## 1. บริบทและสถานะล่าสุด

- **Branch:** `main`
- **ช่วง commit ที่ยืนยันรอบ 3–4:** `c8bc47fd..be4349e7` (4 commits, 22 files, +420/-87)
- **แพลตฟอร์มและชุดรุ่นเป้าหมาย:** Windows x64 · `net10.0` · `Avalonia 12.1.5` ([Directory.Build.props](../Directory.Build.props)) · `Semi.Avalonia 12.1.0.2` ([Moxzk.Desktop.csproj](../src/Moxzk.Desktop/Moxzk.Desktop.csproj)) · `.NET SDK 10.0.403` ([global.json](../global.json))
- **เกณฑ์ Audit:** ตรวจเทียบกับ [avalonia](../.agents/skills/avalonia/SKILL.md) และ [analyzing-dotnet-performance](../.agents/skills/analyzing-dotnet-performance/SKILL.md) โดยยึดข้อตกลงใน [AGENTS.md](../AGENTS.md), [APP_FLOW.md](APP_FLOW.md) และ [UI_BASELINE.md](UI_BASELINE.md) (รักษา UI ภาษาไทย, Undo, โฟกัส และรูปแบบไฟล์ `.mzk`/`.moxzk`)

### งานที่ทำเสร็จและผ่านการตรวจแล้ว (รอบที่ 1–4)

> **ผลตรวจยืนยันล่าสุด (`pwsh -File ./scripts/build.ps1` บน `c8bc47fd..be4349e7`, `$env:USERPROFILE\.dotnet` SDK `10.0.403`):**
> - **Build & Restore:** ผ่าน (`Exit code 0`, `5m44s`) · locked restore + Release `-warnaserror` (**0 warnings, 0 errors**)
> - **Build Script Checks (`BuildArtifacts.Tests.ps1`):** **`45 PASS`**
> - **Headless Smoke (`Moxzk.Smoke` เต็มชุด):** **`PASS=56, SKIP=4, FAIL=0`** (4 SKIP เป็นเคสตัวเลือกที่ต้องตั้งตัวแปร/โมเดลภายนอก: `MOXZK_TRANSLATION_TEST_IMAGE` × 3 และ `MOXZK_CLEAN_TEST_MODEL=1` × 1)
> - **Build smoke สำหรับตรวจเฉพาะจุด (`-m:1 -nodeReuse:false`):** **0 warnings, 0 errors** (`11.22s`)
> - **ชุดเฉพาะจุดรอบที่ 3–4 (ผ่านทั้งหมด `EXIT=0`):** `--clean-mask`, `--auto-ocr`, `--thai-layout`, `--google-api` (ครบ 7 sub-checks), `--paint`, `--workspace-native save` (`Inspector dispatch + layout, n=20, median=2.64 ms, p95=3.63 ms`, `Inspector fade: 7 intermediate opacity values, final 1.`), `--workspace-native restore` (31 หน้า), `--page-management` (ครบทั้ง 3 ชุด)
> - **สุขภาพโค้ดที่ตรวจยืนยัน:** `111/113` non-static/non-abstract classes เป็น `sealed` (เหลือเพียง `OcrException` และ `TranslationException`), `0` `x:CompileBindings="False"` และ `0` `new Regex(` / static `Regex.*(` / `RegexOptions.Compiled` ใน `src/`
> - **Artifacts:** publish `artifacts/build/latest/Moxzk.Desktop.exe` และ `Moxzk.Mcp.exe` เรียบร้อย (เก็บกวาดโฟลเดอร์เก่า 4 รายการ / 1.59 GiB)

#### รอบที่ 1 — P0 ความปลอดภัยของ `async void` และทรัพยากรระบบ (10 ไฟล์)
- [x] ดัก exception ใน `async void` event handlers ไม่ให้ทำให้แอปปิดตัวเองกะทันหัน:
  - [MainWindow.Settings.cs](../src/Moxzk.Desktop/MainWindow.Settings.cs) — ครอบ lambda ทั้งหมดด้วย `RunSettingsAction` / `RunSettingsActionAsync` (บันทึก `Trace` + แจ้ง error ภาษาไทยผ่าน `NotifySettings`)
  - [MainWindow.McpIntegration.cs](../src/Moxzk.Desktop/MainWindow.McpIntegration.cs) — ครอบ `clipboard.SetTextAsync(...)` ใน `CopyAntigravityPromptClicked`, `AssistantInstallCopyCommandClicked` และ `CopyMcpConfigAsync` ผ่าน `TrySetClipboardTextAsync` พร้อมแจ้ง Toast ภาษาไทยเมื่อ clipboard ล็อก
  - [MainWindow.PageDrop.cs](../src/Moxzk.Desktop/MainWindow.PageDrop.cs) — ดัก OLE/COM exception รอบ `DragDrop.DoDragDropAsync(...)` ใน `StartPageDrag` พร้อมบันทึก `Trace`
  - [PageImages.cs](../src/Moxzk.Desktop/Imaging/PageImages.cs) — เปลี่ยน `async void Pump()` เป็น `Pump()` → `_pumpTask = PumpAsync()` พร้อม `Idle => !_running && _pumpTask.IsCompleted` และ `try/catch` บันทึก `Trace` โดยคง cache/decode/dispose เดิม
  - [PageCanvas.Color.cs](../src/Moxzk.Desktop/Controls/PageCanvas.Color.cs) — ครอบ `Task.Run(() => new PageColorSampler(page))` ใน `PrepareAsync` ด้วย `try/catch` และรีเซ็ต `_sampleSource`/`_pendingSample` ตาม generation เมื่อผิดพลาด
- [x] เปลี่ยน `OpenStorageRequested` ใน [MainWindow.Settings.cs](../src/Moxzk.Desktop/MainWindow.Settings.cs) ไปใช้ `Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_translationStore.DirectoryPath))`
- [x] เพิ่ม `.UseHarfBuzz()` หลัง `.UseSkia()` ใน [tests/Moxzk.Smoke/Program.cs](../tests/Moxzk.Smoke/Program.cs) ตามข้อกำหนด Avalonia 12.x
- [x] ปิด `MemoryStream` ด้วย `using var stream` ก่อนสร้าง `Bitmap` ใน [MainWindow.Automation.CleanReview.cs](../src/Moxzk.Desktop/MainWindow.Automation.CleanReview.cs) และ [MainWindow.Automation.Review.cs](../src/Moxzk.Desktop/MainWindow.Automation.Review.cs)
- [x] แคช static `Cursor` (`Arrow`/`Cursor.Default`, `Hand`, `Cross`, `Ibeam`) และกำหนดเฉพาะเมื่อเปลี่ยนใน [PageCanvas.cs](../src/Moxzk.Desktop/Controls/PageCanvas.cs)
- [x] ทำ static `SolidColorBrush` เป็น immutable ด้วย `.ToImmutable()` ใน [PageCanvas.cs](../src/Moxzk.Desktop/Controls/PageCanvas.cs) (5 ตัว) และ [Win32WindowEffects.cs](../src/Moxzk.Desktop/Views/Win32WindowEffects.cs) (`MicaShellBrush`)

#### รอบที่ 2 — P0 แก้ปัญหา Thread-Affinity ของขอบตัวอักษร (4 ไฟล์)
- [x] [LetteringOutline.cs](../src/Moxzk.Desktop/Imaging/LetteringOutline.cs) — แยกงานเป็น 3 ขั้นโดยไม่ใช้ `[Unstable]` API: (1) `CaptureSource(TextLayout)` เก็บข้อมูล glyph/underline/typeface บน UI thread โดยไม่มี `AvaloniaObject`, (2) `PrepareOutlineData(OutlineSource, width, page, token)` คำนวณขยายขอบ/รวม path และตรวจ `CoversPage` ด้วย SkiaSharp ล้วนบน worker thread พร้อม `Dispose` ครบทุกเส้นทางรวมถึง cancellation, (3) `ToGeometry(OutlinePathData)` สร้าง `StreamGeometry` บน UI thread เท่านั้น
- [x] [PageDrawing.cs](../src/Moxzk.Desktop/Imaging/PageDrawing.cs) — เปลี่ยน brush เริ่มต้นใน `CreateNativeLayout` และ `DrawText` เป็น `ImmutableSolidColorBrush`, เพิ่ม `MaterializeOutline(PreparedOutlineData)` และให้เส้นทาง sync/export ใช้แกน SkiaSharp เดียวกัน
- [x] [PageCanvas.Outlines.cs](../src/Moxzk.Desktop/Controls/PageCanvas.Outlines.cs) — ย้าย `PageDrawing.CreateTextLayout` ออกจาก `Task.Run`; เก็บ `OutlineSource` บน UI thread, รัน SkiaSharp บน worker thread และสร้าง `StreamGeometry` ใน `Dispatcher.UIThread.InvokeAsync`
- [x] [OutlineChecks.cs](../tests/Moxzk.Smoke/OutlineChecks.cs) — เพิ่ม `CheckBackgroundOutlines` ยืนยันผลพิกเซลตรงกันระดับไบต์ระหว่าง sync vs off-thread+UI, ตรวจ `CoversPage`, คิวหน้าข้อความหนาแน่น (`>= 160` ตัวอักษร) และการยกเลิกกลางทาง

---

## 2. สรุปงานรอบที่ 3–4 (ทำเสร็จแล้ว) และข้อสังเกตย่อยที่ยังรอพิจารณา

### รอบที่ 3 — P1 (เสร็จสมบูรณ์)

- [x] **1. ถอดรหัสภาพแบบ Thumbnail-only โดยไม่ต้อง decode เต็มความละเอียดก่อน**
  - [ImageImport.cs](../src/Moxzk.Desktop/Imaging/ImageImport.cs) — แยก `ValidateHeader` ร่วม (คงตรวจขนาด 32 ล้านพิกเซลและขนาดตรงกับข้อมูลหน้าเดิม) และเพิ่ม `DecodeThumbnailAsync` ใช้ `Bitmap.DecodeToWidth`/`Bitmap.DecodeToHeight` (ขอบยาวสุด 320px, ไม่ upscale ภาพ `<= 320px`)
  - [PageImages.cs](../src/Moxzk.Desktop/Imaging/PageImages.cs) — อัปเดต `PumpAsync` และ `AddThumbnail` (พร้อม guard การ dispose และ `Trim()`) ให้ถอดรหัสเฉพาะภาพย่อสำหรับหน้าที่มองเห็นแต่ไม่ได้อยู่ใกล้หน้าปัจจุบัน
- [x] **2. ลดงานแปลงสีและคัดลอกพิกเซลใน `CleanMaskCanvas`**
  - [CleanMaskCanvas.cs](../src/Moxzk.Desktop/Controls/CleanMaskCanvas.cs) — เปลี่ยน `WriteableBitmap` overlay จาก `Rgba8888/Unpremul` เป็น `PixelFormat.Bgra8888, AlphaFormat.Premul` (ไบต์ premultiplied `[35,26,110,110]` สำหรับระบาย / `[0,0,0,0]` สำหรับลบ) และจำช่วงแถวที่เปลี่ยน (`_dirtyTop`/`_dirtyBottom`, คัดลอก `Marshal.Copy` ก้อนเดียวเมื่อ `RowBytes == _width * 4` หรือทีละแถวเมื่อมี padding, รีเซ็ตตอน `Dispose()`)
  - [CleanMaskChecks.cs](../tests/Moxzk.Smoke/CleanMaskChecks.cs) — เพิ่มการตรวจสีแดงด้านใน mask และพิกเซลสีขาวหลังล้าง พร้อมตรวจภาพ `mask-assist-suggested.png`
- [x] **3. ใช้ `SocketsHttpHandler` + ตั้ง `PooledConnectionLifetime = TimeSpan.FromMinutes(5)` ครบทุก singleton `HttpClient`**
  - [GoogleApiClient.cs](../src/Moxzk.Desktop/Translation/GoogleApiClient.cs) — เปลี่ยนเป็น `SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }` (คง `Timeout = InfiniteTimeSpan`)
  - [LocalClean.cs](../src/Moxzk.Desktop/Cleaning/LocalClean.cs), [LocalDetection.cs](../src/Moxzk.Desktop/Detection/LocalDetection.cs), [AutoOcrModels.cs](../src/Moxzk.Desktop/Ocr/AutoOcrModels.cs), [GpuAddon.cs](../src/Moxzk.Desktop/Processing/Gpu/GpuAddon.cs) — เพิ่ม `PooledConnectionLifetime = TimeSpan.FromMinutes(5)` ครบทุกตัว
- [x] **4. เปิด Compiled Binding ใน `DialogTitleBar.axaml`**
  - [DialogTitleBar.axaml](../src/Moxzk.Desktop/Views/DialogTitleBar.axaml) — ลบ `x:CompileBindings="False"` ออกและเปลี่ยน title binding เป็น `{Binding $parent[Window].Title}` (ผ่าน `-warnaserror`; ตรวจภาพจริง `settings.png` / `settings-wide.png` ของ `SettingsWindow` และใช้ร่วมกับ `WorkflowWindow`; หมายเหตุ: `StartupWindow.axaml` เป็น splash แบบ borderless ที่ไม่ได้ใช้ `DialogTitleBar`)
- [x] **5. แปลง static `Regex` เป็น `[GeneratedRegex]` และลด LINQ บน `char` ใน hot paths**
  - แปลง `Regex` ทั้ง 5 จุดเป็น `[GeneratedRegex(..., RegexOptions.CultureInvariant)]`: [ThaiLineBreaking.cs](../src/Moxzk.Desktop/Imaging/ThaiLineBreaking.cs) (`partial`, `JoinedParticleRegex`, `ProtectedThaiWordRegex`), [GoogleApiClient.cs](../src/Moxzk.Desktop/Translation/GoogleApiClient.cs) (`ModelVariantSuffixRegex`, `ValidModelRegex`), [McpWorkspaceBridge.Review.cs](../src/Moxzk.Desktop/Mcp/McpWorkspaceBridge.Review.cs) (`SuspiciousSourceRegex`)
  - แทน LINQ `.Any(...)`/`.Count(...)`/`.All(...)` บน `string` ด้วย `ReadOnlySpan<char>`/`foreach`: [ThaiLineBreaking.cs](../src/Moxzk.Desktop/Imaging/ThaiLineBreaking.cs) (`ContainsAnyInRange`, ลบ `IsThai` ที่ไม่ได้ใช้), [LocalOcr.cs](../src/Moxzk.Desktop/Ocr/LocalOcr.cs) (`IsUsableOutsideText`, `IsReviewCandidate`, `RecognizeAsync` L486, `CanRetryJapanese` L535-L537 + `HasLowPaddleScore`), [SourceEmphasis.cs](../src/Moxzk.Desktop/Imaging/SourceEmphasis.cs) (L112, L127-L128), [EditorDocument.cs](../src/Moxzk.Desktop/Editing/EditorDocument.cs) (L28)

---

### รอบที่ 4 — P2 (เสร็จสมบูรณ์)

- [x] **1. ลดการสร้าง `Bitmap` ใหม่ทุกครั้งที่ลากแปรงระบายสี (`PaintStroke`)**
  - [PaintStroke.cs](../src/Moxzk.Desktop/Imaging/PaintStroke.cs) — เปลี่ยน `Tile.Preview` เป็น `WriteableBitmap` (`Bgra8888/Premul`) ค้างไว้ต่อ tile และอัปเดตผ่าน `Lock()` + `SKPixmap.ReadPixels` (ไม่ใช้ `unsafe`, ไม่ `Dispose`/`new Bitmap` ทุก `PointerMoved`); ตรวจยืนยัน `PageCanvas.cs` dispose `_paintStroke` ครบเมื่อยกเลิก/จบเส้น/สลับหน้า และ `PatchDrawing.cs` ไม่เก็บหรือ dispose preview reference
- [x] **2. เลี่ยงการบล็อก UI thread ตอนปิดแอปเพื่อรอเขียนไฟล์สถานะ Workspace**
  - [MainWindow.WorkspaceMemory.cs](../src/Moxzk.Desktop/MainWindow.WorkspaceMemory.cs) และ [MainWindow.axaml.cs](../src/Moxzk.Desktop/MainWindow.axaml.cs) — ลบ `_workspaceWrite.GetAwaiter().GetResult()` ออกจาก `Closed`; ผูก `Closing += OnWorkspaceClosing;` ต่อจาก `Closing += OnClosing;` เพื่อรักษา `ClosePrompt`/modal guards ก่อน แล้ว coalesce การเขียนผ่าน lock-guarded drain loop (`_pendingWorkspaceBytes` + `_workspaceWriterActive`) พร้อม await ก่อน re-invoke `Close()` ด้วย transient `_workspaceFlushReady` guard; ข้าม `e.Cancel = true` เมื่อ `e.CloseReason == WindowCloseReason.OSShutdown` (เรียก `_ = SaveWorkspace(); return;` แทน)
  - [WorkspaceNativeChecks.cs](../tests/Moxzk.Smoke/WorkspaceNativeChecks.cs) และ [PageManagementChecks.cs](../tests/Moxzk.Smoke/PageManagementChecks.cs) — เพิ่ม `UiPump.Until(() => !window.IsVisible);` หลัง `window.Close();` ในจุดที่ใช้ workspace file เพื่อให้ flush แบบ async จบก่อนตรวจสถานะปิดหรือเปิด `MainWindow` ใหม่
- [x] **3. แคช `CubicEaseOut` และใช้ `params ReadOnlySpan<T>` ลด allocation เล็กๆ**
  - [WorkspaceMotion.cs](../src/Moxzk.Desktop/Controls/WorkspaceMotion.cs) — แคช `private static readonly CubicEaseOut EaseOut = new();` ใช้ร่วมใน `Reveal`/`SetChevron` และเปลี่ยน `WatchContent` เป็น `params ReadOnlySpan<Control>` (ไม่แตะ `PrepareButtons`)
  - [MainWindow.GuidedWorkflow.cs](../src/Moxzk.Desktop/MainWindow.GuidedWorkflow.cs) — เปลี่ยน `JoinGuidedStatus` เป็น `params ReadOnlySpan<string>` และต่อสตริงด้วย `StringBuilder` ขนาดพอดี (0-alloc สำหรับ 0/1 ส่วนที่ไม่ว่าง) โดยไม่ผ่าน LINQ `.Where(...)`

### ข้อสังเกต P2/Info ที่ไม่ขวางการรับงาน (ตัวเลือกปรับเพิ่มภายหลัง)

- [ProjectMemoryChecks.cs](../tests/Moxzk.Smoke/ProjectMemoryChecks.cs) (L17, L64, คำสั่ง `--measure-open` นอก default smoke): ส่ง workspace file แล้วเรียก `window.Close(); directory.Delete(true);` โดยไม่รอ `UiPump.Until(() => !window.IsVisible);` ซึ่งอาจแข่งกับการ flush workspace แบบ async ก่อนลบโฟลเดอร์ชั่วคราว
- LINQ บน `char` เล็กๆ นอกรายการเดิม: [LocalOcr.cs](../src/Moxzk.Desktop/Ocr/LocalOcr.cs) L92 (`candidate.Text.Count(char.IsAsciiLetter) >= 2`) และ [SourceEmphasis.cs](../src/Moxzk.Desktop/Imaging/SourceEmphasis.cs) L137 (`s.Count(c => !char.IsWhiteSpace(c))`)

---

## 3. สิ่งที่ไม่ควรรื้อ (Keep As-Is — กลุ่ม 2)

ส่วนต่อไปนี้ผ่านการตรวจสอบแล้วว่าออกแบบเหมาะสมกับงานเดสก์ท็อปและขนาดโค้ดปัจจุบัน **ห้ามรื้อเพื่อความสวยงามทางทฤษฎี**:

- **สถาปัตยกรรม Code-behind `MainWindow.*.cs` + `EditorDocument` แบบ immutable:** แยกความรับผิดชอบชัด ผูกกับ Undo history และ state guard ได้ตรงไปตรงมา ไม่ต้องย้ายเป็น MVVM/ReactiveUI
- **กลไกจัดการหน่วยความจำภาพและการส่งออก:** `PageList` virtualization, `PageImages` LRU cache (128 MB เต็มภาพ / 24 MB ภาพย่อ), `SkiaBuffers` แคช 2 หน้า และการใช้ `ArrayPool` ใน [PageExport.cs](../src/Moxzk.Desktop/Imaging/PageExport.cs)
- **คอมโพเนนต์และเครื่องมือทดสอบเฉพาะทาง:** [ToastHost.cs](../src/Moxzk.Desktop/Controls/ToastHost.cs), [EditorIcon.cs](../src/Moxzk.Desktop/Controls/EditorIcon.cs), ชุดรันทดสอบ [Moxzk.Smoke](../tests/Moxzk.Smoke/Program.cs) และธีม `SemiTheme` Dark
- **คุณภาพพื้นฐานที่ดีอยู่แล้ว:** คลาสเป็น `sealed` แล้วถึง 110/112 คลาส และการใช้ API หลักของ Avalonia 12 สะอาดตรงรุ่นอยู่แล้ว

---

## 4. ประเด็น Tradeoff ที่รอตัดสินใจ (กลุ่ม 3)

ยังไม่ควรทำโดยอัตโนมัติในรอบ 3–4 ให้เจ้าของตัดสินใจเมื่อมีความจำเป็นจริง:

| ประเด็น | สิ่งที่ได้ vs สิ่งที่ต้องแลก | เกณฑ์ตัดสินใจ |
|---|---|---|
| **`System.Text.Json` Source Generator (`[JsonSerializable]`)** vs Reflection + `DefaultJsonTypeInfoResolver` | ลด reflection และรองรับ AOT/Trimming แต่ต้องดูแลความเข้ากันได้ของฟิลด์เก่า (เช่น `layerNumber` ใน `.moxzk`/`.mzk`) และเพิ่มโค้ด context | ทำเฉพาะเมื่อจะเปิด `PublishTrimmed` หรือ `NativeAOT` เท่านั้น |
| **[Win32WindowEffects.cs](../src/Moxzk.Desktop/Views/Win32WindowEffects.cs) DWM P/Invoke** vs API มุมมนของ Avalonia 12.1 | ลด P/Invoke ฝั่ง Win32 แต่ต้องตรวจผล Mica / มุมมน / เส้นขอบหน้าต่างบน Windows 11 จริงเทียบกับ [UI_BASELINE.md](UI_BASELINE.md) | คงของเดิมไว้จนกว่าจะพบปัญหาบน Windows รุ่นใหม่ หรือมีรอบตรวจหน้าจอจริง |
| **`WorkspaceMotion.PrepareButtons`** vs Style selector `Window.motion Button.icon` | ย้าย transition ไปอยู่ใน XAML style ลดการเดิน visual tree ตอนเปิดหน้าต่าง แต่ต้องระวังลำดับ override กับธีม Semi และปุ่ม `window-caption` | ทำเป็นทางเลือกหลังจบรอบ 4 หากต้องการลดโค้ดใน [WorkspaceMotion.cs](../src/Moxzk.Desktop/Controls/WorkspaceMotion.cs) |

---

## 5. เช็กลิสต์ย้ายเครื่องและคำสั่งเริ่มต่อทันที

### สิ่งที่ต้องติดตั้งบนเครื่อง Windows ใหม่
- **OS:** Windows 10/11 x64
- **PowerShell 7 (`pwsh`):** จำเป็นสำหรับรัน [scripts/build.ps1](../scripts/build.ps1) (สคริปต์รองรับ PowerShell 7.0+ เท่านั้น)
- **.NET SDK `10.0.403`:** ต้องตรงรุ่นเป๊ะตาม [global.json](../global.json) (`rollForward: disable`)
- **ตัวเลือกเสริม (สำหรับพัฒนา/ทดสอบ Google จริง):**
  - คัดลอก [.env.example](../.env.example) เป็น `.env` แล้วใส่ `GOOGLE_API_KEY` (ตรวจด้วย `./scripts/dev.ps1 -Check`)
  - เครื่องมือค้นหาโค้ด C# ([Serena](../README.md#serena)): ติดตั้ง `uv` แล้วรัน `uv tool install serena-agent==2.1.0`

### คำสั่งตรวจสภาพแวดล้อมหลัง `git pull`
```powershell
pwsh -File ./scripts/build.ps1
```
คำสั่งนี้จะทำ locked restore, build Release (`-warnaserror`), รัน `Moxzk.Smoke` และ publish ชุดพร้อมรันไว้ที่ `artifacts/build/latest/Moxzk.Desktop.exe`

### หมายเหตุการตั้งค่าเครื่อง Windows
- รอบที่ 1–4 ดำเนินการและตรวจยืนยันครบแล้วบน `c8bc47fd..be4349e7`
- หากเครื่องติดตั้ง `.NET SDK 10.0.403` ไว้ที่ `%USERPROFILE%\.dotnet` (ไม่ใช่ `C:\Program Files\dotnet`) ให้ prepend `$env:USERPROFILE\.dotnet` ใน `PATH` ก่อนรัน `dotnet` และหาก MSBuild พบ `MSB4166` ให้ส่ง `-m:1 -nodeReuse:false`
