# บันทึกส่งต่องาน Audit (Avalonia 12 & .NET Performance)

เอกสารนี้สรุปสถานะการตรวจและปรับปรุงโค้ด Moxzk Avalonia ตามแนวทาง [สกิล Avalonia](../.agents/skills/avalonia/SKILL.md) และ [สกิลวิเคราะห์ประสิทธิภาพ .NET](../.agents/skills/analyzing-dotnet-performance/SKILL.md) เพื่อให้ย้ายไปทำต่อบนเครื่อง Windows ใหม่ได้ทันทีตั้งแต่ **รอบที่ 3** โดยไม่หลุดบริบท

---

## 1. บริบทและสถานะล่าสุด

- **Branch:** `main`
- **แพลตฟอร์มและชุดรุ่นเป้าหมาย:** Windows x64 · `net10.0` · `Avalonia 12.1.5` ([Directory.Build.props](../Directory.Build.props)) · `Semi.Avalonia 12.1.0.2` ([Moxzk.Desktop.csproj](../src/Moxzk.Desktop/Moxzk.Desktop.csproj)) · `.NET SDK 10.0.403` ([global.json](../global.json))
- **เกณฑ์ Audit:** ตรวจเทียบกับ [avalonia](../.agents/skills/avalonia/SKILL.md) และ [analyzing-dotnet-performance](../.agents/skills/analyzing-dotnet-performance/SKILL.md) โดยยึดข้อตกลงใน [AGENTS.md](../AGENTS.md), [APP_FLOW.md](APP_FLOW.md) และ [UI_BASELINE.md](UI_BASELINE.md) (รักษา UI ภาษาไทย, Undo, โฟกัส และรูปแบบไฟล์ `.mzk`/`.moxzk`)

### งานที่ทำเสร็จและผ่านการตรวจแล้วในเซสชันนี้

> **ผลตรวจยืนยัน (`pwsh -File ./scripts/build.ps1`):**
> - **Build & Restore:** ผ่าน (`Exit code 0`) · locked restore + Release `-warnaserror` (**0 warnings, 0 errors**)
> - **Build Script Checks (`BuildArtifacts.Tests.ps1`):** `45 PASS`
> - **Headless Smoke (`Moxzk.Smoke` เต็มชุด):** **`56 PASS, 4 SKIP, 0 FAIL`** (4 SKIP เป็นเคสตัวเลือกที่ต้องตั้งตัวแปร/โมเดลภายนอก: `MOXZK_TRANSLATION_TEST_IMAGE` × 3 และ `MOXZK_CLEAN_TEST_MODEL=1` × 1)
> - **ชุดสำคัญที่ยืนยันผ่าน:** `--outline` (รวม `MN Kha Ki` 12/20px, 0 gap, 0 pixel เกินขอบ และ `CheckBackgroundOutlines` เทียบไบต์ตรงกันระหว่าง sync vs off-thread+UI), `--thai-layout`, `--lettering`, `--mcp`, `--page-management`, `--colors`, `.moxzk` round-trip, Undo/history, Toast, Settings
> - **Artifacts:** publish `artifacts/build/latest/Moxzk.Desktop.exe` และ `Moxzk.Mcp.exe` เรียบร้อย (ฐานจาก commit `a72b988b` · **หมายเหตุ:** ก่อนย้ายเครื่องอย่าลืม `git commit` / `git push` การแก้ทั้ง 14 ไฟล์ + เอกสารนี้)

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

## 2. งานที่เหลือสำหรับทำต่อบนเครื่องใหม่

### รอบที่ 3 — P1 (คุ้มค่า แก้จุดเล็กแต่ได้ผลชัดต่อหน่วยความจำและความลื่น)

1. **ถอดรหัสภาพแบบ Thumbnail-only โดยไม่ต้อง decode เต็มความละเอียดก่อน**
   - จุดแก้: [PageImages.cs](../src/Moxzk.Desktop/Imaging/PageImages.cs#L112-L144) และ [ImageImport.cs](../src/Moxzk.Desktop/Imaging/ImageImport.cs#L99-L114)
   - แนวทาง: ใช้ `Bitmap.DecodeToWidth` / `Bitmap.DecodeToHeight` เมื่อต้องการเฉพาะภาพย่อ (thumbnail) แทนการ decode ภาพเต็มหน้าแล้วค่อยย่อ ลด peak memory ตอนเปิดโปรเจกต์หลายหน้า (คงการตรวจขนาดภาพ 32 ล้านพิกเซลและขนาดตรงกับข้อมูลหน้าเดิมเมื่อจำเป็น)
2. **ลดงานแปลงสีและคัดลอกพิกเซลใน `CleanMaskCanvas`**
   - จุดแก้: [CleanMaskCanvas.cs](../src/Moxzk.Desktop/Controls/CleanMaskCanvas.cs#L43) และ [CleanMaskCanvas.cs](../src/Moxzk.Desktop/Controls/CleanMaskCanvas.cs#L66-L90)
   - แนวทาง: เปลี่ยน `WriteableBitmap` overlay จาก `PixelFormat.Rgba8888, AlphaFormat.Unpremul` เป็น `PixelFormat.Bgra8888, AlphaFormat.Premul` ให้ตรงกับ Skia/Windows native และจำช่วงแถวที่เปลี่ยน (dirty-row range) เพื่อคัดลอกเฉพาะแถวที่ระบายจริงแทนการ `Marshal.Copy` ทั้งภาพทุกเฟรม
3. **ใช้ `SocketsHttpHandler` + ตั้ง `PooledConnectionLifetime` ครบทุก singleton `HttpClient`**
   - จุดแก้:
     - [GoogleApiClient.cs](../src/Moxzk.Desktop/Translation/GoogleApiClient.cs#L26-L27) — เปลี่ยนจาก `HttpClientHandler` เป็น `SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }`
     - [LocalClean.cs](../src/Moxzk.Desktop/Cleaning/LocalClean.cs#L29), [LocalDetection.cs](../src/Moxzk.Desktop/Detection/LocalDetection.cs#L28), [AutoOcrModels.cs](../src/Moxzk.Desktop/Ocr/AutoOcrModels.cs#L16), [GpuAddon.cs](../src/Moxzk.Desktop/Processing/Gpu/GpuAddon.cs#L30) — เพิ่ม `PooledConnectionLifetime = TimeSpan.FromMinutes(5)` ใน `SocketsHttpHandler` ให้ครบทุกตัวเพื่อไม่ให้ค้าง DNS เก่าเมื่อเปิดแอปนานหรือเปลี่ยนเครือข่าย
4. **เปิด Compiled Binding ใน `DialogTitleBar.axaml`**
   - จุดแก้: [DialogTitleBar.axaml](../src/Moxzk.Desktop/Views/DialogTitleBar.axaml#L3) และ [DialogTitleBar.axaml](../src/Moxzk.Desktop/Views/DialogTitleBar.axaml#L11)
   - แนวทาง: ลบ `x:CompileBindings="False"` ออก แล้วเปลี่ยน binding หัวหน้าต่างจาก `RelativeSource={RelativeSource AncestorType=Window}` เป็น `{Binding $parent[Window].Title}` (ตรวจให้ผ่าน `-warnaserror` และแสดงชื่อหน้าต่างใน Settings / Workflow / Startup ครบ)
5. **แปลง static `Regex` เป็น `[GeneratedRegex]` และลด LINQ บน `char` ใน hot paths**
   - แปลง `Regex` 5 จุดเป็น `[GeneratedRegex(..., RegexOptions.CultureInvariant)]` (ทำคลาส/เมธอดเป็น `partial` ตามต้องการ):
     - [ThaiLineBreaking.cs](../src/Moxzk.Desktop/Imaging/ThaiLineBreaking.cs#L84) และ [ThaiLineBreaking.cs](../src/Moxzk.Desktop/Imaging/ThaiLineBreaking.cs#L96)
     - [GoogleApiClient.cs](../src/Moxzk.Desktop/Translation/GoogleApiClient.cs#L413) และ [GoogleApiClient.cs](../src/Moxzk.Desktop/Translation/GoogleApiClient.cs#L425)
     - [McpWorkspaceBridge.Review.cs](../src/Moxzk.Desktop/Mcp/McpWorkspaceBridge.Review.cs#L13)
   - แทน LINQ `.Any(...)` / `.Count(...)` บน `string` (`IEnumerable<char>`) ด้วย `for`/`foreach` หรือ `ReadOnlySpan<char>` เพื่อลด allocation ในจุดที่ถูกเรียกถี่:
     - [ThaiLineBreaking.cs](../src/Moxzk.Desktop/Imaging/ThaiLineBreaking.cs#L79)
     - [LocalOcr.cs](../src/Moxzk.Desktop/Ocr/LocalOcr.cs#L316), [L335](../src/Moxzk.Desktop/Ocr/LocalOcr.cs#L335), [L486](../src/Moxzk.Desktop/Ocr/LocalOcr.cs#L486), [L535-L537](../src/Moxzk.Desktop/Ocr/LocalOcr.cs#L535-L537)
     - [SourceEmphasis.cs](../src/Moxzk.Desktop/Imaging/SourceEmphasis.cs#L112) และ [L128](../src/Moxzk.Desktop/Imaging/SourceEmphasis.cs#L128)
     - [EditorDocument.cs](../src/Moxzk.Desktop/Editing/EditorDocument.cs#L28)

**คำสั่งตรวจยืนยันรอบที่ 3:**
```powershell
pwsh -File ./scripts/build.ps1

# ตรวจเฉพาะจุดเพิ่มเติม (เปลี่ยนปลายทางโฟลเดอร์ชั่วคราวตามต้องการ)
dotnet run --project tests/Moxzk.Smoke -c Release -- --measure-open "<path-to-test-project.mzk>"
dotnet run --project tests/Moxzk.Smoke -c Release -- --clean-mask artifacts/build/checks/r3-clean-mask
dotnet run --project tests/Moxzk.Smoke -c Release -- --auto-ocr artifacts/build/checks/r3-auto-ocr
dotnet run --project tests/Moxzk.Smoke -c Release -- --thai-layout artifacts/build/checks/r3-thai-layout
dotnet run --project tests/Moxzk.Smoke -c Release -- --google-api artifacts/build/checks/r3-google-api
```

---

### รอบที่ 4 — P2 (ปรับจูนละเอียด ลด GC และกันค้างตอนปิดหน้าต่าง)

1. **ลดการสร้าง `Bitmap` ใหม่ทุกครั้งที่ลากแปรงระบายสี (`PaintStroke`)**
   - จุดแก้: [PaintStroke.cs](../src/Moxzk.Desktop/Imaging/PaintStroke.cs#L94-L96)
   - แนวทาง: เปลี่ยน `tile.Preview` จากการ `Dispose()` + `new Bitmap(...)` ทุกครั้งที่ `PointerMoved` เป็นการใช้ `WriteableBitmap` ค้างไว้ต่อ tile แล้วอัปเดตพิกเซลใน `using var fb = writeable.Lock()` (เช็กให้ `PageCanvas.Paint.cs` invalidate/draw ได้ถูกต้องและปลดทรัพยากรครบเมื่อจบเส้น)
2. **เลี่ยงการบล็อก UI thread ตอนปิดแอปเพื่อรอเขียนไฟล์สถานะ Workspace**
   - จุดแก้: [MainWindow.WorkspaceMemory.cs](../src/Moxzk.Desktop/MainWindow.WorkspaceMemory.cs#L66-L70) และ [L249-L263](../src/Moxzk.Desktop/MainWindow.WorkspaceMemory.cs#L249-L263)
   - แนวทาง: ย้าย `_workspaceWrite.GetAwaiter().GetResult()` ออกจาก `Closed` ไปจัดลำดับการเขียนแบบ `await` ใน `OnClosing` พร้อม coalesce ข้อมูลล่าสุดให้เขียนลงดิสก์เพียงครั้งเดียวก่อนปิดหน้าต่างจริง โดยไม่ทำลายลำดับยืนยันปิดงานที่ยังไม่บันทึก (`ClosePrompt`)
3. **แคช `CubicEaseOut` และใช้ `params ReadOnlySpan<T>` ลด allocation เล็กๆ**
   - จุดแก้:
     - [WorkspaceMotion.cs](../src/Moxzk.Desktop/Controls/WorkspaceMotion.cs#L41), [L59](../src/Moxzk.Desktop/Controls/WorkspaceMotion.cs#L59), [L77](../src/Moxzk.Desktop/Controls/WorkspaceMotion.cs#L77) — แคช `private static readonly CubicEaseOut EaseOut = new();` และเปลี่ยน `WatchContent(params Control[] surfaces)` เป็น `params ReadOnlySpan<Control>`
     - [MainWindow.GuidedWorkflow.cs](../src/Moxzk.Desktop/MainWindow.GuidedWorkflow.cs#L636) — เปลี่ยน `JoinGuidedStatus(params string[] parts)` เป็น `params ReadOnlySpan<string>` และวนต่อสตริงโดยไม่ผ่าน LINQ `.Where(...)`

**คำสั่งตรวจยืนยันรอบที่ 4:**
```powershell
pwsh -File ./scripts/build.ps1

# ตรวจเฉพาะจุด (วาดแปรง + บันทึก/คืนค่าหน้าต่างจริงบน Windows)
dotnet run --project tests/Moxzk.Smoke -c Release -- --paint artifacts/build/checks/r4-paint
dotnet run --project tests/Moxzk.Smoke -c Release -- --workspace-native artifacts/build/checks/r4-workspace save
dotnet run --project tests/Moxzk.Smoke -c Release -- --workspace-native artifacts/build/checks/r4-workspace restore
```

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

### Prompt สำเร็จรูปสำหรับเริ่มเซสชันใหม่ที่รอบที่ 3

คัดลอกข้อความด้านล่างวางในเซสชัน AI บนเครื่องใหม่เพื่อลุยต่อได้ทันที:

```text
อ่าน AGENTS.md, docs/APP_FLOW.md, docs/UI_BASELINE.md และ docs/SKILL_AUDIT_HANDOFF.md ก่อนเริ่มงาน
ตอนนี้รอบที่ 1 และรอบที่ 2 เสร็จและผ่านการตรวจแล้ว ให้เริ่มทำ "รอบที่ 3 (P1)" ตามรายการใน docs/SKILL_AUDIT_HANDOFF.md ให้ครบทุกข้อ:
1. Thumbnail-only decode (PageImages.cs, ImageImport.cs)
2. CleanMaskCanvas เป็น Bgra8888 Premul + dirty-row copy
3. HttpClient ใช้ SocketsHttpHandler + PooledConnectionLifetime = 5 นาทีครบทุก singleton
4. DialogTitleBar.axaml เอา x:CompileBindings="False" ออก ใช้ {Binding $parent[Window].Title}
5. แปลง static Regex 5 จุดเป็น [GeneratedRegex] และลด LINQ บน char ใน hot paths

ห้ามรื้อรายการในหัวข้อ "สิ่งที่ไม่ควรรื้อ (กลุ่ม 2)" และยังไม่ต้องทำรายการ "กลุ่ม 3"
เมื่อแก้เสร็จ ให้รัน pwsh -File ./scripts/build.ps1 พร้อมคำสั่ง smoke เฉพาะจุดของรอบที่ 3 แล้วอัปเดตสถานะใน docs/SKILL_AUDIT_HANDOFF.md ด้วย
```
