using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private string? _recoveryRoot;
    private RecoverySession? _recoverySession;
    private DispatcherTimer? _recoveryTimer;
    private Task? _recoveryWrite;
    private ProjectSnapshot? _lastRecoverySnapshot;
    private readonly List<Task> _recoveryCleanup = [];
    private bool _recoveryLoading;
    private int _recoveryListRequest;

    private void InitializeRecovery(string? root)
    {
        _recoveryRoot = root is null ? null : Path.GetFullPath(root);
        RecoveryButton.IsVisible = root is not null;
        Opened += async (_, _) =>
        {
            if (_applicationPreferences.RecoveryEnabled) _recoveryTimer?.Start();
            if (PendingOpen is { } pending)
            {
                PendingOpen = null;
                await OpenStartupProjectAsync(pending);
            }
            else if (PendingImages.Length > 0) await ImportStartupImagesAsync(PendingImages);
            if (root is not null && _projectPath is null) await ShowRecoveryListAsync(automatic: true);
        };
        if (root is null) return;
        _recoveryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_applicationPreferences.RecoverySeconds) };
        _recoveryTimer.Tick += async (_, _) => await CheckpointRecoveryAsync();
        Document.Changed += RecoveryDocumentChanged;
        Closed += (_, _) => { _recoveryTimer.Stop(); Document.Changed -= RecoveryDocumentChanged; };
    }

    private void RecoveryDocumentChanged() { if (!Document.IsRestoringIntermediateHistory && !Document.IsDirty) DropRecoverySession(); }

    internal Task CheckpointRecoveryAsync()
    {
        if (_recoveryWrite is { IsCompleted: false }) return _recoveryWrite;
        if (_recoveryRoot is null || _closed || _fileOperation || _importing || !Document.IsDirty) return Task.CompletedTask;
        var snapshot = Document.CaptureSnapshot(commitEdit: false);
        if (_lastRecoverySnapshot is { } previous && snapshot.DocumentId == previous.DocumentId &&
            snapshot.Pages == previous.Pages && snapshot.Story == previous.Story &&
            snapshot.Workflow == previous.Workflow && snapshot.Dialogue == previous.Dialogue)
            return Task.CompletedTask;
        try
        {
            var session = _recoverySession ??= RecoverySession.Create(_recoveryRoot, _projectPath ?? "Untitled");
            return _recoveryWrite = WriteRecoveryAsync(session, snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ShowRecoveryWriteError(ex); return Task.CompletedTask; }
    }

    private async Task WriteRecoveryAsync(RecoverySession session, ProjectSnapshot snapshot)
    {
        try
        {
            await session.SaveAsync(snapshot);
            if (_recoverySession != session || _closed || Document.DocumentId != snapshot.DocumentId) return;
            _lastRecoverySnapshot = snapshot;
            _recoveryToastReported = false;
            if (!CanvasToolActive) StatusText.Text = "เก็บสำเนากู้คืนอัตโนมัติแล้ว · Ctrl+S เพื่อบันทึกโปรเจกต์";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (!_closed && _recoverySession == session) ShowRecoveryWriteError(ex); }
    }

    private bool CanvasToolActive => Canvas.AddMode || Canvas.RegionMode || Canvas.PaintMode != PaintTool.None || Canvas.GestureActive;

    private void ShowRecoveryWriteError(Exception error)
    {
        if (!CanvasToolActive) StatusText.Text = "เก็บสำเนากู้คืนไม่สำเร็จ · Ctrl+S เพื่อบันทึกโปรเจกต์";
        if (_recoveryToastReported) return;
        _recoveryToastReported = true;
        Notify(Controls.ToastActivity.Recovery, Controls.ToastKind.Error, "เก็บสำเนากู้คืนไม่สำเร็จ",
            "กด Ctrl+S เพื่อบันทึกโปรเจกต์", FileToastDetails(error));
    }

    private void DropRecoverySession()
    {
        var session = _recoverySession;
        _recoverySession = null; _lastRecoverySnapshot = null; _recoveryWrite = null;
        if (session is null) return;
        _recoveryCleanup.RemoveAll(task => task.IsCompleted);
        _recoveryCleanup.Add(DiscardRecoveryAsync(session));
    }

    private async Task DiscardRecoveryAsync(RecoverySession session)
    {
        try { await session.DiscardAsync(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (!_closed) StatusText.Text = "ลบสำเนากู้คืนเดิมไม่สำเร็จ · เก็บไฟล์ไว้ · " + FileToastDetails(ex); }
        finally { await session.DisposeAsync(); }
    }

    internal async Task FinishRecoveryAsync()
    {
        _recoveryTimer?.Stop(); DropRecoverySession();
        await Task.WhenAll(_recoveryCleanup.ToArray());
    }

    private void RefreshRecoveryControls()
    {
        RecoveryButton.IsEnabled = _recoveryRoot is not null && !_recoveryLoading && BatchAvailable && !IsProcessing && !BatchPrompt.IsVisible && !RecoveryPrompt.IsVisible;
        var selected = RecoveryList.SelectedItem is RecoveryEntry && !_recoveryLoading;
        RecoveryResumeButton.IsEnabled = RecoveryDeleteButton.IsEnabled = selected;
        RecoveryLaterButton.IsEnabled = !_recoveryLoading;
    }

    private async void RecoveryClicked(object? sender, RoutedEventArgs e) => await ShowRecoveryListAsync();
    private void RecoverySelected(object? sender, SelectionChangedEventArgs e) => RefreshRecoveryControls();

    internal async Task ShowRecoveryListAsync(bool automatic = false)
    {
        if (_recoveryRoot is null || _closed || _fileOperation || _importing || IsProcessing || _recoveryLoading) return;
        var request = ++_recoveryListRequest; var lifetime = Document.DocumentId;
        _recoveryLoading = true; RefreshRecoveryControls();
        try
        {
            var entries = await Task.Run(() => RecoverySession.FindAbandoned(_recoveryRoot));
            if (_closed || request != _recoveryListRequest || lifetime != Document.DocumentId || !BatchAvailable || IsProcessing || BatchPrompt.IsVisible || automatic && (Document.IsDirty || !Document.Pages.IsEmpty)) return;
            RecoveryList.ItemsSource = entries; RecoveryList.SelectedIndex = entries.Length > 0 ? 0 : -1;
            if (entries.Length == 0) { if (RecoveryPrompt.IsVisible) HideRecoveryPrompt(); else if (!automatic) StatusText.Text = "ไม่มีสำเนากู้คืนจากงานที่ปิดผิดปกติ"; return; }
            RecoveryPrompt.IsVisible = true; WorkspaceSurface.IsEnabled = false;
            RecoveryStatus.Text = "กู้คืนเป็นโปรเจกต์ใหม่ที่ยังไม่บันทึก · ไม่เขียนทับไฟล์ต้นฉบับ · คิว/ร่างที่ยังไม่รับไม่รวมในสำเนา";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (!_closed) StatusText.Text = "อ่านสำเนากู้คืนไม่สำเร็จ · " + FileToastDetails(ex); }
        finally { _recoveryLoading = false; if (!_closed) { RefreshRecoveryControls(); if (RecoveryPrompt.IsVisible) RecoveryResumeButton.Focus(); } }
    }

    private void HideRecoveryPrompt()
    {
        _recoveryListRequest++; RecoveryPrompt.IsVisible = false; WorkspaceSurface.IsEnabled = true;
        Canvas.Focus(); RefreshRecoveryControls();
    }
    private void RecoveryLaterClicked(object? sender, RoutedEventArgs e) => HideRecoveryPrompt();

    internal async Task<bool> RestoreRecoveryAsync(RecoveryEntry entry, CancellationToken token = default)
    {
        if (_recoveryRoot is null) return false;
        if (RecoveryPrompt.IsVisible) HideRecoveryPrompt();
        var session = RecoverySession.Claim(_recoveryRoot, entry) ?? throw new IOException("สำเนานี้ถูกใช้โดยหน้าต่างอื่น หรือไม่มีอยู่แล้ว");
        try
        {
            if (!await OpenProjectCoreAsync(session.CheckpointPath, true, token)) return false;
            _recoverySession = session; _lastRecoverySnapshot = Document.CaptureSnapshot(commitEdit: false);
            StatusText.Text = "กู้คืนงานแล้ว · Ctrl+S เพื่อเลือกไฟล์บันทึกใหม่"; return true;
        }
        finally { if (_recoverySession != session) await session.DisposeAsync(); }
    }

    private async void RecoveryResumeClicked(object? sender, RoutedEventArgs e)
    {
        if (RecoveryList.SelectedItem is not RecoveryEntry entry) return;
        HideRecoveryPrompt();
        await RunFileOperationAsync(Controls.ToastActivity.Recovery, async token => { await RestoreRecoveryAsync(entry, token); },
            "กู้คืนโปรเจกต์ไม่สำเร็จ");
    }
    private async void RecoveryDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (_recoveryRoot is null || RecoveryList.SelectedItem is not RecoveryEntry entry || _recoveryLoading) return;
        _recoveryLoading = true; RefreshRecoveryControls();
        var deleted = false;
        try
        {
            await using var session = RecoverySession.Claim(_recoveryRoot, entry) ?? throw new IOException("สำเนานี้ถูกใช้โดยหน้าต่างอื่น");
            await session.DiscardAsync();
            deleted = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { RecoveryStatus.Text = "ลบสำเนาไม่สำเร็จ · " + FileToastDetails(ex); }
        finally { _recoveryLoading = false; RefreshRecoveryControls(); }
        if (deleted) await ShowRecoveryListAsync();
    }
}
