using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool _mcpHostRunning;
    private bool _mcpHostBusy;
    private bool _syncingDualToggles;

    internal Func<Task<(bool Success, string Message)>>? InstallAntigravityMcpOverride { get; set; }
    internal Func<string>? BuildAntigravityPromptOverride { get; set; }
    internal Func<string>? GetMcpConfigJsonOverride { get; set; }

    internal bool IsMcpEnabled => _applicationPreferences.McpEnabled;
    internal bool IsGoogleApiEnabled => _applicationPreferences.GoogleApiEnabled;
    internal bool McpHostRunning => _mcpHostRunning;
    internal bool McpHostBusy => _mcpHostBusy;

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
        ToolTip.SetTip(McpToggleButton, $"MCP · {mcpStateText} · คลิกเพื่อสลับเปิด/ปิด");
        AutomationProperties.SetName(McpToggleButton, $"ระบบ MCP · {mcpStateText}");

        var googleReady = HasGoogleTranslationReady();
        var googleBrushKey = !IsGoogleApiEnabled ? "SemiColorText2"
            : googleReady ? "SemiColorSuccess"
            : "SemiColorWarning";
        GoogleApiStatusDot.Fill = FindBrush(googleBrushKey);
        GoogleApiStatusDot.Opacity = IsGoogleApiEnabled ? 1.0 : 0.45;
        var googleStateText = !IsGoogleApiEnabled ? "ปิดอยู่ (เก็บคีย์เดิมไว้)"
            : googleReady ? "เปิดอยู่ (พร้อมใช้งาน)"
            : "เปิดอยู่ (ยังไม่ได้ตั้งค่าคีย์หรือโมเดล)";
        ToolTip.SetTip(GoogleApiToggleButton, $"Google Gemini API · {googleStateText} · คลิกเพื่อสลับเปิด/ปิด");
        AutomationProperties.SetName(GoogleApiToggleButton, $"ระบบ Google Gemini API · {googleStateText}");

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
                    mcpEnabled ? "เปิดระบบ MCP แล้ว" : "ปิดระบบ MCP แล้ว",
                    mcpEnabled ? "Antigravity เชื่อมต่อและส่งคำแปลลง Canvas ได้" : null);
            else
                Notify(ToastActivity.Settings, ToastKind.Information,
                    googleApiEnabled ? "เปิด Google Gemini API แล้ว" : "ปิด Google Gemini API แล้ว",
                    googleApiEnabled ? null : "API key ที่บันทึกไว้ยังคงอยู่");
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
        var prompt = BuildFallbackAntigravityPrompt();
        if (Clipboard is { } clipboard)
            await clipboard.SetTextAsync(prompt);
        Notify(ToastActivity.Translate, ToastKind.Success, "คัดลอกคำสั่งให้ Antigravity แล้ว",
            "วางในแชต Antigravity เพื่อเริ่มแปลผ่าน MCP");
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
            var (ok, message) = InstallAntigravityMcpOverride is { } custom
                ? await custom()
                : await InstallAntigravityMcpAsync();
            NotifySettings(ToastActivity.Settings, ok ? ToastKind.Success : ToastKind.Error,
                ok ? "ติดตั้ง MCP เข้า Antigravity แล้ว" : "ติดตั้ง MCP ไม่สำเร็จ", details: message);
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            NotifySettings(ToastActivity.Settings, ToastKind.Error, "ติดตั้ง MCP ไม่สำเร็จ", details: FileToastDetails(ex));
        }
    }

    private async Task CopyMcpConfigAsync()
    {
        var json = GetMcpConfigJsonOverride?.Invoke() ?? GetAntigravityMcpConfigJson();
        if (_applicationSettingsWindow?.Clipboard is { } settingsClipboard)
            await settingsClipboard.SetTextAsync(json);
        else if (Clipboard is { } clipboard)
            await clipboard.SetTextAsync(json);
        NotifySettings(ToastActivity.Settings, ToastKind.Success, "คัดลอกค่าตั้งต้น JSON แล้ว",
            "วางใน ~/.gemini/config/mcp_config.json");
    }
}
