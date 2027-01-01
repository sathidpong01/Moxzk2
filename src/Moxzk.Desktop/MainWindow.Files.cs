using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Avalonia.Platform.Storage;
using Moxzk.Desktop.Controls;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private enum UnsavedChoice { Save, Discard, Cancel }
    private enum ExportScope { Current, Ready, All, Folder }
    private int _exportQuality = 92;
    internal Func<bool, Task<string?>>? ExportPickerOverride { get; set; }
    private string? _projectPath;
    internal StartupOpen? PendingOpen { get; set; }

    internal sealed record StartupOpen(string Path, Task<ProjectContent> Read, CancellationTokenSource Stop)
    {
        public static StartupOpen Start(string path)
        {
            var stop = new CancellationTokenSource();
            return new(path, ProjectFile.LoadAsync(path, stop.Token), stop);
        }
    }
    private bool _fileOperation;
    private CancellationTokenSource? _fileCancellation;
    private TaskCompletionSource<UnsavedChoice>? _unsavedChoice;
    private static readonly FilePickerFileType SaveProjectType = new("โปรเจกต์ Moxzk (*.mzk)") { Patterns = ["*.mzk"] };
    private static readonly FilePickerFileType OpenProjectType = new("โปรเจกต์ Moxzk") { Patterns = ["*.mzk", "*.moxzk"] };

    private void CommitPendingEdits()
    {
        FinishColorPicker();
        Canvas.EndInteraction();
        FontFamilyInput.IsDropDownOpen = FloatingFontFamilyInput.IsDropDownOpen = false;
        GeometryButton.Flyout?.Hide();
        ApplyAllButton.Flyout?.Hide();
        HelpButton.Flyout?.Hide();
        EndInspectorEdit();
    }

    public async Task<bool> SaveProjectToAsync(string path, CancellationToken cancellationToken = default)
    {
        CommitPendingEdits();
        await _guidedReviewWork;
        var snapshot = Document.CaptureSnapshot();
        await ProjectFile.SaveAsync(path, snapshot, cancellationToken);
        if (!Document.MarkSaved(snapshot)) return false;
        if (!Document.IsDirty) DropRecoverySession();
        RememberReading();
        _projectPath = Path.GetFullPath(path);
        RememberRecentProject(_projectPath);
        _formatNoticeDocument = snapshot.Pages.Any(p => p.HasEvidence) ? snapshot.DocumentId : null;
        try { await MoveAutomationCacheAsync(); }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            RefreshFileState();
            Notify(ToastActivity.SaveProject, ToastKind.Warning, "บันทึกโปรเจกต์แล้ว", "ร่างงานอัตโนมัติยังอยู่ที่เดิม", FileToastDetails(ex));
            return true;
        }
        RefreshFileState();
        StatusText.Text = "";
        Notify(ToastActivity.SaveProject, ToastKind.Success, "บันทึกโปรเจกต์แล้ว",
            Document.IsDirty ? "มีการแก้ไขใหม่ที่ยังไม่ได้บันทึก" : Path.GetFileName(path));
        return true;
    }

    public Task<bool> OpenProjectFromAsync(string path, CancellationToken cancellationToken = default) => OpenProjectCoreAsync(path, false, cancellationToken);

    private Task OpenLocalProjectAsync(string path) => RunFileOperationAsync(ToastActivity.OpenProject,
        token => OpenProjectFromAsync(path, token), "เปิดโปรเจกต์ไม่สำเร็จ");

    internal Task OpenStartupProjectAsync(StartupOpen pending) => RunFileOperationAsync(ToastActivity.OpenProject,
        token => OpenProjectCoreAsync(pending.Path, false, token, pending.Read), "เปิดโปรเจกต์ไม่สำเร็จ", pending.Stop);

    private async Task<bool> OpenProjectCoreAsync(string path, bool recovered, CancellationToken cancellationToken,
        Task<ProjectContent>? started = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await ConfirmMcpBusyAsync("เปิดโปรเจกต์อื่น")) return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!await ConfirmUnsavedAsync("เปิดโปรเจกต์อื่น")) return false;
        cancellationToken.ThrowIfCancellationRequested();
        var lifetime = Document.DocumentId;
        var revision = Document.Revision;
        ImportedPage?[] staged = [];
        try
        {
            ProjectContent project;
            Guid? savedPage;
            var completed = 0;
            var total = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            Control? focus = null;
            timer.Tick += (_, _) =>
            {
                if (_closed || cancellationToken.IsCancellationRequested) return;
                if (!ProjectLoading.IsVisible)
                {
                    focus = FocusManager?.GetFocusedElement() as Control;
                    LoadingFileName.Text = recovered ? "กำลังกู้คืนโปรเจกต์" : Path.GetFileName(path);
                    ProjectLoading.IsVisible = true;
                    WorkspaceSurface.IsEnabled = false;
                    LoadingCancel.Focus();
                    timer.Interval = TimeSpan.FromMilliseconds(80);
                }
                var count = Volatile.Read(ref completed);
                LoadingProgress.IsIndeterminate = total == 0 || count == total;
                LoadingProgress.Maximum = Math.Max(1, total);
                LoadingProgress.Value = count;
                LoadingStage.Text = total == 0 ? "กำลังอ่านและตรวจไฟล์…" :
                    count == total ? "กำลังจัดข้อความ…" : $"กำลังตรวจภาพ {count} / {total} หน้า";
            };
            if (_fileOperation) timer.Start();
            try
            {
                project = await (started ?? ProjectFile.LoadAsync(path, cancellationToken));
                total = project.Pages.Length;
                staged = new ImportedPage?[total];
                var key = recovered || _workspaceFile is null ? null : ReadingKey(path);
                savedPage = key is null ? null : _projectPath is not null && ReadingKey(_projectPath) == key
                    ? Document.SelectedPageId : _workspace.Projects.FirstOrDefault(item => item.Key == key)?.Page;
                var selected = savedPage is null ? 0 : Math.Max(0, project.Pages.IndexOf(project.Pages.FirstOrDefault(p => p.Id == savedPage)!));
                await Task.WhenAll(ImageImport.DecodeProjectAsync(project.Pages, staged, cancellationToken, selected,
                    () => Interlocked.Increment(ref completed)), ValidateLayoutsAsync(project.Pages, cancellationToken));
            }
            finally
            {
                timer.Stop();
                if (ProjectLoading.IsVisible)
                {
                    ProjectLoading.IsVisible = false;
                    WorkspaceSurface.IsEnabled = true;
                    focus?.Focus();
                }
            }
            var pages = project.Pages;
            cancellationToken.ThrowIfCancellationRequested();
            await _guidedReviewWork;
            await FlushAutomationDraftAsync();
            if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างงานอัตโนมัติไม่สำเร็จ · งานเดิมยังเปิดอยู่");
            await CheckpointAutomationAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (_closed || lifetime != Document.DocumentId || revision != Document.Revision)
            {
                StatusText.Text = "มีการแก้ไขระหว่างเปิดไฟล์ · งานปัจจุบันยังอยู่";
                return false;
            }
            // Keep the revision check and the swap on the same UI turn.
            var discarded = _projectPath is null && _automationCache is { Unsaved: true } ? _automationCache : null;
            ReplaceProject(pages, staged, recovered ? null : Path.GetFullPath(path), project.Story, recovered, project.Workflow, savedPage, project.Dialogue);
            staged = [];
            if (discarded is not null) await CleanAutomationCacheAsync(discarded, null);
            if (!recovered)
            {
                RememberRecentProject(_projectPath!);
                await RestoreAutomationAsync();
            }
            StatusText.Text = "";
            if (!recovered) Notify(ToastActivity.OpenProject, ToastKind.Success, "เปิดโปรเจกต์แล้ว", $"{Path.GetFileName(path)} · {pages.Length} หน้า");
            return true;
        }
        finally { foreach (var image in staged) image?.Dispose(); }
    }

    private static async Task ValidateLayoutsAsync(ImmutableArray<PageDocument> pages, CancellationToken token)
    {
        // Font and layout work stays on the UI thread while workers decode images.
        var slice = System.Diagnostics.Stopwatch.StartNew();
        foreach (var page in pages)
        foreach (var text in page.Texts)
        {
            if (slice.ElapsedMilliseconds >= 12)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                slice.Restart();
            }
            token.ThrowIfCancellationRequested();
            using var layout = PageDrawing.CreateTextLayout(text);
        }
    }

    private void ReplaceProject(ImmutableArray<PageDocument> pages, IReadOnlyList<ImportedPage?> images, string? path, StoryContext? story = null, bool recovered = false, Processing.WorkflowRecipe? workflow = null, Guid? initialPage = null, DialogueScale? dialogue = null)
    {
        WorkspaceToasts.ClearVisible();
        _recoveryToastReported = false;
        DropRecoverySession();
        ResetSearch();
        _pageWorkflow = null;
        CancelTranslation();
        ResetAutomation();
        CancelOcr();
        CancelClean();
        CancelDetection();
        _detectionBatch = null; _pendingDetectionBatchReview = false;
        _batchRun = null;
        _ocrBatch = null; _pendingOcrBatchReview = false;
        TranslationStatus.Text = "";
        CancelColorPicker();
        CommitPendingEdits();
        var previousImages = _images;
        PageList.ItemsSource = null;
        _images = new();
        foreach (var image in images)
            if (image is not null) _images.Add(image);
        ObjectPicker.ItemsSource = null;
        _listedPages = [];
        _listedTexts = [];
        RememberReading();
        _projectPath = path;
        Document.LoadProject(pages, story, recovered, workflow, initialPage, dialogue);
        _formatNoticeDocument = path != null && pages.Any(p => p.HasEvidence) ? Document.DocumentId : null;
        previousImages.Dispose();
        RestoreReading();
        _reviewOpenedInspector = false;
        _editingInInspector = null;
        RestorePreferredInspector();
    }

    private async Task<bool> SaveCoreAsync(bool saveAs, CancellationToken cancellationToken)
    {
        var path = _projectPath;
        if (Document.Pages.Any(p => p.HasEvidence) && (saveAs || _formatNoticeDocument != Document.DocumentId))
        {
            if (!await ConfirmWorkspaceActionAsync("บันทึกโปรเจกต์เวอร์ชัน 15",
                "โปรเจกต์นี้เก็บสถานะงานรายกรอบ แอปรุ่นที่รองรับถึงเวอร์ชัน 14 จะเปิดไม่ได้ หากต้องการเก็บไฟล์เดิม ให้ยกเลิกแล้วเลือกบันทึกเป็น", "บันทึกต่อ"))
                return false;
        }
        if (saveAs || path is null)
        {
            var file = await PauseToastsForPickerAsync(() => StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "บันทึกโปรเจกต์", DefaultExtension = "mzk", ShowOverwritePrompt = true,
                SuggestedFileName = path is null ? "Untitled.mzk" : Path.ChangeExtension(Path.GetFileName(path), ProjectFile.PrimaryExtension), FileTypeChoices = [SaveProjectType]
            }));
            if (file is null) { StatusText.Text = "ยกเลิกบันทึก · งานยังอยู่"; return false; }
            using (file) path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกไฟล์บนเครื่องสำหรับบันทึกโปรเจกต์");
        }
        return await SaveProjectToAsync(path, cancellationToken);
    }

    private async Task<bool> ConfirmMcpBusyAsync(string action)
    {
        CommitPendingEdits();
        if (_assistantSession is not null)
            return await ConfirmWorkspaceActionAsync("ผู้ช่วยแปลกำลังทำงานอยู่",
                $"เมื่อ{action} แอปจะหยุดผู้ช่วยรอบนี้และยกเลิกคิว Clean/Fit ที่เหลือ ต้องการดำเนินการต่อหรือไม่?", "ดำเนินการต่อ");
        if (!_mcpBusy) return true;
        return await ConfirmWorkspaceActionAsync("ผู้ช่วยแปลกำลังทำงานอยู่",
            $"ผู้ช่วยกำลังส่งคำแปลลงหน้าอยู่ ต้องการ{action}หรือไม่?", "ดำเนินการต่อ");
    }

    private Guid? _formatNoticeDocument;

    private async Task<bool> ConfirmWorkspaceActionAsync(string title, string message, string confirm, string cancel = "ยกเลิก", bool quality = false)
    {
        if (ClosePrompt.IsVisible) return false;
        ClosePromptTitle.Text = title;
        KeepEditingButton.Content = cancel;
        ExportQualityInput.IsVisible = quality;
        if (quality) ExportQualityInput.Value = _exportQuality;
        ClosePromptMessage.Text = message;
        var previousFocus = FocusManager?.GetFocusedElement() as Control;
        SaveBeforeContinueButton.IsVisible = false;
        DiscardButton.Content = confirm;
        _unsavedChoice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ClosePrompt.IsVisible = true;
        RefreshFileState();
        KeepEditingButton.Focus();
        UnsavedChoice choice;
        try
        {
            choice = await _unsavedChoice.Task;
        }
        finally
        {
            _unsavedChoice = null;
            ClosePrompt.IsVisible = false;
            SaveBeforeContinueButton.IsVisible = true;
            DiscardButton.Content = "ไม่บันทึก";
            KeepEditingButton.Content = "ยกเลิก";
            ExportQualityInput.IsVisible = false;
            if (previousFocus?.Focus() != true) Canvas.Focus();
            RefreshFileState();
        }
        if (choice == UnsavedChoice.Discard) return true;
        StatusText.Text = "ยกเลิก · งานปัจจุบันยังอยู่";
        return false;
    }

    private async Task<bool> ConfirmUnsavedAsync(string action)
    {
        CommitPendingEdits();
        if (!Document.IsDirty) return true;
        ClosePromptTitle.Text = "บันทึกการแก้ไขก่อนดำเนินการต่อ?";
        ClosePromptMessage.Text = $"มีการแก้ไขที่ยังไม่ได้บันทึก ต้องการบันทึกก่อน{action}หรือไม่?";
        var previousFocus = FocusManager?.GetFocusedElement() as Control;
        _unsavedChoice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ClosePrompt.IsVisible = true;
        RefreshFileState();
        SaveBeforeContinueButton.Focus();
        var choice = await _unsavedChoice.Task;
        _unsavedChoice = null;
        ClosePrompt.IsVisible = false;
        if (previousFocus?.Focus() != true) Canvas.Focus();
        RefreshFileState();
        if (choice == UnsavedChoice.Discard) return true;
        if (choice == UnsavedChoice.Cancel)
        {
            StatusText.Text = "ยกเลิก · งานปัจจุบันยังอยู่";
            return false;
        }
        var saved = await SaveCoreAsync(false, _fileCancellation?.Token ?? CancellationToken.None);
        if (saved && Document.IsDirty) StatusText.Text = "มีการแก้ไขใหม่ระหว่างบันทึก · งานปัจจุบันยังเปิดอยู่";
        return saved && !Document.IsDirty;
    }

    private async Task RunFileOperationAsync(ToastActivity activity, Func<CancellationToken, Task> operation, string errorTitle,
        CancellationTokenSource? started = null)
    {
        using var cancellation = started ?? new CancellationTokenSource();
        if (_fileOperation || _importing || _closed) { cancellation.Cancel(); return; }
        _fileOperation = true;
        _fileCancellation = cancellation;
        ImportProgress.IsVisible = true;
        RefreshFileState();
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException) { StatusText.Text = ""; Notify(activity, ToastKind.Stopped, "หยุดทำงานกับไฟล์แล้ว"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        {
            StatusText.Text = "";
            Notify(activity, ToastKind.Error, errorTitle, "งานปัจจุบันยังเปิดอยู่", FileToastDetails(ex));
        }
        finally
        {
            _fileCancellation = null;
            _fileOperation = false;
            ImportProgress.IsVisible = IsProcessing;
            RefreshFileState();
        }
    }

    private async void OpenProjectClicked(object? sender, RoutedEventArgs e) => await RunFileOperationAsync(ToastActivity.OpenProject, async token =>
    {
        var files = await PauseToastsForPickerAsync(() => StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "เปิดโปรเจกต์", AllowMultiple = false, FileTypeFilter = [OpenProjectType]
        }));
        if (files.Count == 0) return;
        using var file = files[0];
        var path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกโปรเจกต์บนเครื่อง");
        StatusText.Text = "กำลังเปิดและตรวจโปรเจกต์…";
        await OpenProjectFromAsync(path, token);
    }, "เปิดโปรเจกต์ไม่สำเร็จ");

    private async void NewProjectClicked(object? sender, RoutedEventArgs e) => await RunFileOperationAsync(ToastActivity.NewProject, async _ =>
    {
        if (!await ConfirmMcpBusyAsync("สร้างโปรเจกต์ใหม่")) return;
        if (!await ConfirmUnsavedAsync("สร้างโปรเจกต์ใหม่")) return;
        await FlushAutomationDraftAsync();
        if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างงานอัตโนมัติไม่สำเร็จ · งานเดิมยังเปิดอยู่");
        await CheckpointAutomationAsync();
        await DiscardUnsavedCacheAsync();
        ReplaceProject([], [], null);
        StatusText.Text = "พร้อมนำเข้าภาพในโปรเจกต์ใหม่";
    }, "สร้างโปรเจกต์ไม่สำเร็จ");

    private async void SaveProjectClicked(object? sender, RoutedEventArgs e) =>
        await RunFileOperationAsync(ToastActivity.SaveProject, async token => { await SaveCoreAsync(false, token); }, "บันทึกโปรเจกต์ไม่สำเร็จ");
    private async void SaveAsClicked(object? sender, RoutedEventArgs e) =>
        await RunFileOperationAsync(ToastActivity.SaveProject, async token => { await SaveCoreAsync(true, token); }, "บันทึกโปรเจกต์ไม่สำเร็จ");
    private void CancelFileOperationClicked(object? sender, RoutedEventArgs e) => _fileCancellation?.Cancel();
    private void SaveBeforeContinueClicked(object? sender, RoutedEventArgs e) => _unsavedChoice?.TrySetResult(UnsavedChoice.Save);

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (AssistantInstallPrompt.IsVisible) { e.Cancel = true; DismissAssistantInstallPrompt(); return; }
        if (RecoveryPrompt.IsVisible) { e.Cancel = true; HideRecoveryPrompt(); return; }
        if (DetectionPrompt.IsVisible) { e.Cancel = true; DetectionCancelClicked(null, new RoutedEventArgs()); return; }
        if (BatchPrompt.IsVisible) { e.Cancel = true; CloseBatchClicked(null, new RoutedEventArgs()); return; }
        if (CleanPrompt.IsVisible) { e.Cancel = true; CleanCancelClicked(null, new RoutedEventArgs()); return; }
        if (OcrPrompt.IsVisible) { e.Cancel = true; CancelOcrReviewClicked(null, new RoutedEventArgs()); return; }
        if (TranslationPrompt.IsVisible) { e.Cancel = true; CancelCloudSettingsClicked(null, new RoutedEventArgs()); return; }
        if (_allowClose) return;
        CommitPendingEdits();
        if (_fileOperation || _importing)
        {
            e.Cancel = true;
            StatusText.Text = "กำลังทำงานกับไฟล์ · รอให้เสร็จหรือยกเลิกก่อนปิด";
            return;
        }
        if (!Document.IsDirty && !_mcpBusy && _assistantSession is null && _assistantStop.IsCompleted && _automationRun is null && _recoverySession is null && _recoveryCleanup.All(task => task.IsCompleted))
        { _applicationSettingsWindow?.Destroy(); _automationWindow?.Destroy(); return; }
        e.Cancel = true;
        await RunFileOperationAsync(ToastActivity.CloseProject, async _ =>
        {
            if (!await ConfirmMcpBusyAsync("ปิดแอป")) return;
            if (!await ConfirmUnsavedAsync("ปิดแอป")) return;
            _automationCancellation?.Cancel();
            await _automationWork;
            await FlushAutomationDraftAsync();
            if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างงานอัตโนมัติไม่สำเร็จ · รับ/บันทึกงานก่อนปิด");
            await CheckpointAutomationAsync();
            await FinishRecoveryAsync();
            await DiscardUnsavedCacheAsync();
            _automationCache?.Dispose();
            InvalidateAssistant();
            await _assistantStop;
            _allowClose = true;
            _applicationSettingsWindow?.Destroy(); _automationWindow?.Destroy();
            Close();
        }, "ปิดโปรเจกต์ไม่สำเร็จ");
    }

    private async void ExportCurrentClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.Current);
    private async void ExportReadyClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.Ready);
    private async void ExportAllClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.All);
    private async void ExportAllWebpClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.All, ExportImageFormat.Webp);
    private async void ExportAllJpegClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.All, ExportImageFormat.Jpeg);
    private async void ExportFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<ExportImageFormat>(tag, out var format))
            await ExportAsync(ExportScope.Folder, format);
    }

    private async void ExportQualityClicked(object? sender, RoutedEventArgs e)
    {
        if (await ConfirmWorkspaceActionAsync("คุณภาพ WebP / JPEG",
                "เลือกค่า 1–100 · ค่าสูงให้ภาพละเอียดขึ้นและไฟล์ใหญ่ขึ้น ใช้กับการส่งออกในหน้าต่างนี้", "ใช้ค่านี้", quality: true)
            && ExportQualityInput.Value is { } value)
        {
            _exportQuality = Math.Clamp((int)Math.Round(value), 1, 100);
            ExportQualityMenuItem.Header = $"คุณภาพ WebP / JPEG · {_exportQuality}…";
        }
    }

    private void RefreshGuidedExportMenu(IReadOnlySet<Guid>? ready)
    {
        // Flyout items are outside the window's visual tree.
        var items = ((MenuFlyout)ExportButton.Flyout!).Items.OfType<MenuItem>().ToDictionary(item => item.Name!);
        var pending = ready is null ? 0 : Document.Pages.Length - ready.Count;
        items["ExportReadyMenuItem"].IsVisible = pending > 0 && ready!.Count > 0;
        items["ExportReadyMenuItem"].Header = pending > 0 ? $"เฉพาะ {ready!.Count} หน้าที่พร้อม · ZIP" : "เฉพาะหน้าที่พร้อม · ZIP";
        items["ExportAllMenuItem"].Header = pending > 0 ? $"ทุกหน้า · รวม {pending} หน้าที่ยังค้าง · PNG · ZIP" : "ทุกหน้า · PNG · ZIP";
        items["ExportAllWebpMenuItem"].Header = pending > 0 ? $"ทุกหน้า · รวม {pending} หน้าที่ยังค้าง · WebP · ZIP" : "ทุกหน้า · WebP · ZIP";
        var all = pending > 0 ? $"ทุกหน้า · รวม {pending} หน้าที่ยังค้าง" : "ทุกหน้า";
        items["ExportAllJpegMenuItem"].Header = $"{all} · JPEG · ZIP";
        items["ExportFolderMenuItem"].Header = $"{all} · ส่งออกไปยังโฟลเดอร์…";
        items["ExportQualityMenuItem"].Header = $"คุณภาพ WebP / JPEG · {_exportQuality}…";
        items["ExportCurrentMenuItem"].Header = ready is not null && Document.SelectedPageId is { } id && !ready.Contains(id)
            ? "หน้านี้ · ยังมีงานค้าง · PNG / WebP / JPEG" : "หน้านี้ · PNG / WebP / JPEG";
    }

    private async Task ExportAsync(ExportScope scope, ExportImageFormat format = ExportImageFormat.Png) => await RunFileOperationAsync(ToastActivity.Export, async token =>
    {
        CommitPendingEdits();
        var snapshot = Document.CaptureSnapshot();
        var current = Document.SelectedPage;
        if (snapshot.Pages.IsEmpty) return;
        var ready = scope == ExportScope.Ready ? CurrentGuidedRun?.ReadyPageIds(snapshot.Pages) : null;
        ImmutableArray<PageDocument> pages = scope switch
        {
            ExportScope.Current => current is not null ? [current] : [],
            ExportScope.Ready => [.. snapshot.Pages.Where(p => ready?.Contains(p.Id) == true)],
            _ => snapshot.Pages
        };
        if (pages.IsEmpty) return;
        var quality = _exportQuality;
        var allowOverflow = false;
        if (TextFitting.FirstOverflow(pages) is { } clipped)
        {
            var detail = $"หน้า {snapshot.Pages.IndexOf(clipped.Page) + 1} · {clipped.Page.Name} · กรอบคำแปลลำดับที่ {clipped.Page.Texts.IndexOf(clipped.Text) + 1} ล้น";
            allowOverflow = await ConfirmWorkspaceActionAsync("พบข้อความล้นกรอบ",
                $"{detail}\nข้อความที่ล้นอาจทับภาพหรือถูกตัดที่ขอบหน้า หากส่งออกต่อจะใช้กับทุกกรอบในชุดนี้เท่านั้น",
                "ส่งออกต่อ", "ไปยังกรอบที่ล้น");
            if (_closed || snapshot.DocumentId != Document.DocumentId || snapshot.Pages != Document.Pages)
            {
                NotifyObsolete(ToastActivity.Export, "ยังไม่ได้ส่งออก", "งานเปลี่ยนระหว่างยืนยัน · ตรวจหน้าแล้วส่งออกใหม่");
                return;
            }
            if (!allowOverflow)
            {
                Document.SelectPage(clipped.Page.Id);
                Document.SelectText(clipped.Text.Id);
                Canvas.RegionMode = false;
                ShowInspectorForEdit();
                Canvas.Reveal(clipped.Text.RotatedBounds());
                FitTextButton.Focus();
                Notify(ToastActivity.Export, ToastKind.Warning, "ยังส่งออกไม่ได้", detail,
                    "เลือกกรอบที่ต้องแก้ให้แล้ว · กดย่ออักษรให้พอดี หรือเพิ่มความกว้าง/สูงในตำแหน่งและขนาด แล้วส่งออกอีกครั้ง");
                return;
            }
        }

        var folder = scope == ExportScope.Folder;
        var zipped = scope is ExportScope.All or ExportScope.Ready;
        string? path;
        if (ExportPickerOverride is { } pick) path = await pick(folder);
        else if (folder)
        {
            var folders = await PauseToastsForPickerAsync(() => StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = $"ส่งออก {pages.Length} หน้า · เลือกโฟลเดอร์ปลายทาง", AllowMultiple = false }));
            if (folders.Count == 0) return;
            using var selected = folders[0];
            path = selected.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกโฟลเดอร์บนเครื่อง");
        }
        else
        {
            var file = await PauseToastsForPickerAsync(() => StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = scope == ExportScope.Ready ? $"ส่งออก {pages.Length} หน้าที่พร้อม" : zipped ? $"ส่งออกทุกหน้า ({format})" : "ส่งออกหน้านี้",
                DefaultExtension = zipped ? "zip" : "png", ShowOverwritePrompt = true,
                SuggestedFileName = scope == ExportScope.Ready ? "Moxzk-ready-pages.zip"
                    : zipped ? format == ExportImageFormat.Png ? "Moxzk-pages.zip" : $"Moxzk-pages-{format.ToString().ToLowerInvariant()}.zip"
                    : Path.GetFileNameWithoutExtension(pages[0].Name) + "-translated.png",
                FileTypeChoices = zipped
                    ? [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }]
                    : [new FilePickerFileType("PNG") { Patterns = ["*.png"] }, new FilePickerFileType("WebP") { Patterns = ["*.webp"] },
                       new FilePickerFileType("JPEG") { Patterns = ["*.jpg"] }]
            }));
            if (file is null) return;
            using (file) path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกตำแหน่งส่งออกบนเครื่อง");
        }
        if (path is null) return;
        token.ThrowIfCancellationRequested();
        StatusText.Text = "กำลังส่งออกภาพ…";
        if (folder)
        {
            async Task<bool> ConfirmOverwriteAsync(IReadOnlyList<string> names)
            {
                token.ThrowIfCancellationRequested();
                var examples = string.Join(", ", names.Take(3));
                if (names.Count > 3) examples += $" และอีก {names.Count - 3} ไฟล์";
                if (!await ConfirmWorkspaceActionAsync($"เขียนทับไฟล์เดิม {names.Count} ไฟล์?",
                    $"พบไฟล์ชื่อซ้ำในโฟลเดอร์ปลายทาง\n{examples}\nจะส่งออกทั้งหมด {pages.Length} หน้า และเขียนทับเฉพาะไฟล์ชื่อซ้ำ", "เขียนทับ"))
                    return false;
                if (!_closed && snapshot.DocumentId == Document.DocumentId && snapshot.Pages == Document.Pages)
                    return true;
                StatusText.Text = "";
                NotifyObsolete(ToastActivity.Export, "ยังไม่ได้ส่งออก", "งานเปลี่ยนระหว่างยืนยัน · ตรวจหน้าแล้วส่งออกใหม่");
                return false;
            }

            if (!await PageExport.FolderAsync(path, pages, format, quality, token, allowOverflow, ConfirmOverwriteAsync))
                return;
        }
        else if (zipped)
        {
            var originalNumbers = scope == ExportScope.Ready
                ? snapshot.Pages.Select((page, i) => (page.Id, Number: i + 1)).ToDictionary(p => p.Id, p => p.Number)
                : null;
            await PageExport.ZipAsync(path, pages, cancellationToken: token, pageNumbers: originalNumbers,
                format: format, webpQuality: quality, allowOverflow: allowOverflow);
        }
        else
        {
            using var source = await Task.Run(() => ImageImport.DecodeArtwork(pages[0]), token);
            await (Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".webp" => PageExport.WebpAsync(path, pages[0], source, quality, token, allowOverflow),
                ".jpg" => PageExport.JpegAsync(path, pages[0], source, quality, token, allowOverflow),
                _ => PageExport.PngAsync(path, pages[0], source, token, allowOverflow)
            });
        }
        StatusText.Text = "";
        Notify(ToastActivity.Export, ToastKind.Success, "ส่งออกภาพแล้ว", $"{Path.GetFileName(path)} · {pages.Length} หน้า");
    }, "ส่งออกภาพไม่สำเร็จ");

    private void RefreshFileState()
    {
        var available = !_fileOperation && !_importing;
        NewProjectButton.IsEnabled = OpenProjectButton.IsEnabled = available;
        RefreshImportAvailability();
        RefreshPageCommands();
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = available && (Document.Pages.Length > 0 || Document.IsDirty || _projectPath is not null);
        ExportButton.IsEnabled = available && !Document.Pages.IsEmpty;
        CancelFileButton.IsVisible = _fileOperation && !ClosePrompt.IsVisible;
        WorkStateIcon.IsVisible = Document.IsDirty;
        HeaderSaveState.Text = Document.IsDirty ? "ยังไม่บันทึก" : _projectPath is null ? "" : "บันทึกแล้ว";
        HeaderSaveState.IsVisible = !string.IsNullOrEmpty(HeaderSaveState.Text);
        FileSaveState.Text = Document.IsDirty ? "มีการแก้ไข · Ctrl+S เพื่อบันทึก" : Path.GetFileName(_projectPath) ?? "";
        FileSaveState.Foreground = Document.IsDirty ? (IBrush)this.FindResource("WarningBrush")! : (IBrush)this.FindResource("TextSecondaryBrush")!;
        ToolTip.SetTip(FileSaveState, _projectPath ?? "ยังไม่มีตำแหน่งบันทึกโปรเจกต์");
        var name = _projectPath is null ? "โปรเจกต์ใหม่" : Path.GetFileNameWithoutExtension(_projectPath);
        DocumentIdentity.Text = name + (Document.IsDirty ? " *" : "");
        ToolTip.SetTip(DocumentIdentity, _projectPath ?? name);
        Title = $"Moxzk — {name}{(Document.IsDirty ? " *" : "")}";
        RefreshTranslationState();
        RefreshSearchActions();
        RefreshLayerCommands();
        RefreshFitState();
        RefreshRecoveryControls();
    }

    private void RefreshImportAvailability() => ImportButton.IsEnabled = AddPagesButton.IsEnabled = EmptyImportButton.IsEnabled =
        !_fileOperation && !_importing && !GuidedPagesLocked;
}
