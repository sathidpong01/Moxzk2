using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Translation;
using Moxzk.Smoke;

if (args is ["--gpu-worker", var gpuRuntime])
{
    Environment.ExitCode = Moxzk.Desktop.Processing.Gpu.GpuWorker.RunAsync(gpuRuntime).GetAwaiter().GetResult();
    return;
}
if (args is ["--oneocr-worker", var oneOcrDirectory])
{
    if (Environment.GetEnvironmentVariable("MOXZK_SMOKE_ONEOCR_TRACE") is { } trace)
        OneOcrStudy.TraceWorker(trace);
    Environment.ExitCode = Moxzk.Desktop.Ocr.OneOcr.RunWorkerAsync(oneOcrDirectory).GetAwaiter().GetResult();
    return;
}
if (args is ["--recovery-lease", var recoveryRoot, var recoveryId, var recoveryFile, var recoveryMarker])
{
    RecoveryChecks.HoldLeaseAsync(recoveryRoot, recoveryId, recoveryFile, recoveryMarker).GetAwaiter().GetResult();
    return;
}
if (args is ["--workspace-native", var workspaceArtifacts, var phase] && phase is "save" or "restore")
{
    WorkspaceNativeChecks.Run(Path.GetFullPath(workspaceArtifacts), phase == "restore");
    return;
}
if (args is ["--clone-native-layout", var nativeLayout])
{
    CloneLayoutChecks.RunNative(Path.GetFullPath(nativeLayout));
    return;
}

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR")))
{
    var isolatedMcpDir = Path.Combine(Path.GetTempPath(), "moxzk-smoke-mcp-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(isolatedMcpDir);
    Environment.SetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR", isolatedMcpDir);
    AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(isolatedMcpDir, true); } catch { } };
}

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHarfBuzz()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
if (args is ["--wave6"])
{
    WaveSixChecks.Run();
    return;
}
if (args is ["--wave5", var waveFiveDirectory])
{
    WaveFiveChecks.Run(Path.GetFullPath(waveFiveDirectory));
    return;
}
if (args is ["--wave4", var waveFourDirectory])
{
    WaveFourChecks.Run(Path.GetFullPath(waveFourDirectory));
    return;
}
if (args is ["--wave3", var waveDirectory])
{
    WaveThreeChecks.Run(Path.GetFullPath(waveDirectory));
    return;
}
if (args is ["--wave1"])
{
    WaveOneChecks.Run(includeChapter: true);
    RecoveryChecks.Run(null);
    AutomationChecks.Run(null);
    return;
}

if (args is ["--measure-open", var projectCopy]) { ProjectMemoryChecks.Run(Path.GetFullPath(projectCopy)); return; }
if (args is ["--clone-layout", var layout]) { CloneLayoutChecks.Run(Path.GetFullPath(layout), "headless"); return; }
if (args is ["--oneocr-study", var studyMode]) { OneOcrStudy.Run(studyMode); return; }
if (args is ["--benchmark-reader", var readerFile]) { ChapterBenchmark.Reader(Path.GetFullPath(readerFile)); return; }
if (args is ["--benchmark-project", var copy, var projectOutput, var mode])
{
    ChapterBenchmark.Project(Path.GetFullPath(copy), Path.GetFullPath(projectOutput), mode);
    return;
}
if (args is ["--benchmark-chapter", var benchFolder]) { ChapterBenchmark.Run(Path.GetFullPath(benchFolder)); return; }
if (args is ["--benchmark-chapter-real", var realBenchFolder]) { ChapterBenchmark.RunReal(Path.GetFullPath(realBenchFolder)); return; }
if (args is ["--benchmark-chapter-real", var realBenchFolderPaged, var realPages] && int.TryParse(realPages, out var maxRealPages))
{ ChapterBenchmark.RunReal(Path.GetFullPath(realBenchFolderPaged), maxRealPages); return; }
if (args is ["--editor-properties"]) { EditorPropertyChecks.Run(); return; }
if (args is ["--gpu-install"]) { GpuChecks.Install(); return; }
if (args is ["--hard-test-live", var hardTestArtifacts]) { RealChapterChecks.Run(Path.GetFullPath(hardTestArtifacts)); return; }
if (args is ["--gpu-download-check", var gpuDownloadArtifacts]) { GpuChecks.Download(Path.GetFullPath(gpuDownloadArtifacts)); return; }
if (args is ["--gpu-checks", var gpuArtifacts]) { GpuChecks.Run(Path.GetFullPath(gpuArtifacts)); return; }
if (args is ["--gpu-live", var gpuLiveArtifacts]) { GpuChecks.Live(Path.GetFullPath(gpuLiveArtifacts)); return; }
if (args is ["--gpu-adaptive-live", var gpuAdaptiveArtifacts]) { GpuChecks.AdaptiveLive(Path.GetFullPath(gpuAdaptiveArtifacts)); return; }
if (args is ["--gpu-clean-chapter", var gpuCleanChapterArtifacts]) { GpuChecks.CleanChapter(Path.GetFullPath(gpuCleanChapterArtifacts)); return; }
if (args is ["--reading-live", var readingLiveArtifacts]) { ReadingRegressionChecks.Live(Path.GetFullPath(readingLiveArtifacts)); return; }
if (args is ["--auto-ocr-install"]) { AutoOcrChecks.Install(); return; }
if (args is ["--auto-ocr", var autoOcrArtifacts]) { AutoOcrChecks.Run(Path.GetFullPath(autoOcrArtifacts)); return; }
if (args is ["--japanese-ocr", var japaneseOcrArtifacts]) { AutoOcrChecks.JapaneseFixture(Path.GetFullPath(japaneseOcrArtifacts)); return; }
if (args is ["--chinese-ocr", var chineseOcrArtifacts]) { AutoOcrChecks.ChineseFixture(Path.GetFullPath(chineseOcrArtifacts)); return; }
if (args is ["--group-checks", var groups]) { ColumnChecks.Live(Path.GetFullPath(groups), grouping: true); return; }
if (args is ["--retry-checks", var retries]) { ColumnChecks.Live(Path.GetFullPath(retries), retry: true); return; }
if (args is ["--column-checks", var columnArtifacts]) { ColumnChecks.Live(Path.GetFullPath(columnArtifacts)); return; }
if (args is ["--oneocr", var oneOcrArtifacts]) { OneOcrChecks.Run(Path.GetFullPath(oneOcrArtifacts)); return; }
if (args is ["--automatic-finish", var autoFinishArtifacts]) { AutomaticFinishChecks.Run(Path.GetFullPath(autoFinishArtifacts)); return; }
if (args is ["--flat-clean", var flatCleanArtifacts]) { CleanChecks.FlatFillHardTest(Path.GetFullPath(flatCleanArtifacts)); return; }
if (args is ["--toast", var toastArtifacts]) { ToastChecks.Run(Path.GetFullPath(toastArtifacts)); return; }
if (args is ["--edit-history", var editHistoryArtifacts]) { EditHistoryChecks.Run(Path.GetFullPath(editHistoryArtifacts)); return; }
if (args is ["--restore", var restoreDir]) { PaintChecks.RestoreChecks(restoreDir, true); return; }
if (args is ["--paint", var paintArtifacts]) { PaintChecks.Run(Path.GetFullPath(paintArtifacts), captureManga: true); return; }
if (args is ["--colors", var colorArtifacts]) { ColorPickerChecks.Run(Path.GetFullPath(colorArtifacts), measureManga: true); return; }
if (args is ["--canvas-pan", var canvasPanArtifacts]) { CanvasPanChecks.HardTestSample(Path.GetFullPath(canvasPanArtifacts)); return; }
if (args is ["--clean-adaptive-chapter", var adaptiveCleanArtifacts, var cleanBackend] && cleanBackend is "cpu" or "gpu")
{ CleanPerformanceChecks.AdaptiveChapter(Path.GetFullPath(adaptiveCleanArtifacts), cleanBackend == "gpu"); return; }
if (args is ["--auto-ocr-chapter", var autoChapterArtifacts]) { AutoOcrChecks.HardTestSample(Path.GetFullPath(autoChapterArtifacts)); return; }
if (args is ["--gpu-published", var gpuPublishedExe, var gpuPublishedArtifacts])
{
    Moxzk.Desktop.Processing.Gpu.GpuAcceleration.HostOverride = Path.GetFullPath(gpuPublishedExe);
    try { GpuChecks.Live(Path.GetFullPath(gpuPublishedArtifacts)); }
    finally { Moxzk.Desktop.Processing.Gpu.GpuAcceleration.HostOverride = null; }
    return;
}

if (args is ["--clean-performance", var cleanPerformanceArtifacts])
{
    CleanPerformanceChecks.Run(Path.GetFullPath(cleanPerformanceArtifacts));
    return;
}

if (args is ["--automation", var automationArtifacts])
{
    AutomationChecks.Run(Path.GetFullPath(automationArtifacts));
    return;
}
if (args is ["--guided-workspace", var guidedArtifacts])
{
    GuidedWorkspaceChecks.Run(Path.GetFullPath(guidedArtifacts));
    return;
}
if (args is ["--reading-checks", var readingArtifacts])
{
    ReadingRegressionChecks.Run(Path.GetFullPath(readingArtifacts));
    return;
}
if (args is ["--automation-fixtures", var chapterArtifacts])
{
    AutomationChecks.HardTestSample(Path.GetFullPath(chapterArtifacts));
    return;
}

if (args is ["--development-key", var developmentKeyArtifacts])
{
    TranslationChecks.DevelopmentKey(Path.GetFullPath(developmentKeyArtifacts));
    return;
}

if (args is ["--prepare-fixtures", var processingArtifacts])
{
    ProcessingFixture.Prepare(Path.GetFullPath(processingArtifacts));
    return;
}

if (args is ["--thai-layout", var thaiArtifacts])
{
    ThaiLayoutChecks.Run(Path.GetFullPath(thaiArtifacts));
    return;
}
if (args is ["--recovery", var recoveryArtifacts])
{
    RecoveryChecks.Run(Path.GetFullPath(recoveryArtifacts));
    return;
}

if (args is ["--detection-batch", var detectionBatchArtifacts])
{
    DetectionBatchChecks.Run(Path.GetFullPath(detectionBatchArtifacts));
    return;
}
if (args is ["--workflow", var workflowArtifacts])
{
    WorkflowChecks.Run(Path.GetFullPath(workflowArtifacts));
    return;
}
if (args is ["--phase1-matrix"])
{
    WorkflowChecks.Phase1ImpactMatrix();
    return;
}
if (args is ["--phase6-offline", var p6Copy])
{
    ChapterBenchmark.Phase6Offline(Path.GetFullPath(p6Copy));
    return;
}

if (args is ["--detection", var detectionArtifacts])
{
    DetectionChecks.Run(Path.GetFullPath(detectionArtifacts));
    return;
}
if (args is ["--mcp-japan", var japanMcpFolder]) { McpJapanChecks.Run(Path.GetFullPath(japanMcpFolder)); return; }
if (args is ["--angle-study", var angleFolder]) { AngleStudy.Run(Path.GetFullPath(angleFolder)); return; }
if (args is ["--angles", var angles]) { AngleChecks.Run(Path.GetFullPath(angles)); return; }
if (args is ["--balloon-study", var balloonStudy]) { BalloonStudy.Run(Path.GetFullPath(balloonStudy)); return; }
if (args is ["--source-change", var changes]) { SourceChangeChecks.Run(Path.GetFullPath(changes)); return; }
if (args is ["--residue-ui", var residueUi]) { CleanMaskChecks.JapaneseResidue(Path.GetFullPath(residueUi)); return; }
if (args is ["--residue-japan", var residueFolder]) { CleanResidueChecks.Japanese(Path.GetFullPath(residueFolder)); return; }
if (args is ["--residue", var study]) { CleanResidueChecks.Run(study); return; }
if (args is ["--outline-ui", var uiFolder]) { CleanMaskChecks.JapaneseOutline(Path.GetFullPath(uiFolder)); return; }
if (args is ["--outline-study", _] or ["--outline-study", _, "english"])
{
    OutlineStudy.Run(Path.GetFullPath(args[1]), englishControl: args.Length == 3);
    return;
}
if (args is ["--clean-mask", var maskArtifacts])
{
    CleanMaskChecks.Run(Path.GetFullPath(maskArtifacts));
    return;
}
if (args is ["--clean-batch", var cleanArtifacts])
{
    CleanBatchChecks.Run(Path.GetFullPath(cleanArtifacts));
    return;
}
if (args is ["--clean-phase1", var cleanPhase1Artifacts])
{
    CleanPhase1Checks.Run(Path.GetFullPath(cleanPhase1Artifacts));
    return;
}
if (args is ["--story-bible", var storyBibleArtifacts])
{
    StoryBibleChecks.Run(Path.GetFullPath(storyBibleArtifacts));
    return;
}
if (args is ["--background-text-ui", var bgTextArtifacts])
{
    BackgroundTextUiChecks.Run(Path.GetFullPath(bgTextArtifacts));
    return;
}
if (args is ["--search", var searchArtifacts])
{
    SearchChecks.Run(Path.GetFullPath(searchArtifacts));
    return;
}
if (args is ["--layers", var layerArtifacts])
{
    LayerChecks.Run(Path.GetFullPath(layerArtifacts));
    return;
}
if (args is ["--group-layers", var groupLayerArtifacts])
{
    GroupLayerChecks.Run(Path.GetFullPath(groupLayerArtifacts));
    return;
}
if (args is ["--typography", var typographyArtifacts])
{
    TypographyChecks.Run(Path.GetFullPath(typographyArtifacts));
    return;
}
if (args is ["--multi-typography", var multiTypographyArtifacts])
{
    MultiTypographyChecks.Run(Path.GetFullPath(multiTypographyArtifacts));
    return;
}
if (args is ["--movement", var movementArtifacts])
{
    MovementChecks.Run(Path.GetFullPath(movementArtifacts));
    return;
}
if (args is ["--group-fit", var groupFitArtifacts])
{
    GroupFitChecks.Run(Path.GetFullPath(groupFitArtifacts));
    return;
}
if (args is ["--deletion", var deletionArtifacts])
{
    DeletionChecks.Run(Path.GetFullPath(deletionArtifacts));
    return;
}
if (args is ["--compare-dialogue" or "--compare-emphasis" or "--simulate-emphasis", var dialogueProject, var dialogueFolder])
{
    LetteringChecks.CompareDialogue(dialogueProject, dialogueFolder, args[0] != "--compare-dialogue", args[0] == "--simulate-emphasis");
    return;
}
if (args is ["--lettering", var letteringArtifacts])
{
    LetteringChecks.Run(Path.GetFullPath(letteringArtifacts));
    return;
}
if (args is ["--outline", var outlineArtifacts])
{
    OutlineChecks.Run(Path.GetFullPath(outlineArtifacts));
    return;
}
if (args is ["--font-controls", var fontArtifacts])
{
    FontControlsChecks.Run(Path.GetFullPath(fontArtifacts));
    return;
}
if (args is ["--story", var storyArtifacts])
{
    StoryChecks.Run(Path.GetFullPath(storyArtifacts));
    return;
}
if (args is ["--story-carryover", var carryoverArtifacts])
{
    StoryCarryoverChecks.Run(Path.GetFullPath(carryoverArtifacts));
    return;
}
if (args is ["--story-live", var liveArtifacts, var liveImages])
{
    StoryCarryoverChecks.Live(Path.GetFullPath(liveArtifacts), Path.GetFullPath(liveImages));
    return;
}
if (args is ["--assistant-in-process", var assistantFolder]) { McpChecks.RunAssistantInProcess(Path.GetFullPath(assistantFolder)); return; }
if (args is ["--mcp-chapter"]) { McpChecks.Run(null, chapter: true); return; }
if (args is ["--mcp", var mcpArtifacts])
{
    McpChecks.Run(Path.GetFullPath(mcpArtifacts));
    return;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
static void Settle() => Dispatcher.UIThread.RunJobs();
void SaveFrame(TopLevel root, string name)
{
    if (args.Length != 1) return;
    var directory = Path.GetDirectoryName(Path.GetFullPath(args[0]))!;
    Directory.CreateDirectory(directory);
    using var snapshot = root.CaptureRenderedFrame() ?? throw new InvalidOperationException($"No frame: {name}");
    snapshot.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
}

using var artwork = new RenderTargetBitmap(new PixelSize(900, 1200));
var fixture = new ComicFixture { Width = 900, Height = 1200 };
fixture.Measure(new Size(900, 1200));
fixture.Arrange(new Rect(0, 0, 900, 1200));
artwork.Render(fixture);
using var png = new MemoryStream();
artwork.Save(png, PngBitmapEncoderOptions.Default);
png.Position = 0;
var first = ImageImport.ReadAsync("01 — test.png", png).GetAwaiter().GetResult();
png.Position = 0;
var second = ImageImport.ReadAsync("02 — test.png", png).GetAwaiter().GetResult();
if (args is ["--frame-integrity"])
{
    FrameIntegrityChecks.Run(first.Document);
    SourceRegionChecks.Run(first, null);
    return;
}
if (args is ["--project-checks"])
{
    ProjectChecks.Run(first, second);
    return;
}
if (args is ["--package", var packageArtifacts])
{
    var directory = Path.GetFullPath(packageArtifacts); Directory.CreateDirectory(directory);
    ProjectChecks.Run(first, second, directory);
    OcrChecks.Run(directory);
    ThaiLayoutChecks.Run(directory);
    Console.WriteLine("PASS: packaged runtime, artwork/project/PNG/ZIP, local OCR models and Thai rendering.");
    return;
}
if (args is ["--pages", var pageArtifacts])
{
    BatchChecks.Run(first, Path.GetFullPath(pageArtifacts));
    return;
}
if (args is ["--page-management", var pageManagementArtifacts])
{
    PageManagementChecks.Run(Path.GetFullPath(pageManagementArtifacts));
    return;
}
if (args is ["--google-api", var googleArtifacts])
{
    var directory = Path.GetFullPath(googleArtifacts); Directory.CreateDirectory(directory);
    TranslationChecks.Run(first, directory);
    BatchChecks.Run(first, directory);
    StoryChecks.Run(directory);
    StoryCarryoverChecks.Run(directory);
    return;
}
var editorOnly = args is ["--editor-only", _];
if (editorOnly) args = [args[1]];
if (!editorOnly)
{
EditorPropertyChecks.Run();
WaveOneChecks.Run();
WaveSixChecks.Run();
WaveFiveChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
WaveFourChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-wave4-" + Guid.NewGuid().ToString("N")));
WaveThreeChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-wave3-" + Guid.NewGuid().ToString("N")));
FrameWorkChecks.Run();
FrameIntegrityChecks.Run(first.Document);
ThaiLayoutChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-thai-layout-" + Guid.NewGuid().ToString("N")));
LetteringChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
ProjectChecks.Run(first, second, args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
RecoveryChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
TranslationChecks.Run(first, args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
BatchChecks.Run(first, args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
SourceRegionChecks.Run(first, args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
OcrChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
OcrBatchChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
DetectionBatchChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
WorkflowChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
AutomationChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
OneOcrStudy.CheckReplay();
ColumnChecks.Replay();
ReadingRegressionChecks.Recovery(args.Length == 1 ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "reading-recovery") : Path.Combine(Path.GetTempPath(), "moxzk-reading-recovery-" + Guid.NewGuid().ToString("N")));
AutomaticFinishChecks.Run(args.Length == 1 ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "automatic-finish") : Path.Combine(Path.GetTempPath(), "moxzk-automatic-finish-" + Guid.NewGuid().ToString("N")));
AutoOcrChecks.Contracts(args.Length == 1 ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "auto-ocr-contracts") : Path.Combine(Path.GetTempPath(), "moxzk-auto-ocr-contracts-" + Guid.NewGuid().ToString("N")));
DetectionChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
CleanChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
PaintChecks.Run(args.Length == 1 ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "paint") : Path.Combine(Path.GetTempPath(), "moxzk-paint-" + Guid.NewGuid().ToString("N")));
ColorPickerChecks.Run(args.Length == 1 ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "colors") : Path.Combine(Path.GetTempPath(), "moxzk-colors-" + Guid.NewGuid().ToString("N")));
CleanMaskChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
GpuChecks.Run(args.Length == 1 ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "gpu") : Path.Combine(Path.GetTempPath(), "moxzk-gpu-render-" + Guid.NewGuid().ToString("N")));
CleanBatchChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
PageManagementChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
EditHistoryChecks.Run(null);
ToastChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
CanvasPanChecks.Run(first.Document, second.Document);
SearchChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
LayerChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
GroupLayerChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-group-layers-" + Guid.NewGuid().ToString("N")));
TypographyChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
MultiTypographyChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-multi-typography-" + Guid.NewGuid().ToString("N")));
MovementChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-movement-" + Guid.NewGuid().ToString("N")));
GroupFitChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-group-fit-" + Guid.NewGuid().ToString("N")));
DeletionChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-deletion-" + Guid.NewGuid().ToString("N")));
OutlineChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-outline-" + Guid.NewGuid().ToString("N")));
FontControlsChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0]))! : Path.Combine(Path.GetTempPath(), "moxzk-font-controls-" + Guid.NewGuid().ToString("N")));
StoryChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
StoryCarryoverChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
McpChecks.Run(args.Length == 1 ? Path.GetDirectoryName(Path.GetFullPath(args[0])) : null);
}
try
{
    using var broken = new MemoryStream([1, 2, 3, 4]);
    using var unexpected = ImageImport.ReadAsync("broken.png", broken).GetAwaiter().GetResult();
    throw new InvalidOperationException("Corrupt image import unexpectedly succeeded.");
}
catch (ArgumentException) { }

var workspaceCloud = new WorkspaceSetupFixture();
using var workspaceHttp = new HttpClient(workspaceCloud);
var window = new MainWindow(workspaceCloud.Settings, new GoogleApiClient(workspaceHttp));
window.Show();
Settle();
var app = (App)Application.Current!;
Check(app.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark &&
    ReferenceEquals(window.FindControl<Button>("ImportButton")!.Theme, window.FindResource("BorderlessButton")),
    "The workspace did not load the Semi Dark button theme.");
var shellColor = ((ISolidColorBrush)window.FindControl<Border>("WindowTitleBar")!.Background!).Color;
Check(app.Styles.TryGetResource("SemiColorBackground1", Avalonia.Styling.ThemeVariant.Dark, out var darkShell) &&
    darkShell is ISolidColorBrush semiShell && shellColor == semiShell.Color,
    $"The workspace did not load the expected shell palette (rendered {shellColor}, Semi Dark {darkShell}).");
foreach (var name in new[] { "PipelineToolbar", "PagesPanel", "CanvasWorkspace", "InspectorPanel" })
    Check(window.FindControl<Control>(name) is not null, $"Missing workspace region: {name}");
Check(!window.FindControl<Control>("TypographyControls")!.IsEffectivelyEnabled, "Empty selection must disable typography.");
Check(!window.FindControl<Button>("HandTool")!.IsEnabled, "Pan tool must be disabled without a page.");
Check(!window.FindControl<Button>("GuidedPrimary")!.IsVisible && window.FindControl<Button>("EmptyImportButton")!.IsVisible,
    "An empty workspace must hide Start and keep the canvas import action.");
SaveFrame(window, "ui-empty");
window.AddImages([first, second]);
Settle();
var document = window.Document;
var canvas = window.FindControl<PageCanvas>("Canvas")!;
var pageList = window.FindControl<ListBox>("PageList")!;
var input = window.FindControl<TextBox>("TranslationText")!;
var source = window.FindControl<TextBox>("SourceText")!;
Check(document.Pages.Length == 2 && document.SelectedPageId == first.Document.Id, "Import did not select first added page.");
var primaryAction = window.FindControl<Button>("GuidedPrimary")!;
Check(primaryAction is { IsVisible: true, IsEnabled: true } && primaryAction.Content is not "ตั้งค่า Google",
    $"Default MCP-primary workspace must not block on Google setup, got '{primaryAction.Content}'.");
var mcpToggleButton = window.FindControl<ToggleButton>("McpToggleButton")!;
Click(mcpToggleButton);
UiPump.Until(() => !window.IsMcpEnabled);
Settle();
Check(primaryAction is { IsVisible: true, IsEnabled: true, Content: "ตั้งค่า Google" } &&
    window.FindControl<TextBlock>("GuidedStatus")!.Text is { } setupHint &&
    setupHint.Contains("Google API key", StringComparison.Ordinal) && setupHint.Contains("โมเดลแปล", StringComparison.Ordinal),
    "Import without Google settings in Google-only mode did not explain the prerequisites or offer setup.");
Click(primaryAction);
Check(window.SettingsSurface.IsVisible, "The setup action did not open Google settings.");
window.FindControl<TextBox>("CloudKeyInput")!.Text = WorkspaceSetupFixture.Key;
Click(window.FindControl<Button>("LoadCloudModelsButton")!);
var workspaceModels = window.FindControl<ComboBox>("CloudModelInput")!;
UiPump.Until(() => workspaceModels.Items.Contains(WorkspaceSetupFixture.Model) && workspaceModels.IsEnabled);
workspaceModels.SelectedItem = WorkspaceSetupFixture.Model;
Click(window.FindControl<Button>("SaveCloudSettingsButton")!);
UiPump.Until(() => !window.SettingsSurface.IsVisible);
Check(primaryAction is { IsVisible: true, IsEnabled: true, Content: "เริ่มงาน 2 หน้า" } &&
    workspaceCloud.Settings.Load().Model == WorkspaceSetupFixture.Model && workspaceCloud.Settings.ReadKey() == WorkspaceSetupFixture.Key,
    "Saving Google settings did not persist the credentials and reveal Start.");

Point At(Control control, Point point) => control.TranslatePoint(point, window)!.Value;
void Click(Control control, Point? position = null)
{
    UiPump.Reveal(control);
    Settle();
    var root = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Detached click target.");
    var at = control.TranslatePoint(position ?? new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
    root.MouseDown(at, MouseButton.Left);
    root.MouseUp(at, MouseButton.Left);
    Settle();
}
void Shortcut(Key key, RawInputModifiers modifiers = RawInputModifiers.Control)
{
    window.KeyPress(key, modifiers, PhysicalKey.None, null);
    window.KeyRelease(key, modifiers, PhysicalKey.None, null);
    Settle();
}

// Place through the actual tool and pointer path, then type through Avalonia's input pipeline.
Click(window.FindControl<Button>("TextTool")!);
Click(canvas, canvas.PageToScreen(new Point(170, 180)));
Check(document.SelectedText is not null && input.IsFocused, "Placing text must focus its editor.");
var textMenu = input.ContextFlyout as MenuFlyout ?? throw new InvalidOperationException("Missing text context menu.");
textMenu.ShowAt(input);
Settle();
Check(textMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).SequenceEqual(new[] { "ตัด", "คัดลอก", "วาง" }),
    "The text context menu did not use the Thai labels.");
textMenu.Hide();
input.Focus();
Settle();
var textId = document.SelectedText!.Id;
window.KeyTextInput("สวัสดีครับ\nHello, Avalonia");
window.KeyTextInput("!");
Check(document.SelectedText.Text == "สวัสดีครับ\nHello, Avalonia!", "Live text did not reach document synchronously.");
var typed = document.SelectedText;
Shortcut(Key.Z);
Check(document.SelectedText?.Text == "ข้อความใหม่", "Typing session should undo as one edit.");
Shortcut(Key.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
Check(document.SelectedText?.Text == typed.Text && input.Text == typed.Text, "Redo did not restore live text and inspector.");

// No dispatcher turn between typing and switching: pending input must never land on the next page.
source.Focus();
window.KeyTextInput("ต้นฉบับ ทดสอบวรรณยุกต์ น้ำ กิ๊ง");
pageList.SelectedIndex = 1;
Check(document.Pages[0].Texts[0].Source == "ต้นฉบับ ทดสอบวรรณยุกต์ น้ำ กิ๊ง", "Switching page lost pending source input.");
Check(document.SelectedPageId == second.Document.Id && document.SelectedText is null, "Page switch kept stale selection.");
Shortcut(Key.Z);
Check(document.SelectedPageId == first.Document.Id && document.SelectedText?.Source == "", "Undo must reveal its originating page.");
Shortcut(Key.Y);
Check(document.SelectedText?.Source == "ต้นฉบับ ทดสอบวรรณยุกต์ น้ำ กิ๊ง", "Redo source failed.");

var revision = document.Revision;
var anchor = canvas.PageToScreen(new Point(400, 570));
var before = canvas.ScreenToPage(anchor);
window.MouseWheel(At(canvas, anchor), new Vector(0, 2), RawInputModifiers.Control);
Settle();
var after = canvas.ScreenToPage(anchor);
Check(Math.Abs(before.X - after.X) < .001 && Math.Abs(before.Y - after.Y) < .001, "Zoom anchor drifted.");
var zoom = canvas.Scale;
canvas.Focus();
window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
window.MouseDown(At(canvas, anchor), MouseButton.Left);
window.MouseMove(At(canvas, anchor + new Vector(20, 15)), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, anchor + new Vector(20, 15)), MouseButton.Left);
window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
Settle();
Check(Math.Abs(canvas.PageToScreen(before).X - anchor.X - 20) < .001 && document.Revision == revision, "Pan must move viewport without editing document.");

// Drag is one undo step; toolbar and inspector share that same history.
var start = document.SelectedText!;
var grab = canvas.PageToScreen(new Point(start.X + 30, start.Y + 30));
window.MouseDown(At(canvas, grab), MouseButton.Left);
window.MouseMove(At(canvas, grab + new Vector(42, 24)), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, grab + new Vector(42, 24)), MouseButton.Left);
Settle();
var moved = document.SelectedText!;
Check(moved.X > start.X && moved.Y > start.Y, "Dragging did not move text.");
Shortcut(Key.Z);
Check(document.SelectedText == start, "Drag did not undo in one step.");
Shortcut(Key.Y);
Check(document.SelectedText == moved, "Drag redo failed.");
var corner = canvas.PageToScreen(new Point(moved.X + moved.Width, moved.Y + moved.Height));
window.MouseDown(At(canvas, corner), MouseButton.Left);
window.MouseMove(At(canvas, corner + new Vector(40, 28)), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, corner + new Vector(40, 28)), MouseButton.Left);
Settle();
Check(document.SelectedText!.Width > moved.Width && document.SelectedText.Height > moved.Height, "Resize handle failed.");
Click(window.FindControl<Button>("BoldButton")!);
Check(document.SelectedText.Bold, "Inspector bold failed.");
Shortcut(Key.Z);
Check(!document.SelectedText!.Bold, "Typography did not use document history.");
Shortcut(Key.Y);
var sizeInput = window.FindControl<NumericUpDown>("FontSizeInput")!;
sizeInput.Value = 36;
var spacing = window.FindControl<NumericUpDown>("LineSpacingInput")!;
spacing.Value = 135;
document.EndEdit();
Check(document.SelectedText.FontSize == 36 && document.SelectedText.LineSpacing == 135, "Typography values did not reach model.");

var preserved = document.SelectedText;
var preservedView = canvas.PageToScreen(new Point(0, 0));
var selectionRevision = document.Revision;
pageList.SelectedIndex = 1;
pageList.SelectedIndex = 0;
Check(document.Pages[0].Texts.Single() == preserved && document.Revision == selectionRevision, "Page navigation changed document state.");
Check(canvas.Scale == zoom && canvas.PageToScreen(new Point(0, 0)) == preservedView, "Page viewport was not restored.");
Click(canvas, canvas.PageToScreen(new Point(preserved.X + 20, preserved.Y + 20)));
Check(document.SelectedTextId == textId && input.Text == preserved.Text, "Reselecting did not restore inspector.");
input.Focus();
input.CaretIndex = input.Text!.Length;
window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
window.KeyTextInput(" ");
window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
Check(document.SelectedText is not null && document.SelectedText.Text.EndsWith(' '), "Typing Space/Delete triggered canvas shortcuts.");
canvas.Focus();
window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
Check(document.SelectedText is null && document.SelectedPage!.Texts.IsEmpty, "Canvas delete failed.");
Shortcut(Key.Z);
Check(document.SelectedTextId == textId, "Delete undo did not restore selection.");
Shortcut(Key.Z);
Check(!document.SelectedText!.Text.EndsWith(' '), "Typing undo was not separate from deletion.");
Shortcut(Key.Y);
// A new edit after Undo must discard the previous redo branch.
document.Undo();
document.UpdateText(document.SelectedText! with { Text = preserved.Text + "\nเริ่มใหม่" });
Check(!document.CanRedo, "New edit retained stale redo history.");

// Keyboard-only placement and object selection expose the same editing flow as the canvas.
pageList.SelectedIndex = 1;
canvas.Focus();
window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.T, RawInputModifiers.None);
window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
Check(document.SelectedText is not null && input.IsFocused, "Keyboard text placement failed.");
var keyboardText = document.SelectedText!.Id;
window.FindControl<NumericUpDown>("PositionX")!.Value = 25;
window.FindControl<NumericUpDown>("PositionY")!.Value = 35;
window.FindControl<NumericUpDown>("BoxWidth")!.Value = 220;
window.FindControl<NumericUpDown>("BoxHeight")!.Value = 160;
document.EndEdit();
Check(document.SelectedText is { X: 25, Y: 35, Width: 220, Height: 160 }, "Keyboard geometry controls failed.");
document.AddText(300, 500);
window.FindControl<ListBox>("ObjectPicker")!.SelectedItem = window.FindControl<ListBox>("ObjectPicker")!.Items
    .OfType<TextListEntry>().Single(item => item.Id == keyboardText);
Check(document.SelectedTextId == keyboardText, "Accessible object picker did not select the requested object.");
pageList.SelectedIndex = 0;
document.SelectText(textId);
canvas.Focus();
var dragBeforeUndo = document.SelectedText!;
var undoGrab = canvas.PageToScreen(new Point(dragBeforeUndo.X + 30, dragBeforeUndo.Y + 30));
window.MouseDown(At(canvas, undoGrab), MouseButton.Left);
window.MouseMove(At(canvas, undoGrab + new Vector(20, 15)), RawInputModifiers.LeftMouseButton);
Shortcut(Key.Z);
window.MouseMove(At(canvas, undoGrab + new Vector(40, 30)), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, undoGrab + new Vector(40, 30)), MouseButton.Left);
Check(document.SelectedText == dragBeforeUndo, "Undo during drag allowed a later pointer event to overwrite history.");
foreach (var name in new[] { "UndoButton", "RedoButton", "SelectTool", "TextTool", "DeleteButton", "BoldButton" })
{
    var button = window.FindControl<Button>(name)!;
    Check(ToolTip.GetTip(button) is not null && !string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(button)?.GetName()),
        $"Icon button lacks tooltip or accessible name: {name}");
}
Settle();

// Workspace polish must retain real editing behavior and expose honest command states.
var uiRevision = document.Revision;
Click(window.FindControl<Button>("LayersTab")!);
Check(window.FindControl<Grid>("LayersPane")!.IsVisible && !window.FindControl<ScrollViewer>("PropertiesPane")!.IsVisible,
    "Layers tab did not switch panels.");
SaveFrame(window, "ui-layers");
Click(window.FindControl<Button>("PropertiesTab")!);
Check(document.Revision == uiRevision, "Inspector navigation modified the document.");
var alignCenter = window.FindControl<ToggleButton>("Align1")!;
Click(alignCenter);
Check(alignCenter.IsChecked == true && window.FindControl<ToggleButton>("FloatingAlign1")!.IsChecked == true,
    "Reselecting current alignment unchecked an active tool.");
Check(window.FindControl<ToggleButton>("BoldButton")!.IsChecked == window.FindControl<ToggleButton>("FloatingBoldButton")!.IsChecked,
    "Floating and inspector formatting states disagree.");

Click(window.FindControl<Button>("HandTool")!);
var viewportOrigin = canvas.PageToScreen(new Point());
var panGrab = new Point(60, canvas.Bounds.Height / 2);
var panEnd = panGrab - new Vector(20, 15);
window.MouseDown(At(canvas, panGrab), MouseButton.Left);
window.MouseMove(At(canvas, panEnd), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, panEnd), MouseButton.Left);
Check(canvas.PanMode && Math.Abs(canvas.PageToScreen(new Point()).X - viewportOrigin.X + 20) < .001,
    "Persistent hand tool did not pan.");
window.MouseDown(At(canvas, panEnd), MouseButton.Left);
window.MouseMove(At(canvas, panGrab), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, panGrab), MouseButton.Left);
window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
Check(!canvas.PanMode && document.Revision == uiRevision, "Switching tools changed the document.");
window.KeyPressQwerty(PhysicalKey.H, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.H, RawInputModifiers.None);
Check(canvas.PanMode && window.FindControl<Button>("HandTool")!.Classes.Contains("active"), "H did not activate the hand tool.");
window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);

UiPump.Reveal(spacing); Settle();
var spacingRoot = TopLevel.GetTopLevel(spacing)!;
spacing.Value = 145;
Check(document.SelectedText!.LineSpacing == 145, "Inspector did not apply line spacing live.");
Check(spacing.GetVisualDescendants().OfType<TextBox>().Single().Focus(), "Cannot focus the spacing editor.");
spacingRoot.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null);
spacingRoot.KeyRelease(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null);
Settle();
Check(document.SelectedText.LineSpacing == 135, "Undo inside the Inspector did not reach document history.");
spacing.Value = 145;
Settle();
SaveFrame(spacingRoot, "ui-spacing-inspector");
canvas.Focus(); Settle();
Check(document.SelectedText.LineSpacing == 145, "Moving focus discarded its live edit.");
Shortcut(Key.Z);
Check(document.SelectedText.LineSpacing == 135, "Inspector edit did not undo as one operation.");

var letteringColorButton = window.FindControl<Button>("TextColorButton")!;
Click(letteringColorButton);
var letteringPalette = window.FindControl<ColorPickerPanel>("ColorPicker")!.FindControl<WrapPanel>("Palette")!;
Click((Button)letteringPalette.Children[1]);
Check(document.SelectedText.Color == 0xFFFFFFFF &&
    ToolTip.GetTip(letteringColorButton) is string colorTip && colorTip.EndsWith("#FFFFFF", StringComparison.Ordinal),
    "Palette selection did not update the document and current swatch.");
Shortcut(Key.Z);
Check(document.SelectedText.Color == 0xFF000000, "Color choice did not share document history.");

var geometryButton = window.FindControl<Button>("GeometryButton")!;
Click(geometryButton);
var beforeGeometry = document.SelectedText;
window.FindControl<NumericUpDown>("PositionX")!.Value = (decimal)beforeGeometry.X + 10;
var geometryRoot = TopLevel.GetTopLevel(window.FindControl<NumericUpDown>("PositionX")!)!;
window.FindControl<NumericUpDown>("PositionX")!.GetVisualDescendants().OfType<TextBox>().Single().Focus();
geometryRoot.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
geometryRoot.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
Settle();
Check(!geometryButton.Flyout!.IsOpen && Math.Abs(document.SelectedText.X - beforeGeometry.X - 10) < .001,
    $"Escape must close geometry without reverting its live edit (open={geometryButton.Flyout.IsOpen}, x={document.SelectedText?.X}).");
Shortcut(Key.Z);
Check(document.SelectedText == beforeGeometry, "Geometry popover did not commit one undoable edit.");

window.KeyPress(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
window.KeyRelease(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
Settle();
var help = window.FindControl<Button>("HelpButton")!.Flyout!;
Check(help.IsOpen, "F1 did not open shortcut help.");
window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
Settle();
Check(!help.IsOpen && document.SelectedTextId == textId, "Closing help with Escape changed document selection.");
foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("icon")))
    Check(ToolTip.GetTip(button) is not null && !string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(button)?.GetName()),
        $"Unlabeled icon command: {button.Name}");
foreach (var glyph in window.GetVisualDescendants().OfType<EditorIcon>())
{
    var bounds = glyph.Data?.Bounds ?? throw new InvalidOperationException("Icon has no geometry.");
    Check(bounds.Left >= -.01 && bounds.Top >= -.01 && bounds.Right <= 24.01 && bounds.Bottom <= 24.01,
        $"Icon paths extend outside the 24px drawing box ({glyph.GetVisualAncestors().OfType<Button>().FirstOrDefault()?.Name}): {bounds}");
}
Check(window.FindControl<Button>("DetectButton")!.IsEffectivelyEnabled, "Current-page detection must be available with artwork and no modal work.");
foreach (var name in new[] { "OcrButton", "CleanButton" })
    Check(!window.FindControl<Button>(name)!.IsEffectivelyEnabled, $"Crop-only command is enabled without a source region: {name}");
Settle();
var errorRevision = document.Revision;
var toastHost = ToastChecks.Host(window);
var canvasWorkArea = window.FindControl<Grid>("CanvasWorkspace")!;
var canvasOrigin = At(canvasWorkArea, default);
var canvasSize = canvasWorkArea.Bounds.Size;
var title = window.FindControl<TextBlock>("DocumentIdentity")!;
var commandRow = window.FindControl<Grid>("GuidedTaskbar")!;
toastHost.ClearVisible();
toastHost.Publish(new(ToastKind.Warning, ToastActivity.Import, "นำเข้าได้บางไฟล์", Details: "broken-page.png: อ่านภาพไม่ได้\nmissing-page.webp: ไม่พบไฟล์"));
var importToast = (ToastCard)toastHost.Children.Single();
Settle();
Check(Math.Abs(At(toastHost, new Point(toastHost.Bounds.Width / 2, 0)).X - At(title, new Point(title.Bounds.Width / 2, 0)).X) <= 1 &&
    At(toastHost, default).Y >= At(commandRow, new Point(0, commandRow.Bounds.Height)).Y && At(toastHost, default).Y < canvasOrigin.Y &&
    At(canvasWorkArea, default) == canvasOrigin && canvasWorkArea.Bounds.Size == canvasSize,
    "The floating toast did not center below the project title or moved the canvas.");
importToast.DetailsButton.Flyout!.ShowAt(importToast.DetailsButton);
Settle();
SaveFrame(window, "ui-import-error");
importToast.DetailsButton.Flyout.Hide();
Click(importToast.CloseButton);
UiPump.WaitForTransition(() => toastHost.Children.Count == 0, "Closing the import warning did not remove its Toast.");
Check(toastHost.History[0].Kind == ToastKind.Warning && document.Revision == errorRevision,
    "Dismissing an import error changed current work.");
var workspaceColumns = window.FindControl<Grid>("WorkspaceColumns")!;
var pageColumn = workspaceColumns.ColumnDefinitions[Grid.GetColumn(window.FindControl<Border>("PagesPanel")!)];
var canvasZone = window.FindControl<Border>("CanvasZone")!;
var canvasColumn = workspaceColumns.ColumnDefinitions[Grid.GetColumn(canvasZone)];
var inspectorColumn = workspaceColumns.ColumnDefinitions[Grid.GetColumn(window.FindControl<Border>("InspectorPanel")!)];
var pageSplitter = window.FindControl<GridSplitter>("PageSplitter")!;
var pageSplitterPoint = At(pageSplitter, pageSplitter.Bounds.Center - pageSplitter.Bounds.Position);
var pageWidth = pageColumn.ActualWidth;
window.MouseDown(pageSplitterPoint, MouseButton.Left);
window.MouseMove(pageSplitterPoint + new Vector(24, 0), RawInputModifiers.LeftMouseButton);
window.MouseUp(pageSplitterPoint + new Vector(24, 0), MouseButton.Left);
Settle();
Check(pageColumn.ActualWidth > pageWidth, "Dragging the page divider did not widen the page list.");
pageColumn.Width = new GridLength(200);
canvasColumn.Width = new GridLength(1, GridUnitType.Star);
Settle();
var splitter = window.FindControl<GridSplitter>("InspectorSplitter")!;
var splitterPoint = At(splitter, new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2));
window.MouseDown(splitterPoint, MouseButton.Left);
window.MouseMove(splitterPoint + new Vector(1000, 0), RawInputModifiers.LeftMouseButton);
window.MouseUp(splitterPoint + new Vector(1000, 0), MouseButton.Left);
Settle();
Check(inspectorColumn.ActualWidth >= 348,
    "Inspector splitter allowed its formatting icons to collapse.");
canvasColumn.Width = new GridLength(1, GridUnitType.Star);
inspectorColumn.Width = new GridLength(360);
Settle();

// Closeout: type into the actual numeric editor, then navigate without waiting for a render.
var fontBeforeNavigation = document.SelectedText!;
var fontEditor = sizeInput.GetVisualDescendants().OfType<TextBox>().Single();
Check(fontEditor.Focus(), "Cannot focus the font-size input.");
fontEditor.SelectAll();
window.KeyTextInput("42");
pageList.SelectedIndex = 1;
Check(document.Pages[0].Texts.Single().FontSize == 42, "Page change lost a typed font size.");
Shortcut(Key.Z);
Check(document.SelectedPageId == first.Document.Id && document.SelectedText == fontBeforeNavigation,
    "Typed numeric edit did not undo on its originating page.");
fontEditor.Focus();
fontEditor.SelectAll();
window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
canvas.Focus();
Settle();
Check(sizeInput.Value == (decimal)document.SelectedText!.FontSize,
    "Leaving an empty font-size field left it inconsistent with the document.");

// View/tool transitions must finish a captured edit, so later pointer events cannot move it again.
var beforeFitDrag = document.SelectedText!;
var fitGrab = canvas.PageToScreen(new Point(beforeFitDrag.X + 20, beforeFitDrag.Y + 20));
window.MouseDown(At(canvas, fitGrab), MouseButton.Left);
window.MouseMove(At(canvas, fitGrab + new Vector(15, 10)), RawInputModifiers.LeftMouseButton);
var committedAtFit = document.SelectedText!;
Shortcut(Key.D0);
window.MouseMove(At(canvas, fitGrab + new Vector(100, 80)), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, fitGrab + new Vector(100, 80)), MouseButton.Left);
Check(document.SelectedText == committedAtFit, "Fit page left a captured text drag active.");
Shortcut(Key.Z);
Check(document.SelectedText == beforeFitDrag, "Fit interrupted the drag's undo grouping.");
var toolGrab = canvas.PageToScreen(new Point(beforeFitDrag.X + 20, beforeFitDrag.Y + 20));
window.MouseDown(At(canvas, toolGrab), MouseButton.Left);
window.MouseMove(At(canvas, toolGrab + new Vector(12, 8)), RawInputModifiers.LeftMouseButton);
var committedAtToolChange = document.SelectedText!;
window.KeyPressQwerty(PhysicalKey.H, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.H, RawInputModifiers.None);
window.MouseMove(At(canvas, toolGrab + new Vector(75, 60)), RawInputModifiers.LeftMouseButton);
window.MouseUp(At(canvas, toolGrab + new Vector(75, 60)), MouseButton.Left);
Check(document.SelectedText == committedAtToolChange, "Changing tool left a captured text drag active.");
Shortcut(Key.Z);
window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
Check(document.SelectedText == beforeFitDrag, "Tool change broke the last drag's undo.");

var noOpDocument = new EditorDocument();
noOpDocument.AddPages([first.Document]);
noOpDocument.AddText(10, 10);
var noOpText = noOpDocument.SelectedText!;
noOpDocument.BeginEdit();
noOpDocument.UpdateText(noOpText with { Bold = true });
noOpDocument.UpdateText(noOpText);
noOpDocument.EndEdit();
noOpDocument.Undo();
Check(noOpDocument.SelectedPage!.Texts.IsEmpty, "Returning to the starting value left an empty Undo step.");
noOpDocument.Undo();
Check(noOpDocument.Pages.IsEmpty, "Undo import did not restore an empty project.");
noOpDocument.Redo();
noOpDocument.Redo();
Check(noOpDocument.SelectedText == noOpText, "Redo after a no-op edit did not restore the text.");

using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Workspace did not render.");
Check(frame.PixelSize.Width >= 1100 && frame.PixelSize.Height >= 650, "Unexpected render size.");
if (args.Length == 1)
{
    var output = Path.GetFullPath(args[0]);
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    frame.Save(output, PngBitmapEncoderOptions.Default);
}
var centeredPagePoint = canvas.ScreenToPage(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2));
window.Width = 1100;
window.Height = 650;
Settle();
Check(canvas.Bounds.Width > 300, "Minimum window size leaves no usable canvas.");
var resizedPagePoint = canvas.ScreenToPage(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2));
Check(Math.Abs(centeredPagePoint.X - resizedPagePoint.X) < .001 && Math.Abs(centeredPagePoint.Y - resizedPagePoint.Y) < .001,
    "Resizing the workspace lost its viewport center.");
var maximizeWindow = window.FindControl<Button>("MaximizeWindowButton")!;
var minimizeWindow = window.FindControl<Button>("MinimizeWindowButton")!;
var closeWindow = window.FindControl<Button>("CloseWindowButton")!;
var titleBar = window.FindControl<Border>("WindowTitleBar")!;
var documentTitle = window.FindControl<TextBlock>("DocumentIdentity")!;
var settingsButton = window.FindControl<Button>("AppSettingsButton")!;
Check(At(documentTitle, new Point(documentTitle.Bounds.Width, 0)).X < At(settingsButton, default).X,
    "The document title or window buttons overlap at the minimum window size.");
var captionButtons = new[] { minimizeWindow, maximizeWindow, closeWindow };
Check(captionButtons.All(button => At(button, default).Y == 0 &&
    button.Bounds.Height == titleBar.Bounds.Height - titleBar.BorderThickness.Bottom) &&
    At(minimizeWindow, new Point(minimizeWindow.Bounds.Width, 0)) == At(maximizeWindow, default) &&
    At(maximizeWindow, new Point(maximizeWindow.Bounds.Width, 0)) == At(closeWindow, default) &&
    At(closeWindow, new Point(closeWindow.Bounds.Width, 0)).X == window.ClientSize.Width,
    "Caption buttons must meet the top and right edges without gaps.");
Check(WindowDecorationProperties.GetElementRole(titleBar) == WindowDecorationsElementRole.TitleBar &&
    WindowDecorationProperties.GetElementRole(settingsButton) == WindowDecorationsElementRole.User &&
    WindowDecorationProperties.GetElementRole(maximizeWindow) == WindowDecorationsElementRole.MaximizeButton,
    "The title bar must reserve a drag area without intercepting Settings.");
Click(maximizeWindow);
Check(window.WindowState == WindowState.Maximized && Equals(ToolTip.GetTip(maximizeWindow), "คืนขนาดเดิม"),
    "Maximize did not switch to the Restore action.");
Click(maximizeWindow);
Check(window.WindowState == WindowState.Normal && Equals(ToolTip.GetTip(maximizeWindow), "ขยายหน้าต่าง"),
    "Restore did not return to the Maximize action.");
Click(minimizeWindow);
Check(window.WindowState == WindowState.Minimized, "Minimize did not update the window state.");
window.WindowState = WindowState.Normal;
Settle();
var inspector = window.FindControl<Border>("InspectorPanel")!;
Check(At(inspector, new Point(inspector.Bounds.Width, 0)).X <= window.ClientSize.Width,
    "Inspector extends outside the minimum window size.");
var scopeControls = window.FindControl<ComboBox>("GuidedScope")!;
var options = window.FindControl<Button>("GuidedOptions")!;
var primary = window.FindControl<Button>("GuidedPrimary")!;
var tools = window.FindControl<StackPanel>("EditorTools")!;
Check(tools.Children.OfType<Button>().Select(button => button.Name).SequenceEqual(new[] { "SelectTool", "HandTool", "TextTool", "SourceRegionTool" }),
    "The source region tool is separated from the other canvas tools.");
var pagesPanel = window.FindControl<Border>("PagesPanel")!;
Check(At(pagesPanel, default).Y == At(canvasZone, default).Y && At(inspector, default).Y == At(canvasZone, default).Y,
    "Pages, workflow and inspector must start on the same row.");
Check(Math.Abs(At(scopeControls, default).Y - At(options, default).Y) <= 1 &&
    Math.Abs(At(scopeControls, default).Y - At(primary, default).Y) <= 1 &&
    At(primary, new Point(primary.Bounds.Width, 0)).X <= At(options, default).X &&
    At(options, new Point(options.Bounds.Width, 0)).X <= At(canvasZone, new Point(canvasZone.Bounds.Width, 0)).X,
    "Guided commands must stay in a single row at the minimum window size.");
window.Width = 1920;
Settle();
Check(At(scopeControls, new Point(scopeControls.Bounds.Width, 0)).X <= At(options, default).X &&
    Math.Abs(At(scopeControls, default).Y - At(options, default).Y) <= 1,
    "The wide center zone should show setup and actions on the same row.");
window.Width = 1100;
Settle();
Shortcut(Key.F1, RawInputModifiers.None);
Check(help.IsOpen, "Compact workflow help did not open.");
var helpScroll = (ScrollViewer)((Flyout)help).Content!;
Check(helpScroll.Viewport.Height <= 500 && helpScroll.Extent.Height > helpScroll.Viewport.Height,
    "Compact workflow help must keep long instructions scrollable.");
SaveFrame(TopLevel.GetTopLevel(helpScroll)!, "ui-workflow-help");
Shortcut(Key.Escape, RawInputModifiers.None);
Check(!help.IsOpen, "Compact workflow help did not close with Escape.");
using var compact = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Compact workspace did not render.");
if (args.Length == 1)
    compact.Save(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "editor-compact.png"), PngBitmapEncoderOptions.Default);
Click(closeWindow);
Check(window.IsVisible && window.FindControl<Border>("ClosePrompt")!.IsVisible, "Unsaved preview must guard close.");
Check(!settingsButton.IsEffectivelyEnabled && minimizeWindow.IsEffectivelyEnabled, "The close prompt must guard editing commands while leaving window controls available.");
SaveFrame(window, "ui-close-confirmation");
window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
Settle();
Check(window.IsVisible && !window.FindControl<Border>("ClosePrompt")!.IsVisible, "Cancel close lost workspace.");
Click(closeWindow);
Click(window.FindControl<Button>("DiscardButton")!);
Check(!window.IsVisible, "Explicit discard did not close.");
Console.WriteLine($"PASS: first-use Google setup and Start, editing flow, toolbar/panel states, popover Undo/Escape, hand tool, help, icon names/bounds, error/close states and compact layout; rendered {frame.PixelSize}.");

sealed class WorkspaceSetupFixture : HttpMessageHandler
{
    internal const string Key = "workspace-smoke-key";
    internal const string Model = "gemini-4-hydrogen";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("moxzk-workspace-smoke-");
    internal TranslationSettingsStore Settings { get; }

    public WorkspaceSetupFixture() => Settings = new(_directory.FullName);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Method != HttpMethod.Get || request.RequestUri is not { Host: "generativelanguage.googleapis.com", AbsolutePath: "/v1beta/models" } ||
            !request.Headers.TryGetValues("x-goog-api-key", out var keys) || !keys.SequenceEqual(new[] { Key }))
            throw new InvalidOperationException("The workspace setup did not use the expected model-list request and fixture key.");
        return Task.FromResult(CloudFixture.Models(Model));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Settings.DeleteKey(); _directory.Delete(recursive: true); }
        base.Dispose(disposing);
    }
}

sealed class ComicFixture : Control
{
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(0, 0, 900, 1200));
        var ink = new Pen(Brushes.Black, 3);
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#EEEEEE")), ink, new Rect(38, 38, 824, 530));
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#E2E2E2")), ink, new Rect(38, 590, 400, 570));
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#F4F4F4")), ink, new Rect(460, 590, 402, 570));
        for (var i = 0; i < 8; i++)
            context.DrawLine(new Pen(Brushes.LightGray, 2), new Point(40, 410 + i * 18), new Point(860, 320 + i * 18));
        context.DrawEllipse(Brushes.White, ink, new Rect(120, 125, 370, 240));
        context.DrawEllipse(Brushes.White, ink, new Rect(535, 665, 250, 290));
        var label = new FormattedText("MOXZK / LETTERING WORKSPACE", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 18, Brushes.DimGray);
        context.DrawText(label, new Point(55, 63));
    }
}
