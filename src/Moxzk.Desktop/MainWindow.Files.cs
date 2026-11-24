using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Avalonia.Platform.Storage;
using Moxzk.Desktop.Controls;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private enum UnsavedChoice { Save, Discard, Cancel }
    private string? _projectPath;
    private bool _fileOperation;
    private CancellationTokenSource? _fileCancellation;
    private TaskCompletionSource<UnsavedChoice>? _unsavedChoice;
    private static readonly FilePickerFileType ProjectType = new("Moxzk project") { Patterns = ["*.moxzk"] };

    private void CommitPendingEdits()
    {
        Canvas.EndInteraction();
        FontFamilyInput.IsDropDownOpen = false;
        ColorButton.Flyout?.Hide();
        OutlineButton.Flyout?.Hide();
        SpacingButton.Flyout?.Hide();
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
        _projectPath = Path.GetFullPath(path);
        try { await MoveAutomationCacheAsync(); }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            RefreshFileState();
            Notify(ToastKind.Warning, "บันทึกโปรเจกต์แล้ว / Project saved", "ร่าง Workflow ยังอยู่ที่เดิม", FileToastDetails(ex));
            return true;
        }
        RefreshFileState();
        StatusText.Text = "";
        Notify(ToastKind.Success, "บันทึกโปรเจกต์แล้ว / Project saved",
            Document.IsDirty ? "มีการแก้ไขใหม่ที่ยังไม่ได้บันทึก" : Path.GetFileName(path));
        return true;
    }

    public Task<bool> OpenProjectFromAsync(string path, CancellationToken cancellationToken = default) => OpenProjectCoreAsync(path, false, cancellationToken);

    private async Task<bool> OpenProjectCoreAsync(string path, bool recovered, CancellationToken cancellationToken)
    {
        var project = await ProjectFile.LoadAsync(path, cancellationToken);
        var pages = project.Pages;
        var staged = new List<ImportedPage>();
        try
        {
            foreach (var page in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                staged.Add(await ImageImport.DecodeAsync(page, cancellationToken));
                // Validate font/layout input before replacing the owner's current project.
                foreach (var text in page.Texts) { using var layout = PageDrawing.CreateTextLayout(text); }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!await ConfirmUnsavedAsync("เปิดโปรเจกต์อื่น")) return false;
            cancellationToken.ThrowIfCancellationRequested();
            await _guidedReviewWork;
            await FlushAutomationDraftAsync();
            if (_automationDraftDirty) throw new InvalidDataException("เก็บร่าง workflow ไม่สำเร็จ · งานเดิมยังเปิดอยู่ / Draft could not be saved.");
            await CheckpointAutomationAsync();
            ReplaceProject(pages, staged, recovered ? null : Path.GetFullPath(path), project.Story, recovered, project.Workflow);
            if (!recovered) await RestoreAutomationAsync();
            staged.Clear();
            StatusText.Text = "";
            if (!recovered) Notify(ToastKind.Success, "เปิดโปรเจกต์แล้ว / Project opened", $"{Path.GetFileName(path)} · {pages.Length} หน้า");
            return true;
        }
        finally { foreach (var image in staged) image.Dispose(); }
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
        CommitPendingEdits();
        var previousImages = _images.Values.ToArray();
        _images.Clear();
        foreach (var image in images) _images.Add(image.Document.Id, image);
        PageList.ItemsSource = null;
        ObjectPicker.ItemsSource = null;
        _listedPages = [];
        _listedTexts = [];
        _projectPath = path;
        Document.LoadProject(pages, story, recovered, workflow);
        foreach (var image in previousImages) image.Dispose();
        ShowProperties();
    }

    private async Task<bool> SaveCoreAsync(bool saveAs, CancellationToken cancellationToken)
    {
        var path = _projectPath;
        if (saveAs || path is null)
        {
            var file = await PauseToastsForPickerAsync(() => StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "บันทึกโปรเจกต์ / Save project", DefaultExtension = "moxzk", ShowOverwritePrompt = true,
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

    private async Task RunFileOperationAsync(Func<CancellationToken, Task> operation, string errorTitle = "ทำงานกับไฟล์ไม่สำเร็จ / File operation failed")
    {
        if (_fileOperation || _importing || _closed) return;
        _fileOperation = true;
        using var cancellation = new CancellationTokenSource();
        _fileCancellation = cancellation;
        ImportProgress.IsVisible = true;
        RefreshFileState();
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException) { StatusText.Text = ""; Notify(ToastKind.Stopped, "หยุดทำงานกับไฟล์แล้ว / File operation stopped"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        {
            StatusText.Text = "";
            Notify(ToastKind.Error, errorTitle, "งานปัจจุบันยังเปิดอยู่", FileToastDetails(ex));
        }
        finally
        {
            _fileCancellation = null;
            _fileOperation = false;
            ImportProgress.IsVisible = IsProcessing;
            RefreshFileState();
        }
    }

    private async void OpenProjectClicked(object? sender, RoutedEventArgs e) => await RunFileOperationAsync(async token =>
    {
        var files = await PauseToastsForPickerAsync(() => StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "เปิดโปรเจกต์ / Open project", AllowMultiple = false, FileTypeFilter = [ProjectType]
        }));
        if (files.Count == 0) return;
        using var file = files[0];
        var path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกโปรเจกต์บนเครื่อง");
        StatusText.Text = "กำลังเปิดและตรวจโปรเจกต์…";
        await OpenProjectFromAsync(path, token);
    }, "เปิดโปรเจกต์ไม่สำเร็จ / Could not open project");

    private async void NewProjectClicked(object? sender, RoutedEventArgs e) => await RunFileOperationAsync(async _ =>
    {
        if (!await ConfirmUnsavedAsync("สร้างโปรเจกต์ใหม่")) return;
        await FlushAutomationDraftAsync();
        if (_automationDraftDirty) throw new InvalidDataException("เก็บร่าง workflow ไม่สำเร็จ · งานเดิมยังเปิดอยู่ / Draft could not be saved.");
        await CheckpointAutomationAsync();
        ReplaceProject([], [], null);
        StatusText.Text = "พร้อมนำเข้าภาพในโปรเจกต์ใหม่";
    });

    private async void SaveProjectClicked(object? sender, RoutedEventArgs e) =>
        await RunFileOperationAsync(async token => { await SaveCoreAsync(false, token); }, "บันทึกโปรเจกต์ไม่สำเร็จ / Could not save project");
    private async void SaveAsClicked(object? sender, RoutedEventArgs e) =>
        await RunFileOperationAsync(async token => { await SaveCoreAsync(true, token); }, "บันทึกโปรเจกต์ไม่สำเร็จ / Could not save project");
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
        await RunFileOperationAsync(async _ =>
        {
            if (!await ConfirmUnsavedAsync("ปิดแอป")) return;
            _automationCancellation?.Cancel();
            await _automationWork;
            await FlushAutomationDraftAsync();
            if (_automationDraftDirty) throw new InvalidDataException("เก็บร่าง workflow ไม่สำเร็จ · รับ/บันทึกงานก่อนปิด / Preserve the pending draft before closing.");
            await CheckpointAutomationAsync();
            await FinishRecoveryAsync();
            _allowClose = true;
            _applicationSettingsWindow?.Destroy(); _automationWindow?.Destroy();
            Close();
        });
    }

    private async void ExportCurrentClicked(object? sender, RoutedEventArgs e) => await ExportAsync(false);
    private async void ExportAllClicked(object? sender, RoutedEventArgs e) => await ExportAsync(true);

    private async Task ExportAsync(bool allPages) => await RunFileOperationAsync(async token =>
    {
        CommitPendingEdits();
        var snapshot = Document.CaptureSnapshot();
        var current = Document.SelectedPage;
        if (snapshot.Pages.IsEmpty || current is null) return;
        var overflow = TextFitting.FirstOverflow(allPages ? snapshot.Pages : [current]);
        if (overflow is { } clipped)
        {
            Document.SelectPage(clipped.Page.Id); Document.SelectText(clipped.Text.Id);
            SetInspectorDocked(true);
            Canvas.RegionMode = false; ShowProperties(); FitTextButton.Focus();
            Notify(ToastKind.Warning, "ยังส่งออกไม่ได้ / Export blocked",
                $"หน้า {Document.Pages.IndexOf(clipped.Page) + 1}: {clipped.Page.Name} · กรอบคำแปลลำดับที่ {clipped.Page.Texts.IndexOf(clipped.Text) + 1} ล้น",
                "เลือกกรอบที่ต้องแก้ให้แล้ว · กดย่ออักษรให้พอดี หรือขยายกรอบคำแปล แล้วส่งออกอีกครั้ง");
            return;
        }
        var extension = allPages ? "zip" : "png";
        var file = await PauseToastsForPickerAsync(() => StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = allPages ? "ส่งออกทุกหน้า / Export all pages" : "ส่งออกหน้านี้ / Export current page",
            DefaultExtension = extension, ShowOverwritePrompt = true,
            SuggestedFileName = allPages ? "Moxzk-pages.zip" : Path.GetFileNameWithoutExtension(current.Name) + "-translated.png",
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }]
        }));
        if (file is null) return;
        string path;
        using (file) path = file.TryGetLocalPath() ?? throw new NotSupportedException("กรุณาเลือกตำแหน่งส่งออกบนเครื่อง");
        StatusText.Text = "กำลังส่งออกภาพ…";
        if (allPages) await PageExport.ZipAsync(path, snapshot.Pages, _images.ToDictionary(pair => pair.Key, pair => pair.Value.Image), token);
        else await PageExport.PngAsync(path, current, _images[current.Id].Image, token);
        StatusText.Text = "";
        Notify(ToastKind.Success, "ส่งออกภาพแล้ว / Export complete", $"{Path.GetFileName(path)} · {(allPages ? snapshot.Pages.Length : 1)} หน้า");
    }, "ส่งออกภาพไม่สำเร็จ / Export failed");

    private void RefreshFileState()
    {
        var available = !_fileOperation && !_importing;
        NewProjectButton.IsEnabled = OpenProjectButton.IsEnabled = available;
        ImportButton.IsEnabled = AddPagesButton.IsEnabled = EmptyImportButton.IsEnabled = available;
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = available && (Document.Pages.Length > 0 || Document.IsDirty || _projectPath is not null);
        ExportButton.IsEnabled = available && !Document.Pages.IsEmpty;
        CancelFileButton.IsVisible = _fileOperation && !ClosePrompt.IsVisible;
        WorkStateIcon.IsVisible = Document.IsDirty;
        HeaderSaveState.Text = Document.IsDirty ? "ยังไม่บันทึก" : _projectPath is null ? "โปรเจกต์ใหม่" : "บันทึกแล้ว";
        FileSaveState.Text = Document.IsDirty ? "มีการแก้ไข · Ctrl+S เพื่อบันทึก" : _projectPath is null ? "พร้อมเริ่มงาน" : Path.GetFileName(_projectPath);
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
}
