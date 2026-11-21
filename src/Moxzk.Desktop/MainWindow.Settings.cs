using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private AppPreferences _applicationPreferences = new();
    private SettingsWindow? _applicationSettingsWindow;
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
        _applicationSettingsWindow.TestRequested += async image => await TestSettingsAsync(image);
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

    private void ApplyRecoveryPreferences()
    {
        if (_recoveryTimer is null) return;
        _recoveryTimer.Interval = TimeSpan.FromSeconds(_applicationPreferences.RecoverySeconds);
        if (_applicationPreferences.RecoveryEnabled) _recoveryTimer.Start(); else _recoveryTimer.Stop();
    }
}
