using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool _mcpHostRunning;
    private bool _mcpHostBusy;
    private bool _syncingDualToggles;
    private readonly Dictionary<Guid, Process> _assistantSessions = new();
    private bool _launchingAssistant;
    private Control? _assistantInstallPreviousFocus;

    internal Func<Task<(bool Success, string Message)>>? InstallAntigravityMcpOverride { get; set; }
    internal Func<string>? BuildAntigravityPromptOverride { get; set; }
    internal Func<string>? GetMcpConfigJsonOverride { get; set; }
    internal Func<string?>? LocateAssistantCliOverride { get; set; }
    internal Func<CancellationToken, Task<(bool Success, string Message, string? Warning)>>? PrepareAssistantEnvOverride { get; set; }
    internal Func<AssistantLaunchOptions, Process?>? LaunchAssistantOverride { get; set; }

    internal bool IsMcpEnabled => _applicationPreferences.McpEnabled;
    internal bool IsGoogleApiEnabled => _applicationPreferences.GoogleApiEnabled;
    internal bool McpHostRunning => _mcpHostRunning;
    internal bool McpHostBusy => _mcpHostBusy;
    internal bool IsAssistantInstallPromptVisible => AssistantInstallPrompt.IsVisible;
    internal bool HasActiveAssistantSession => IsAssistantSessionAlive(Document.DocumentId);

    partial void OnInitializeMcpHost(bool enabled);
    partial void OnSetMcpHostEnabled(bool enabled);
    partial void OnShutdownMcpHost();

    internal void NotifyMcpHostStateChanged(bool running, bool busy)
    {
        if (_closed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => NotifyMcpHostStateChanged(running, busy));
            return;
        }
        _mcpHostRunning = running;
        _mcpHostBusy = busy;
        _mcpBusy = busy;
        RefreshDualSystemControls();
        RefreshGuidedWorkflow();
    }

    internal bool HasGoogleTranslationReady()
    {
        if (!IsGoogleApiEnabled || _translationSettingsError is not null || _applicationPreferences.Google.Model.Length == 0)
            return false;
        try { return !string.IsNullOrWhiteSpace(ReadActiveGoogleKey()); }
        catch (Exception ex) when (IsSettingsError(ex)) { return false; }
    }

    private bool UsesMcpTranslationPath => IsMcpEnabled && !HasGoogleTranslationReady();
    private bool IsLocalOnlyMode => !IsMcpEnabled && !IsGoogleApiEnabled;

    private void RefreshDualSystemControls()
    {
        _syncingDualToggles = true;
        try
        {
            McpToggleButton.IsChecked = IsMcpEnabled;
            GoogleApiToggleButton.IsChecked = IsGoogleApiEnabled;
        }
        finally { _syncingDualToggles = false; }

        var mcpBrushKey = !IsMcpEnabled ? "SemiColorText2"
            : _mcpHostBusy ? "SemiColorPrimary"
            : "SemiColorSuccess";
        McpStatusDot.Fill = FindBrush(mcpBrushKey);
        McpStatusDot.Opacity = IsMcpEnabled ? 1.0 : 0.45;
        var mcpStateText = !IsMcpEnabled ? "ปิดอยู่" : _mcpHostBusy ? "กำลังทำงาน" : "เปิดอยู่ (ช่องทางหลัก)";
        ToolTip.SetTip(McpToggleButton, $"ผู้ช่วยแปล (MCP/Antigravity) · {mcpStateText} · คลิกเพื่อสลับเปิด/ปิด");
        AutomationProperties.SetName(McpToggleButton, $"ผู้ช่วยแปล · {mcpStateText}");

        var googleReady = HasGoogleTranslationReady();
        var googleBrushKey = !IsGoogleApiEnabled ? "SemiColorText2"
            : googleReady ? "SemiColorSuccess"
            : "SemiColorWarning";
        GoogleApiStatusDot.Fill = FindBrush(googleBrushKey);
        GoogleApiStatusDot.Opacity = IsGoogleApiEnabled ? 1.0 : 0.45;
        var googleStateText = !IsGoogleApiEnabled ? "ปิดอยู่ (เก็บคีย์เดิมไว้)"
            : googleReady ? "เปิดอยู่ (พร้อมใช้งาน)"
            : "เปิดอยู่ (ยังไม่ได้ตั้งค่าคีย์หรือโมเดล)";
        ToolTip.SetTip(GoogleApiToggleButton, $"คีย์ API (Google Gemini API) · {googleStateText} · คลิกเพื่อสลับเปิด/ปิด");
        AutomationProperties.SetName(GoogleApiToggleButton, $"คีย์ API · Google Gemini API · {googleStateText}");

        GoogleProfileButton.Opacity = IsGoogleApiEnabled ? 1.0 : 0.55;
        _applicationSettingsWindow?.SetMcpStatus(_mcpHostRunning, _mcpHostBusy);
    }

    private IBrush? FindBrush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) ? value as IBrush : null;

    private async void ToggleMcpClicked(object? sender, RoutedEventArgs e)
    {
        if (_syncingDualToggles || _settingsSaving || _closed) return;
        var enabled = McpToggleButton.IsChecked == true;
        await SaveDualToggleAsync(mcpEnabled: enabled, googleApiEnabled: IsGoogleApiEnabled);
    }

    private async void ToggleGoogleApiClicked(object? sender, RoutedEventArgs e)
    {
        if (_syncingDualToggles || _settingsSaving || _closed) return;
        var enabled = GoogleApiToggleButton.IsChecked == true;
        if (!enabled) CancelRunningGoogleOperations();
        await SaveDualToggleAsync(mcpEnabled: IsMcpEnabled, googleApiEnabled: enabled);
    }

    private void CancelRunningGoogleOperations()
    {
        _translationCancellation?.Cancel();
        _batchCancellation?.Cancel();
        if (_ocrCancellation is not null && GuidedRecipe.Reader == ReadingEngine.Google)
            _ocrCancellation.Cancel();
        if (_automationCancellation is not null && _automationActive is { } active &&
            (active.Step == WorkflowStep.Translate ||
             active.Step == WorkflowStep.Read && _automationRun?.Recipe.Reader == ReadingEngine.Google))
            _automationCancellation.Cancel();
    }

    private async Task SaveDualToggleAsync(bool mcpEnabled, bool googleApiEnabled)
    {
        var previousMcp = _applicationPreferences.McpEnabled;
        var previousGoogle = _applicationPreferences.GoogleApiEnabled;
        if (mcpEnabled == previousMcp && googleApiEnabled == previousGoogle) return;

        var next = _applicationPreferences with { McpEnabled = mcpEnabled, GoogleApiEnabled = googleApiEnabled };
        _settingsSaving = true;
        RefreshTranslationState();
        try
        {
            await _translationStore.SaveApplicationAsync(next, null);
            SetApplicationPreferences(next);
            if (mcpEnabled != previousMcp) OnSetMcpHostEnabled(mcpEnabled);
            RefreshDualSystemControls();
            if (mcpEnabled != previousMcp)
                Notify(ToastActivity.Settings, ToastKind.Information,
                    mcpEnabled ? "เปิดผู้ช่วยแปลแล้ว" : "ปิดผู้ช่วยแปลแล้ว",
                    mcpEnabled ? "พร้อมเปิดหน้าต่างผู้ช่วยแปลและส่งคำแปลลงหน้า" : null);
            else
                Notify(ToastActivity.Settings, ToastKind.Information,
                    googleApiEnabled ? "เปิดคีย์ API แล้ว" : "ปิดคีย์ API แล้ว",
                    googleApiEnabled ? null : "คีย์ API ที่บันทึกไว้ยังคงอยู่");
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            RefreshDualSystemControls();
            Notify(ToastActivity.Settings, ToastKind.Error, "บันทึกสถานะระบบไม่สำเร็จ", details: SafeSettingsMessage(ex));
        }
        finally
        {
            _settingsSaving = false;
            if (!_closed) { RefreshDualSystemControls(); RefreshTranslationState(); }
        }
    }

    internal int CountMcpTranslationPendingPages(IReadOnlyList<Guid> pageIds)
    {
        var count = 0;
        foreach (var id in pageIds)
        {
            var page = Document.Pages.FirstOrDefault(p => p.Id == id);
            if (page is null) continue;
            var target = PageTranslation.Capture(Document.DocumentId, Document.Pages, id, replaceExisting: false);
            if (target.Frames.Any(f => f.Translate) || page.Regions.Any(r =>
                r.Kind != TextRegionKind.BackgroundText && string.IsNullOrWhiteSpace(r.Source))) count++;
        }
        return count;
    }

    internal string BuildFallbackAntigravityPrompt()
    {
        if (BuildAntigravityPromptOverride is { } custom) return custom();
        var scoped = GuidedPages;
        var scopeLabel = GuidedScope.SelectedIndex switch
        {
            1 when Document.SelectedPage is { } selected =>
                $"หน้านี้ (หน้า {Document.Pages.IndexOf(selected) + 1}: {selected.Name})",
            2 => $"หน้าที่เลือก ({scoped.Length} หน้า)",
            _ => $"ทั้งเรื่อง ({Document.Pages.Length} หน้า)"
        };
        return BuildAntigravityPrompt(scopeLabel, scoped);
    }

    private async void CopyAntigravityPromptClicked(object? sender, RoutedEventArgs e)
    {
        GuidedAssistantMenuButton.Flyout?.Hide();
        var prompt = BuildFallbackAntigravityPrompt();
        if (Clipboard is { } clipboard)
            await clipboard.SetTextAsync(prompt);
        Notify(ToastActivity.Translate, ToastKind.Success, "คัดลอกคำสั่งแปลแล้ว",
            "นำไปวางในแชตผู้ช่วยแปลได้เลย");
    }

    private bool IsAssistantSessionAlive(Guid documentId)
    {
        if (!_assistantSessions.TryGetValue(documentId, out var process))
            return false;
        try
        {
            if (!process.HasExited)
                return true;
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }

        _assistantSessions.Remove(documentId);
        try { process.Dispose(); } catch { }
        return false;
    }

    private void DisposeAssistantSessionHandles()
    {
        foreach (var process in _assistantSessions.Values)
        {
            try { process.Dispose(); } catch { }
        }
        _assistantSessions.Clear();
    }

    private async Task LaunchAssistantClickedAsync()
    {
        if (_closed || _launchingAssistant || Document.Pages.IsEmpty) return;

        if (IsAssistantSessionAlive(Document.DocumentId) || _mcpBusy)
        {
            Notify(ToastActivity.Translate, ToastKind.Warning,
                "หน้าต่างผู้ช่วยของโปรเจกต์นี้เปิดอยู่แล้ว",
                "สลับไปดูหน้าต่างผู้ช่วยที่เปิดค้างไว้ หรือปิดหน้าต่างเดิมก่อนเปิดใหม่");
            return;
        }

        _launchingAssistant = true;
        try
        {
            if (!IsMcpHostRunning)
                SetMcpHostEnabled(true);

            var cliPath = LocateAssistantCliOverride is not null
                ? LocateAssistantCliOverride()
                : AssistantCliSetup.LocateCliExecutable();

            if (string.IsNullOrWhiteSpace(cliPath))
            {
                ShowAssistantInstallPrompt();
                return;
            }

            var (prepOk, prepMessage, prepWarning) = await PrepareAssistantEnvironmentAsync();
            if (!prepOk)
            {
                Notify(ToastActivity.Translate, ToastKind.Error, "เตรียมผู้ช่วยแปลไม่สำเร็จ", details: prepMessage);
                return;
            }

            var options = new AssistantLaunchOptions(
                PromptText: BuildFallbackAntigravityPrompt(),
                CliExecutablePath: cliPath,
                WorkingDirectory: AssistantCliSetup.WorkspaceDirectory,
                ModelId: _applicationPreferences.ResolveAssistantModelId(),
                Effort: _applicationPreferences.AssistantEffort,
                InstallFirst: false,
                ProjectTitle: McpProjectName);

            LaunchAssistantCore(options, prepWarning);
        }
        finally
        {
            _launchingAssistant = false;
        }
    }

    private async Task<(bool Success, string Message, string? Warning)> PrepareAssistantEnvironmentAsync()
    {
        try
        {
            return PrepareAssistantEnvOverride is not null
                ? await PrepareAssistantEnvOverride(CancellationToken.None)
                : await AssistantCliSetup.PrepareEnvironmentAsync();
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            return (false, FileToastDetails(ex), null);
        }
    }

    private void LaunchAssistantCore(AssistantLaunchOptions options, string? prepWarning)
    {
        Process? process;
        try
        {
            process = LaunchAssistantOverride is not null
                ? LaunchAssistantOverride(options)
                : AssistantCliLauncher.Launch(options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            Notify(ToastActivity.Translate, ToastKind.Error, "เปิดหน้าต่างผู้ช่วยแปลไม่สำเร็จ", details: ex.Message);
            return;
        }

        if (process is null)
        {
            Notify(ToastActivity.Translate, ToastKind.Error, "เปิดหน้าต่างผู้ช่วยแปลไม่สำเร็จ",
                "ลองคัดลอกคำสั่งแปลจากเมนูย่อยแล้วเปิดในโปรแกรมผู้ช่วยเอง");
            return;
        }

        if (_assistantSessions.TryGetValue(Document.DocumentId, out var previous) && !ReferenceEquals(previous, process))
        {
            try { previous.Dispose(); } catch { }
        }
        _assistantSessions[Document.DocumentId] = process;

        if (!string.IsNullOrWhiteSpace(prepWarning))
        {
            Notify(ToastActivity.Translate, ToastKind.Warning,
                options.InstallFirst ? "เปิดหน้าต่างติดตั้งและเริ่มผู้ช่วยแปลแล้ว" : "เปิดหน้าต่างผู้ช่วยแปลแล้ว",
                prepWarning);
        }
        else
        {
            Notify(ToastActivity.Translate, ToastKind.Information,
                options.InstallFirst ? "เปิดหน้าต่างติดตั้งและเริ่มผู้ช่วยแปลแล้ว" : "เปิดหน้าต่างผู้ช่วยแปลแล้ว",
                options.InstallFirst
                    ? "ทำตามขั้นตอนในหน้าต่างที่เปิดขึ้น จากนั้นลงชื่อเข้าใช้และกด Enter เพื่อเริ่มแปล"
                    : "คำแปลจะส่งลงบนหน้าโดยอัตโนมัติเมื่อผู้ช่วยทำงานเสร็จ");
        }
    }

    private void ShowAssistantInstallPrompt()
    {
        if (AssistantInstallPrompt.IsVisible) return;
        CommitPendingEdits();
        _assistantInstallPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        AssistantInstallPrompt.IsVisible = true;
        WorkspaceSurface.IsEnabled = false;
        RefreshGuidedWorkflow();
        AssistantInstallConfirmButton.Focus();
    }

    internal void DismissAssistantInstallPrompt()
    {
        if (!AssistantInstallPrompt.IsVisible) return;
        AssistantInstallPrompt.IsVisible = false;
        WorkspaceSurface.IsEnabled = true;
        if (_assistantInstallPreviousFocus?.Focus() != true) Canvas.Focus();
        _assistantInstallPreviousFocus = null;
        RefreshGuidedWorkflow();
    }

    private void HandleAssistantInstallKeyDown(object? sender, KeyEventArgs e)
    {
        if (!AssistantInstallPrompt.IsVisible) return;
        if (e.Key == Key.Escape)
        {
            DismissAssistantInstallPrompt();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None || e.Key is Key.F1 or Key.F3 or Key.F6 or Key.F11)
            e.Handled = true;
    }

    private void AssistantInstallCancelClicked(object? sender, RoutedEventArgs e) =>
        DismissAssistantInstallPrompt();

    private async void AssistantInstallCopyCommandClicked(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is { } clipboard)
            await clipboard.SetTextAsync(AssistantCliSetup.InstallCommand);
        Notify(ToastActivity.Translate, ToastKind.Success, "คัดลอกคำสั่งติดตั้งแล้ว",
            "เปิด PowerShell แล้ววางคำสั่งเพื่อติดตั้งโปรแกรมผู้ช่วยแปล");
    }

    private async void AssistantInstallConfirmClicked(object? sender, RoutedEventArgs e)
    {
        DismissAssistantInstallPrompt();
        if (_closed || _launchingAssistant || Document.Pages.IsEmpty) return;

        if (IsAssistantSessionAlive(Document.DocumentId) || _mcpBusy)
        {
            Notify(ToastActivity.Translate, ToastKind.Warning,
                "หน้าต่างผู้ช่วยของโปรเจกต์นี้เปิดอยู่แล้ว",
                "สลับไปดูหน้าต่างผู้ช่วยที่เปิดค้างไว้ หรือปิดหน้าต่างเดิมก่อนเปิดใหม่");
            return;
        }

        _launchingAssistant = true;
        try
        {
            if (!IsMcpHostRunning)
                SetMcpHostEnabled(true);

            var (prepOk, prepMessage, prepWarning) = await PrepareAssistantEnvironmentAsync();
            if (!prepOk)
            {
                Notify(ToastActivity.Translate, ToastKind.Error, "เตรียมผู้ช่วยแปลไม่สำเร็จ", details: prepMessage);
                return;
            }

            var options = new AssistantLaunchOptions(
                PromptText: BuildFallbackAntigravityPrompt(),
                CliExecutablePath: null,
                WorkingDirectory: AssistantCliSetup.WorkspaceDirectory,
                ModelId: _applicationPreferences.ResolveAssistantModelId(),
                Effort: _applicationPreferences.AssistantEffort,
                InstallFirst: true,
                ProjectTitle: McpProjectName);

            LaunchAssistantCore(options, prepWarning);
        }
        finally
        {
            _launchingAssistant = false;
        }
    }

    internal static string ResolveMcpExecutablePath()
    {
        var appDirExe = Path.Combine(AppContext.BaseDirectory, "Moxzk.Mcp.exe");
        if (File.Exists(appDirExe)) return appDirExe;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Moxzk", "Avalonia", "mcp", "Moxzk.Mcp.exe");
    }

    internal static string BuildMcpConfigJson(string? executablePath = null)
    {
        var exe = executablePath ?? ResolveMcpExecutablePath();
        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["moxzk"] = new JsonObject
                {
                    ["command"] = exe,
                    ["args"] = new JsonArray()
                }
            }
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private async Task InstallAntigravityMcpFromUiAsync()
    {
        if (_settingsCancellation is not null || _settingsSaving) return;
        try
        {
            if (InstallAntigravityMcpOverride is { } custom)
            {
                var (ok, message) = await custom();
                NotifySettings(ToastActivity.Settings, ok ? ToastKind.Success : ToastKind.Error,
                    ok ? "ติดตั้งตัวเชื่อมผู้ช่วยแปลแล้ว" : "ติดตั้งตัวเชื่อมผู้ช่วยแปลไม่สำเร็จ", details: message);
                return;
            }

            var (prepOk, prepMessage, prepWarning) = await PrepareAssistantEnvironmentAsync();
            var details = string.IsNullOrWhiteSpace(prepWarning) ? prepMessage : $"{prepMessage}\n{prepWarning}";
            NotifySettings(ToastActivity.Settings,
                !prepOk ? ToastKind.Error : string.IsNullOrWhiteSpace(prepWarning) ? ToastKind.Success : ToastKind.Warning,
                prepOk ? "ติดตั้งตัวเชื่อมผู้ช่วยแปลแล้ว" : "ติดตั้งตัวเชื่อมผู้ช่วยแปลไม่สำเร็จ",
                string.IsNullOrWhiteSpace(prepWarning) ? null : prepWarning,
                details: details);
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            NotifySettings(ToastActivity.Settings, ToastKind.Error, "ติดตั้งตัวเชื่อมผู้ช่วยแปลไม่สำเร็จ", details: FileToastDetails(ex));
        }
    }

    private async Task CopyMcpConfigAsync()
    {
        var json = GetMcpConfigJsonOverride?.Invoke() ?? GetAntigravityMcpConfigJson();
        if (_applicationSettingsWindow?.Clipboard is { } settingsClipboard)
            await settingsClipboard.SetTextAsync(json);
        else if (Clipboard is { } clipboard)
            await clipboard.SetTextAsync(json);
        NotifySettings(ToastActivity.Settings, ToastKind.Success, "คัดลอกค่าตั้งต้นขั้นสูงแล้ว",
            "วางใน ~/.gemini/config/mcp_config.json เมื่อต้องตั้งค่าเอง");
    }
}
