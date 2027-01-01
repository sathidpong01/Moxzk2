using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;
using Moxzk.Desktop.Processing.Gpu;
using Avalonia.Threading;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private AppPreferences _applicationPreferences = new();
    private SettingsWindow? _applicationSettingsWindow;
    private bool _gpuChecking;
    internal SettingsWindow SettingsSurface => _applicationSettingsWindow!;

    private void SetApplicationPreferences(AppPreferences preferences)
    {
        _applicationPreferences = preferences;
        Canvas.DefaultFontFamily = preferences.DefaultFontFamily;
    }

    private void InitializeSettingsSurface()
    {
        // Reuse the existing Google controls and handlers. Their original name scope
        // remains accessible to commands/tests; there is only one live form.
        GoogleSettingsHost.Content = null;
        GoogleSettingsContent.Children.Remove(GoogleSettingsActions);
        GoogleSettingsContent.Children.Remove(CloudSettingsStatus);
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(CloudSettingsStatus, 0);
        Grid.SetColumn(GoogleSettingsActions, 1);
        footer.Children.Add(CloudSettingsStatus); footer.Children.Add(GoogleSettingsActions);
        TranslationPrompt.Child = null;
        _applicationSettingsWindow = new SettingsWindow(GoogleSettingsContent, footer);
        _applicationSettingsWindow.Categories.SelectionChanged += (_, _) =>
        {
            if (!_applicationSettingsWindow.IsVisible || _applicationSettingsWindow.Categories.SelectedIndex < 0) return;
            _workspace.Category = _applicationSettingsWindow.Categories.SelectedIndex;
            ScheduleWorkspaceSave();
        };
        _applicationSettingsWindow.CancelRequested += () => CancelCloudSettingsClicked(null, new RoutedEventArgs());
        _applicationSettingsWindow.InstallAntigravityMcpRequested += () => RunSettingsAction(InstallAntigravityMcpFromUiAsync, Controls.ToastActivity.Settings, "ติดตั้งตัวเชื่อมผู้ช่วยแปลไม่สำเร็จ");
        _applicationSettingsWindow.CopyMcpConfigRequested += () => RunSettingsAction(CopyMcpConfigAsync, Controls.ToastActivity.Settings, "คัดลอกค่าตั้งต้นขั้นสูงไม่สำเร็จ");
        _applicationSettingsWindow.InstallRequested += clean => RunSettingsAction(() => InstallLocalModelAsync(clean), Controls.ToastActivity.ModelInstall, "เตรียมโมเดลไม่สำเร็จ");
        _applicationSettingsWindow.InstallAutoOcrRequested += () => RunSettingsAction(InstallAutoOcrAsync, Controls.ToastActivity.ReaderInstall, "เตรียมตัวอ่านไม่สำเร็จ");
        _applicationSettingsWindow.TestImageRequested += () => RunSettingsAction(() => TestSettingsAsync(image: true), Controls.ToastActivity.Settings, "ทดสอบการเชื่อมต่อไม่สำเร็จ");
        _applicationSettingsWindow.InstallGpuRequested += () => RunSettingsAction(() => PrepareGpuAsync(true), Controls.ToastActivity.Gpu, "เตรียม GPU ไม่สำเร็จ");
        _applicationSettingsWindow.RecheckGpuRequested += () => RunSettingsAction(() => PrepareGpuAsync(false), Controls.ToastActivity.Gpu, "ตรวจ GPU ไม่สำเร็จ");
        var settings = _applicationSettingsWindow;
        settings.GpuDriverRequested += () => RunSettingsAction(async () =>
        {
            if (!await settings.Launcher.LaunchUriAsync(new Uri("https://www.nvidia.com/Download/index.aspx")))
                NotifySettings(Controls.ToastActivity.Gpu, Controls.ToastKind.Error, "เปิดหน้าไดรเวอร์ไม่สำเร็จ");
        }, Controls.ToastActivity.Gpu, "เปิดหน้าไดรเวอร์ไม่สำเร็จ");
        void GpuChanged() => Dispatcher.UIThread.Post(() => { if (!_closed) _applicationSettingsWindow?.RefreshGpu(); });
        GpuAcceleration.Changed += GpuChanged;
        Closed += (_, _) => GpuAcceleration.Changed -= GpuChanged;
        Opened += (_, _) => { if (_applicationPreferences.GpuEnabled) RunSettingsAction(() => PrepareGpuAsync(false)); };
        settings.RemoveStorageRequested += item => RunSettingsAction(() => RemoveStorageAsync(item),
            Controls.ToastActivity.Settings, "ลบไฟล์ไม่สำเร็จ");
        settings.OpenStorageRequested += () => RunSettingsAction(async () =>
        {
            Directory.CreateDirectory(_translationStore.DirectoryPath);
            if (!await settings.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_translationStore.DirectoryPath)))
                NotifySettings(Controls.ToastActivity.Settings, Controls.ToastKind.Error, "เปิดโฟลเดอร์เก็บข้อมูลไม่สำเร็จ");
        }, Controls.ToastActivity.Settings, "เปิดโฟลเดอร์เก็บข้อมูลไม่สำเร็จ");
        CloudProfileName.AddHandler(KeyDownEvent, GoogleProfileNameKeyDown, RoutingStrategies.Tunnel);
        _applicationSettingsWindow.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (!settings.CancelStorageConfirmation()) CancelCloudSettingsClicked(null, new RoutedEventArgs());
            e.Handled = true;
        };
        Closed += (_, _) => _applicationSettingsWindow.Destroy();
    }

    private void ShowSettingsSurface(bool restoreCategory, int? explicitCategory = null)
    {
        if (_applicationSettingsWindow is not { } settings) return;
        ShowGoogleAdvanced(false);
        settings.LoadDraft(_applicationPreferences, _translationStore.DirectoryPath);
        settings.SetMcpStatus(_mcpHostRunning, _mcpHostBusy);
        if (explicitCategory is { } category && category >= 0 && category < settings.Categories.ItemCount)
            settings.Categories.SelectedIndex = category;
        else if (restoreCategory && _workspace.Category >= 0 && _workspace.Category < settings.Categories.ItemCount)
            settings.Categories.SelectedIndex = _workspace.Category;
        settings.SetModels(_cloudModels, _translationPreferences.Model);
        settings.SetBusy(false, IsProcessing);
        RefreshStorage();
        settings.Width = Math.Clamp(ClientSize.Width * 0.76, 800, 920);
        settings.Height = Math.Clamp(ClientSize.Height * 0.78, 480, 640);
        if (!settings.IsVisible) settings.Show(this); else settings.Activate();
        if (!IsProcessing && !GpuAcceleration.Status.Ready) RunSettingsAction(() => PrepareGpuAsync(false));
    }

    private void RunSettingsAction(Func<Task> action, Controls.ToastActivity? activity = null, string? errorTitle = null) =>
        _ = RunSettingsActionAsync(action, activity, errorTitle);

    private async Task RunSettingsActionAsync(Func<Task> action, Controls.ToastActivity? activity, string? errorTitle)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Settings action failed: {ex}");
            if (!_closed && activity is { } toastActivity && errorTitle is not null)
                NotifySettings(toastActivity, Controls.ToastKind.Error, errorTitle,
                    details: ex is IOException or UnauthorizedAccessException ? FileToastDetails(ex) : "กรุณาลองใหม่อีกครั้ง");
        }
    }

    private void ToggleGoogleAdvancedClicked(object? sender, RoutedEventArgs e) => ShowGoogleAdvanced(!GoogleAdvancedPane.IsVisible);

    private void ShowGoogleAdvanced(bool advanced)
    {
        GoogleAdvancedPane.IsVisible = advanced;
        GoogleBasicsPane.IsVisible = !advanced;
        GoogleAdvanced.Content = advanced ? "กลับไปทั่วไป" : "ขั้นสูง…";
    }

    private async Task PrepareGpuAsync(bool install)
    {
        if (IsProcessing || _settingsCancellation is not null) return;
        if (!install)
        {
            if (_gpuChecking) return;
            _gpuChecking = true; _applicationSettingsWindow?.SetGpuChecking(true);
            try { await GpuAcceleration.RefreshAsync(); }
            finally { _gpuChecking = false; if (!_closed) _applicationSettingsWindow?.SetGpuChecking(false); }
            return;
        }
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation;
        SetSettingsBusy(true);
        try
        {
            if (install)
            {
                GpuAcceleration.Stop();
                await GpuAddon.InstallAsync(new Progress<string>(s => { if (!_closed) CloudSettingsStatus.Text = s; }), cancellation.Token);
            }
            await GpuAcceleration.RefreshAsync(cancellation.Token);
            if (!_closed)
            {
                CloudSettingsStatus.Text = "";
                NotifySettings(Controls.ToastActivity.Gpu, GpuAcceleration.Status.Ready ? Controls.ToastKind.Success : Controls.ToastKind.Warning,
                    GpuAcceleration.Status.Ready ? "GPU พร้อมใช้งาน" : "GPU ยังใช้ไม่ได้",
                    GpuAcceleration.Status.Ready ? null : "ใช้ CPU ต่อได้", GpuAcceleration.Status.Ready ? null : GpuAcceleration.Status.Message);
            }
        }
        catch (OperationCanceledException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.Gpu, Controls.ToastKind.Stopped, "หยุดเตรียม GPU แล้ว", "ใช้ CPU ต่อได้"); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.Gpu, Controls.ToastKind.Error, "เตรียม GPU ไม่สำเร็จ", "ใช้ CPU ต่อได้", "ตรวจไดรเวอร์และพื้นที่ว่าง แล้วลองใหม่"); }
        finally { _settingsCancellation = null; if (!_closed) { _applicationSettingsWindow?.RefreshGpu(); RefreshStorage(); SetSettingsBusy(false); } }
    }

    private async Task InstallLocalModelAsync(bool clean)
    {
        if (IsProcessing || _settingsCancellation is not null) return;
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation;
        SetSettingsBusy(true); CloudSettingsStatus.Text = "กำลังดาวน์โหลดและตรวจ SHA-256";
        try
        {
            if (clean)
            {
                await LocalClean.EnsureModelAsync(null, cancellation.Token);
                await TextSegmenter.EnsureModelAsync(null, cancellation.Token);
            }
            else await LocalDetection.EnsureModelAsync(cancellation.Token);
            CloudSettingsStatus.Text = "";
            NotifySettings(Controls.ToastActivity.ModelInstall, Controls.ToastKind.Success, "ติดตั้งโมเดลแล้ว", clean ? "LaMa + ตัวแยกพิกเซลข้อความ" : "ตรวจกรอบ");
        }
        catch (OperationCanceledException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.ModelInstall, Controls.ToastKind.Stopped, "หยุดดาวน์โหลดแล้ว"); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or CleanException or DetectionException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.ModelInstall, Controls.ToastKind.Error, "เตรียมโมเดลไม่สำเร็จ", details: "ตรวจการเชื่อมต่อและพื้นที่ว่าง แล้วลองดาวน์โหลดอีกครั้ง"); }
        finally { _settingsCancellation = null; RefreshStorage(); SetSettingsBusy(false); }
    }

    private async Task InstallAutoOcrAsync()
    {
        if (IsProcessing || _settingsCancellation is not null) return;
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation; SetSettingsBusy(true);
        try
        {
            await AutoOcrModels.EnsureAllAsync(new Progress<string>(s => { if (!_closed) CloudSettingsStatus.Text = s; }), cancellation.Token);
            CloudSettingsStatus.Text = "";
            NotifySettings(Controls.ToastActivity.ReaderInstall, Controls.ToastKind.Success, "ตัวอ่านหลายภาษาพร้อม", "โปรแกรมเลือกภาษาให้อัตโนมัติ");
        }
        catch (OperationCanceledException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.ReaderInstall, Controls.ToastKind.Stopped, "หยุดดาวน์โหลดแล้ว", "ไฟล์ที่ติดตั้งแล้วจะเก็บไว้"); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.ReaderInstall, Controls.ToastKind.Error, "เตรียมตัวอ่านไม่สำเร็จ", details: "ตรวจการเชื่อมต่อและพื้นที่ว่าง แล้วลองดาวน์โหลดอีกครั้ง"); }
        finally { _settingsCancellation = null; if (!_closed) { RefreshStorage(); SetSettingsBusy(false); } }
    }

    private void RefreshStorage() =>
        RunSettingsAction(() => SettingsSurface.RefreshStorageAsync(_translationStore.DirectoryPath));

    private async Task RemoveStorageAsync(StorageItem item)
    {
        if (IsProcessing || _settingsSaving || _settingsCancellation is not null || !SettingsSurface.IsVisible ||
            _gpuChecking && item != StorageItem.Workflows) return;
        _settingsSaving = true;
        SetSettingsBusy(true);
        try
        {
            var storage = new LocalStorage(_translationStore.DirectoryPath);
            await Task.Run(() => storage.RemoveAsync(item));
            if (!_closed)
                CloudSettingsStatus.Text = item == StorageItem.Workflows ? "ตรวจและล้างแคชเก่าที่ลบได้แล้ว" : "ลบไฟล์แล้ว";
        }
        finally
        {
            _settingsSaving = false;
            if (!_closed)
            {
                RefreshStorage();
                SetSettingsBusy(false);
            }
        }
    }

    private void ApplyRecoveryPreferences()
    {
        if (_recoveryTimer is null) return;
        _recoveryTimer.Interval = TimeSpan.FromSeconds(_applicationPreferences.RecoverySeconds);
        if (_applicationPreferences.RecoveryEnabled) _recoveryTimer.Start(); else _recoveryTimer.Stop();
    }
}
