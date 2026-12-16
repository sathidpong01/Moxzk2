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
    private enum ExportScope { Current, Ready, All }
    private string? _projectPath;
    private bool _fileOperation;
    private CancellationTokenSource? _fileCancellation;
    private TaskCompletionSource<UnsavedChoice>? _unsavedChoice;
    private static readonly FilePickerFileType ProjectType = new("โปรเจกต์ Moxzk") { Patterns = ["*.moxzk"] };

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

    private async Task<bool> OpenProjectCoreAsync(string path, bool recovered, CancellationToken cancellationToken)
    {
        var project = await ProjectFile.LoadAsync(path, cancellationToken);
        var pages = project.Pages;
        var staged = new ImportedPage[pages.Length];
        try
        {
            await Task.WhenAll(ImageImport.DecodeProjectAsync(pages, staged, cancellationToken),
                ValidateLayoutsAsync(pages, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            if (!await ConfirmUnsavedAsync("เปิดโปรเจกต์อื่น")) return false;
            cancellationToken.ThrowIfCancellationRequested();
            await _guidedReviewWork;
            await FlushAutomationDraftAsync();
            if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างงานอัตโนมัติไม่สำเร็จ · งานเดิมยังเปิดอยู่");
            await CheckpointAutomationAsync();
            cancellationToken.ThrowIfCancellationRequested();
            ReplaceProject(pages, staged, recovered ? null : Path.GetFullPath(path), project.Story, recovered, project.Workflow);
            staged = [];
            if (!recovered) await RestoreAutomationAsync();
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

    private void ReplaceProject(ImmutableArray<PageDocument> pages, IReadOnlyList<ImportedPage> images, string? path, StoryContext? story = null, bool recovered = false, Processing.WorkflowRecipe? workflow = null)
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
        var previousImages = _images.Values.ToArray();
        _images.Clear();
        foreach (var image in images) _images.Add(image.Document.Id, image);
        PageList.ItemsSource = null;
        ObjectPicker.ItemsSource = null;
        _listedPages = [];
        _listedTexts = [];
        RememberReading();
        _projectPath = path;
        Document.LoadProject(pages, story, recovered, workflow);
        foreach (var image in previousImages) image.Dispose();
        RestoreReading();
        _reviewOpenedInspector = false;
        _editingInInspector = null;
        RestorePreferredInspector();
    }

    private async Task<bool> SaveCoreAsync(bool saveAs, CancellationToken cancellationToken)
    {
        var path = _projectPath;
        if (saveAs || path is null)
        {
            var file = await PauseToastsForPickerAsync(() => StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "บันทึกโปรเจกต์", DefaultExtension = "moxzk", ShowOverwritePrompt = true,
                SuggestedFileName = path is null ? "Untitled.moxzk" : Path.GetFileName(path), FileTypeChoices = [ProjectType]
            }));
            if (file is null) { StatusText.Text = "ยกเลิกบันทึก · งานยังอยู่"; return false; }
            using (file) path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกไฟล์บนเครื่องสำหรับบันทึกโปรเจกต์");
        }
        return await SaveProjectToAsync(path, cancellationToken);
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

    private async Task RunFileOperationAsync(ToastActivity activity, Func<CancellationToken, Task> operation, string errorTitle)
    {
        if (_fileOperation || _importing || _closed) return;
        _fileOperation = true;
        using var cancellation = new CancellationTokenSource();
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
            Title = "เปิดโปรเจกต์", AllowMultiple = false, FileTypeFilter = [ProjectType]
        }));
        if (files.Count == 0) return;
        using var file = files[0];
        var path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกโปรเจกต์บนเครื่อง");
        StatusText.Text = "กำลังเปิดและตรวจโปรเจกต์…";
        await OpenProjectFromAsync(path, token);
    }, "เปิดโปรเจกต์ไม่สำเร็จ");

    private async void NewProjectClicked(object? sender, RoutedEventArgs e) => await RunFileOperationAsync(ToastActivity.NewProject, async _ =>
    {
        if (!await ConfirmUnsavedAsync("สร้างโปรเจกต์ใหม่")) return;
        await FlushAutomationDraftAsync();
        if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างงานอัตโนมัติไม่สำเร็จ · งานเดิมยังเปิดอยู่");
        await CheckpointAutomationAsync();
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
        if (!Document.IsDirty && _automationRun is null && _recoverySession is null && _recoveryCleanup.All(task => task.IsCompleted))
        { _applicationSettingsWindow?.Destroy(); _automationWindow?.Destroy(); return; }
        e.Cancel = true;
        await RunFileOperationAsync(ToastActivity.CloseProject, async _ =>
        {
            if (!await ConfirmUnsavedAsync("ปิดแอป")) return;
            _automationCancellation?.Cancel();
            await _automationWork;
            await FlushAutomationDraftAsync();
            if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างงานอัตโนมัติไม่สำเร็จ · รับ/บันทึกงานก่อนปิด");
            await CheckpointAutomationAsync();
            await FinishRecoveryAsync();
            _allowClose = true;
            _applicationSettingsWindow?.Destroy(); _automationWindow?.Destroy();
            Close();
        }, "ปิดโปรเจกต์ไม่สำเร็จ");
    }

    private async void ExportCurrentClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.Current);
    private async void ExportReadyClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.Ready);
    private async void ExportAllClicked(object? sender, RoutedEventArgs e) => await ExportAsync(ExportScope.All);

    private void RefreshGuidedExportMenu(IReadOnlySet<Guid>? ready)
    {
        // Flyout items are outside the window's visual tree.
        var items = ((MenuFlyout)ExportButton.Flyout!).Items.OfType<MenuItem>().ToDictionary(item => item.Name!);
        var pending = ready is null ? 0 : Document.Pages.Length - ready.Count;
        items["ExportReadyMenuItem"].IsVisible = pending > 0 && ready!.Count > 0;
        items["ExportReadyMenuItem"].Header = pending > 0 ? $"เฉพาะ {ready!.Count} หน้าที่พร้อม · ZIP" : "เฉพาะหน้าที่พร้อม · ZIP";
        items["ExportAllMenuItem"].Header = pending > 0 ? $"ทุกหน้า · รวม {pending} หน้าที่ยังค้าง · ZIP" : "ทุกหน้า · ZIP";
        items["ExportCurrentMenuItem"].Header = ready is not null && Document.SelectedPageId is { } id && !ready.Contains(id)
            ? "หน้านี้ · ยังมีงานค้าง · PNG" : "หน้านี้ · PNG";
    }

    private async Task ExportAsync(ExportScope scope) => await RunFileOperationAsync(ToastActivity.Export, async token =>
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
        var overflow = TextFitting.FirstOverflow(pages);
        if (overflow is { } clipped)
        {
            Document.SelectPage(clipped.Page.Id); Document.SelectText(clipped.Text.Id);
            Canvas.RegionMode = false; ShowInspectorForEdit(); FitTextButton.Focus();
            Notify(ToastActivity.Export, ToastKind.Warning, "ยังส่งออกไม่ได้",
                $"หน้า {Document.Pages.IndexOf(clipped.Page) + 1}: {clipped.Page.Name} · กรอบคำแปลลำดับที่ {clipped.Page.Texts.IndexOf(clipped.Text) + 1} ล้น",
                "เลือกกรอบที่ต้องแก้ให้แล้ว · กดย่ออักษรให้พอดี หรือเพิ่มความกว้าง/สูงในตำแหน่งและขนาด แล้วส่งออกอีกครั้ง");
            return;
        }
        var zipped = scope != ExportScope.Current;
        var extension = zipped ? "zip" : "png";
        var file = await PauseToastsForPickerAsync(() => StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = scope == ExportScope.Ready ? $"ส่งออก {pages.Length} หน้าที่พร้อม" : zipped ? "ส่งออกทุกหน้า" : "ส่งออกหน้านี้",
            DefaultExtension = extension, ShowOverwritePrompt = true,
            SuggestedFileName = scope == ExportScope.Ready ? "Moxzk-ready-pages.zip"
                : zipped ? "Moxzk-pages.zip" : Path.GetFileNameWithoutExtension(pages[0].Name) + "-translated.png",
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }]
        }));
        if (file is null) return;
        string path;
        using (file) path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกตำแหน่งส่งออกบนเครื่อง");
        StatusText.Text = "กำลังส่งออกภาพ…";
        if (zipped)
        {
            var originalNumbers = scope == ExportScope.Ready
                ? snapshot.Pages.Select((page, i) => (page.Id, Number: i + 1)).ToDictionary(p => p.Id, p => p.Number)
                : null;
            await PageExport.ZipAsync(path, pages, _images.ToDictionary(pair => pair.Key, pair => pair.Value.Image), token, originalNumbers);
        }
        else await PageExport.PngAsync(path, pages[0], _images[pages[0].Id].Image, token);
        StatusText.Text = "";
        Notify(ToastActivity.Export, ToastKind.Success, "ส่งออกภาพแล้ว", $"{Path.GetFileName(path)} · {pages.Length} หน้า");
    }, "ส่งออกภาพไม่สำเร็จ");

    private void RefreshFileState()
    {
        var available = !_fileOperation && !_importing;
        NewProjectButton.IsEnabled = OpenProjectButton.IsEnabled = available;
        RefreshImportAvailability();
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
