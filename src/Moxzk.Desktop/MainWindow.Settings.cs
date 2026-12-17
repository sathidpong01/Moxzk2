using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        _applicationSettingsWindow.InstallAntigravityMcpRequested += async () => await InstallAntigravityMcpFromUiAsync();
        _applicationSettingsWindow.CopyMcpConfigRequested += async () => await CopyMcpConfigAsync();
        _applicationSettingsWindow.InstallRequested += async clean => await InstallLocalModelAsync(clean);
        _applicationSettingsWindow.InstallAutoOcrRequested += async () => await InstallAutoOcrAsync();
        _applicationSettingsWindow.TestImageRequested += async () => await TestSettingsAsync(image: true);
        _applicationSettingsWindow.InstallGpuRequested += async () => await PrepareGpuAsync(true);
        _applicationSettingsWindow.RecheckGpuRequested += async () => await PrepareGpuAsync(false);
        _applicationSettingsWindow.GpuDriverRequested += async () => await _applicationSettingsWindow.Launcher.LaunchUriAsync(new Uri("https://www.nvidia.com/Download/index.aspx"));
        void GpuChanged() => Dispatcher.UIThread.Post(() => { if (!_closed) _applicationSettingsWindow?.RefreshGpu(); });
        GpuAcceleration.Changed += GpuChanged;
        Closed += (_, _) => GpuAcceleration.Changed -= GpuChanged;
        Opened += async (_, _) => { if (_applicationPreferences.GpuEnabled) await PrepareGpuAsync(false); };
        _applicationSettingsWindow.OpenStorageRequested += async () =>
        {
            Directory.CreateDirectory(_translationStore.DirectoryPath);
            await _applicationSettingsWindow.Launcher.LaunchUriAsync(new Uri(_translationStore.DirectoryPath + Path.DirectorySeparatorChar));
        };
        _applicationSettingsWindow.KeyDown += (_, e) =>
        { if (e.Key == Key.Escape) { CancelCloudSettingsClicked(null, new RoutedEventArgs()); e.Handled = true; } };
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
        settings.Width = Math.Clamp(ClientSize.Width * 0.76, 800, 920);
        settings.Height = Math.Clamp(ClientSize.Height * 0.78, 480, 640);
        if (!settings.IsVisible) settings.Show(this); else settings.Activate();
        if (!IsProcessing && !GpuAcceleration.Status.Ready) _ = PrepareGpuAsync(false);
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
        finally { _settingsCancellation = null; if (!_closed) { _applicationSettingsWindow?.RefreshGpu(); SetSettingsBusy(false); } }
    }

    private async Task InstallLocalModelAsync(bool clean)
    {
        if (IsProcessing || _settingsCancellation is not null) return;
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation;
        SetSettingsBusy(true); CloudSettingsStatus.Text = "กำลังดาวน์โหลดและตรวจ SHA-256";
        try
        {
            if (clean) await LocalClean.EnsureModelAsync(null, cancellation.Token);
            else await LocalDetection.EnsureModelAsync(cancellation.Token);
            CloudSettingsStatus.Text = "";
            NotifySettings(Controls.ToastActivity.ModelInstall, Controls.ToastKind.Success, "ติดตั้งโมเดลแล้ว", clean ? "LaMa" : "ตรวจกรอบ");
        }
        catch (OperationCanceledException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.ModelInstall, Controls.ToastKind.Stopped, "หยุดดาวน์โหลดแล้ว"); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or CleanException or DetectionException)
        { CloudSettingsStatus.Text = ""; NotifySettings(Controls.ToastActivity.ModelInstall, Controls.ToastKind.Error, "เตรียมโมเดลไม่สำเร็จ", details: "ตรวจการเชื่อมต่อและพื้นที่ว่าง แล้วลองดาวน์โหลดอีกครั้ง"); }
        finally { _settingsCancellation = null; _applicationSettingsWindow?.RefreshModels(); SetSettingsBusy(false); }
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
        finally { _settingsCancellation = null; if (!_closed) { _applicationSettingsWindow?.RefreshModels(); SetSettingsBusy(false); } }
    }

    private void ApplyRecoveryPreferences()
    {
        if (_recoveryTimer is null) return;
        _recoveryTimer.Interval = TimeSpan.FromSeconds(_applicationPreferences.RecoverySeconds);
        if (_applicationPreferences.RecoveryEnabled) _recoveryTimer.Start(); else _recoveryTimer.Stop();
    }
}
