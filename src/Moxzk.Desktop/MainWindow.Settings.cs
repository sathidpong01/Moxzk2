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

    private void InitializeSettingsSurface()
    {
        // Reuse the existing Google controls and handlers. Their original name scope
        // remains accessible to commands/tests; there is only one live form.
        GoogleSettingsHost.Content = null;
        GoogleSettingsContent.Children.Remove(GoogleSettingsActions);
        GoogleSettingsContent.Children.Remove(CloudSettingsStatus);
        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(CloudSettingsStatus); footer.Children.Add(GoogleSettingsActions);
        TranslationPrompt.Child = null;
        _applicationSettingsWindow = new SettingsWindow(GoogleSettingsContent, footer);
        _applicationSettingsWindow.CancelRequested += () => CancelCloudSettingsClicked(null, new RoutedEventArgs());
        _applicationSettingsWindow.InstallRequested += async clean => await InstallLocalModelAsync(clean);
        _applicationSettingsWindow.InstallAutoOcrRequested += async () => await InstallAutoOcrAsync();
        _applicationSettingsWindow.TestRequested += async image => await TestSettingsAsync(image);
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

    private void ShowSettingsSurface()
    {
        if (_applicationSettingsWindow is not { } settings) return;
        settings.LoadDraft(_applicationPreferences, _translationStore.DirectoryPath);
        settings.SetModels(_cloudModels, _translationPreferences.Model);
        settings.SetBusy(false, IsProcessing);
        settings.Width = Math.Min(960, Math.Max(800, Width - 40));
        settings.Height = Math.Min(700, Math.Max(520, Height - 40));
        if (!settings.IsVisible) settings.Show(this); else settings.Activate();
        if (!IsProcessing && !GpuAcceleration.Status.Ready) _ = PrepareGpuAsync(false);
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
            if (!_closed) CloudSettingsStatus.Text = GpuAcceleration.Status.Message;
        }
        catch (OperationCanceledException) { if (!_closed) CloudSettingsStatus.Text = "หยุดเตรียม GPU แล้ว · CPU ยังใช้ได้ / Cancelled; CPU remains available."; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        { if (!_closed) CloudSettingsStatus.Text = "เตรียม GPU ไม่สำเร็จ · ใช้ CPU ต่อได้ / GPU setup failed; CPU remains available."; }
        finally { _settingsCancellation = null; if (!_closed) { _applicationSettingsWindow?.RefreshGpu(); SetSettingsBusy(false); } }
    }

    private async Task InstallLocalModelAsync(bool clean)
    {
        if (IsProcessing || _settingsCancellation is not null) return;
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation;
        SetSettingsBusy(true); CloudSettingsStatus.Text = "กำลังดาวน์โหลดและตรวจ SHA-256 / Downloading and verifying…";
        try
        {
            if (clean) await LocalClean.EnsureModelAsync(null, cancellation.Token);
            else await LocalDetection.EnsureModelAsync(cancellation.Token);
            CloudSettingsStatus.Text = "โมเดลพร้อมใช้งาน / Model ready";
        }
        catch (OperationCanceledException) { CloudSettingsStatus.Text = "หยุดดาวน์โหลดแล้ว / Cancelled"; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or CleanException or DetectionException)
        { CloudSettingsStatus.Text = "เตรียมโมเดลไม่สำเร็จ · ลองใหม่ได้ / Model setup failed"; }
        finally { _settingsCancellation = null; _applicationSettingsWindow?.RefreshModels(); SetSettingsBusy(false); }
    }

    private async Task InstallAutoOcrAsync()
    {
        if (IsProcessing || _settingsCancellation is not null) return;
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation; SetSettingsBusy(true);
        try
        {
            await AutoOcrModels.EnsureAllAsync(new Progress<string>(s => { if (!_closed) CloudSettingsStatus.Text = s; }), cancellation.Token);
            if (!_closed) CloudSettingsStatus.Text = "ตัวอ่านหลายภาษาพร้อม · โปรแกรมเลือกภาษาเอง / Auto OCR is ready.";
        }
        catch (OperationCanceledException) { if (!_closed) CloudSettingsStatus.Text = "หยุดดาวน์โหลดแล้ว · ครั้งหน้าทำต่อได้ / Download cancelled; installed files are kept."; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException)
        { if (!_closed) CloudSettingsStatus.Text = "เตรียมตัวอ่านไม่สำเร็จ · ตรวจอินเทอร์เน็ตแล้วลองใหม่ / Could not prepare auto OCR; retry the download."; }
        finally { _settingsCancellation = null; if (!_closed) { _applicationSettingsWindow?.RefreshModels(); SetSettingsBusy(false); } }
    }

    private void ApplyRecoveryPreferences()
    {
        if (_recoveryTimer is null) return;
        _recoveryTimer.Interval = TimeSpan.FromSeconds(_applicationPreferences.RecoverySeconds);
        if (_applicationPreferences.RecoveryEnabled) _recoveryTimer.Start(); else _recoveryTimer.Stop();
    }
}
