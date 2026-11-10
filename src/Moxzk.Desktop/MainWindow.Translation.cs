using System.ComponentModel;
using System.Text.Json;
using Avalonia.Controls;
using Moxzk.Desktop.Editing;
using Avalonia.Interactivity;
using Avalonia.Input;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private static readonly HttpClient CloudHttp = OllamaCloudClient.CreateHttpClient();
    private readonly TranslationSettingsStore _translationStore;
    private readonly OllamaCloudClient _cloud;
    private TranslationPreferences _translationPreferences = new();
    private string? _translationSettingsError;
    private string[] _cloudModels = [];
    private CancellationTokenSource? _translationCancellation, _settingsCancellation;
    private bool _settingsSaving;
    private Control? _settingsPreviousFocus;
    private sealed record LanguageChoice(string Code, string Label)
    { public override string ToString() => Label; }
    private static readonly LanguageChoice[] LanguageChoices = [new("th", "ไทย"), new("en", "English"),
        new("ja", "日本語"), new("zh", "中文"), new("ko", "한국어")];

    private void InitializeTranslation()
    {
        try { _translationPreferences = _translationStore.Load(); }
        catch (Exception ex) when (IsSettingsError(ex)) { _translationSettingsError = "อ่านการตั้งค่าเดิมไม่ได้ · ตั้งค่าและบันทึกใหม่ได้"; }
        CloudLanguageInput.ItemsSource = LanguageChoices;
        RefreshTranslationPreferences();
        ModelPicker.SelectionChanged += CloudModelChanged;
    }

    private void RefreshTranslationPreferences()
    {
        ModelPicker.ItemsSource = _cloudModels.Concat(string.IsNullOrEmpty(_translationPreferences.Model) ? [] : new[] { _translationPreferences.Model }).Distinct(StringComparer.Ordinal).ToArray();
        ModelPicker.SelectedItem = _translationPreferences.Model;
        OutputLanguage.ItemsSource = new[] { LanguageChoices.First(l => l.Code == _translationPreferences.Language) };
        OutputLanguage.SelectedIndex = 0;
    }

    private void RefreshTranslationState()
    {
        var busy = IsProcessing;
        TranslateButton.IsEnabled = !busy && _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null && !_settingsSaving && !_fileOperation && !_importing && !ClosePrompt.IsVisible && Document.CaptureTranslationTarget() is not null;
        CancelProcessingButton.IsEnabled = busy;
        TranslationSettingsButton.IsEnabled = !busy && _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null && !_settingsSaving && !_fileOperation && !_importing && !ClosePrompt.IsVisible;
        ModelPicker.IsEnabled = TranslationSettingsButton.IsEnabled && ModelPicker.ItemCount > 0;
        RefreshOcrState();
        RefreshCleanState();
        RefreshPageCommands();
        RefreshBatchState();
        RefreshDetectionState();
    }

    private async void CloudModelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_settingsSaving || ModelPicker.SelectedItem is not string model || model == _translationPreferences.Model) return;
        _settingsSaving = true;
        RefreshTranslationState();
        try
        {
            var next = _translationPreferences with { Model = model };
            await _translationStore.SaveAsync(next, null);
            _translationPreferences = next;
        }
        catch (Exception ex) when (IsSettingsError(ex)) { ShowTranslationError(SafeSettingsMessage(ex)); }
        finally { RefreshTranslationPreferences(); _settingsSaving = false; RefreshTranslationState(); }
    }

    private void TranslationSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (IsProcessing || _detectionTarget is not null || _cleanTarget is not null || _reviewOcrTarget is not null || _settingsSaving || _fileOperation || _importing || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || OcrPrompt.IsVisible) return;
        CommitPendingEdits();
        _settingsPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        CloudKeyInput.Text = "";
        CloudModelInput.ItemsSource = _cloudModels.Contains(_translationPreferences.Model, StringComparer.Ordinal)
            ? _cloudModels : _cloudModels.Concat(string.IsNullOrEmpty(_translationPreferences.Model) ? [] : new[] { _translationPreferences.Model }).ToArray();
        CloudModelInput.SelectedItem = _translationPreferences.Model;
        CloudLanguageInput.SelectedItem = LanguageChoices.First(l => l.Code == _translationPreferences.Language);
        CloudSettingsStatus.Text = _translationSettingsError ?? "โหลดรายชื่อโมเดลแล้วเลือกโมเดลที่ต้องการ · ใช้โควตาตามบัญชี Ollama ของคุณ";
        try { UpdateKeyState(); }
        catch (Exception ex) when (IsSettingsError(ex)) { CloudSettingsStatus.Text = "อ่าน API key ไม่สำเร็จ · ตรวจ Windows Credential Manager"; }
        TranslationPrompt.IsVisible = true;
        WorkspaceSurface.IsEnabled = false;
        CloudKeyInput.Focus();
    }

    private void UpdateKeyState()
    {
        var saved = !string.IsNullOrEmpty(_translationStore.ReadKey());
        DeleteCloudKeyButton.IsEnabled = saved;
        CloudKeyState.Text = saved ? "มี API key บันทึกไว้ · เว้นช่องว่างเพื่อใช้ key เดิม" : "API key จะเก็บใน Windows Credential Manager ของผู้ใช้คนนี้";
    }

    private async void LoadCloudModelsClicked(object? sender, RoutedEventArgs e)
    {
        if (_settingsCancellation is not null || _settingsSaving) return;
        using var cancellation = new CancellationTokenSource();
        _settingsCancellation = cancellation;
        SetSettingsBusy(true);
        CloudSettingsStatus.Text = "กำลังโหลดรายชื่อโมเดล…";
        try
        {
            var key = string.IsNullOrWhiteSpace(CloudKeyInput.Text) ? _translationStore.ReadKey() : CloudKeyInput.Text.Trim();
            var models = await _cloud.ListModelsAsync(key ?? "", cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!TranslationPrompt.IsVisible || _closed) return;
            var selected = CloudModelInput.SelectedItem as string;
            _cloudModels = models;
            CloudModelInput.ItemsSource = models;
            CloudModelInput.SelectedItem = selected is not null && models.Contains(selected, StringComparer.Ordinal) ? selected : null;
            CloudSettingsStatus.Text = models.Length == 0 ? "บริการไม่ส่งรายชื่อโมเดล · ลองโหลดใหม่ภายหลัง" : "เลือกโมเดลแล้วบันทึก · รายชื่อนี้ยังไม่ใช่การทดสอบแปล";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is TranslationException || IsSettingsError(ex)) { CloudSettingsStatus.Text = SafeSettingsMessage(ex); }
        finally { _settingsCancellation = null; if (!_closed) SetSettingsBusy(false); }
    }

    private async void SaveCloudSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (_settingsCancellation is not null || _settingsSaving) return;
        if (CloudModelInput.SelectedItem is not string model || CloudLanguageInput.SelectedItem is not LanguageChoice language)
        { CloudSettingsStatus.Text = "กรุณาเลือกโมเดลและภาษาแปล"; return; }
        _settingsSaving = true;
        SetSettingsBusy(true);
        try
        {
            if (string.IsNullOrWhiteSpace(CloudKeyInput.Text) && string.IsNullOrWhiteSpace(_translationStore.ReadKey()))
                throw new TranslationException("กรุณาใส่ API key ของ Ollama Cloud");
            var preferences = new TranslationPreferences(model, language.Code);
            await _translationStore.SaveAsync(preferences, CloudKeyInput.Text);
            _translationPreferences = preferences;
            _translationSettingsError = null;
            RefreshTranslationPreferences();
            HideTranslationSettings();
            StatusText.Text = "บันทึกการตั้งค่าการแปลแล้ว · เลือกกรอบและใส่ต้นฉบับเพื่อแปล";
        }
        catch (Exception ex) when (ex is TranslationException || IsSettingsError(ex)) { CloudSettingsStatus.Text = SafeSettingsMessage(ex); }
        finally { _settingsSaving = false; if (!_closed) { SetSettingsBusy(false); RefreshTranslationState(); } }
    }

    private void SetSettingsBusy(bool busy)
    {
        LoadCloudModelsButton.IsEnabled = SaveCloudSettingsButton.IsEnabled = CloudKeyInput.IsEnabled =
            CloudModelInput.IsEnabled = CloudLanguageInput.IsEnabled = DeleteCloudKeyButton.IsEnabled = !busy;
        CancelCloudSettingsButton.IsEnabled = !_settingsSaving;
        if (!busy && TranslationPrompt.IsVisible)
        {
            try { UpdateKeyState(); } catch (Exception ex) when (IsSettingsError(ex)) { }
        }
    }

    private void CancelCloudSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (_settingsSaving) return;
        _settingsCancellation?.Cancel();
        HideTranslationSettings();
    }

    private void HideTranslationSettings()
    {
        CloudKeyInput.Text = "";
        TranslationPrompt.IsVisible = false;
        WorkspaceSurface.IsEnabled = true;
        if (_settingsPreviousFocus?.Focus() != true) Canvas.Focus();
        RefreshTranslationPreferences();
        RefreshTranslationState();
    }

    private void DeleteCloudKeyClicked(object? sender, RoutedEventArgs e)
    {
        try { _translationStore.DeleteKey(); CloudKeyInput.Text = ""; UpdateKeyState(); CloudSettingsStatus.Text = "ลบ API key ที่บันทึกไว้แล้ว"; }
        catch (Exception ex) when (IsSettingsError(ex)) { CloudSettingsStatus.Text = SafeSettingsMessage(ex); }
    }

    private async void TranslateClicked(object? sender, RoutedEventArgs e) => await TranslateSelectedAsync();

    public async Task TranslateSelectedAsync(CancellationToken cancellationToken = default)
    {
        if (IsProcessing || _detectionTarget is not null || _cleanTarget is not null || _reviewOcrTarget is not null || _settingsSaving || _fileOperation || _importing || _closed || ClosePrompt.IsVisible || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || OcrPrompt.IsVisible) return;
        CommitPendingEdits();
        var target = Document.CaptureTranslationTarget();
        if (target is null) { TranslationStatus.Text = "เลือกกรอบต้นฉบับหรือข้อความ แล้วใส่ต้นฉบับก่อนแปล"; return; }
        var pageTarget = PageTranslation.Capture(Document.DocumentId, Document.Pages, target.PageId, target.RegionId ?? target.TextId);
        var owner = Document.Story;
        var preferences = _translationPreferences;
        var reference = PageTranslation.Reference(Document.Pages, owner, target.PageId, preferences.Language);
        string? key;
        try { key = _translationStore.ReadKey(); }
        catch (Exception ex) when (IsSettingsError(ex)) { ShowTranslationError(SafeSettingsMessage(ex)); return; }
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(_translationPreferences.Model) || _translationSettingsError is not null)
        { TranslationSettingsClicked(null, new RoutedEventArgs()); return; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _translationCancellation = cancellation;
        void CancelRemovedPage() { if (Document.Story.Accumulate != owner.Accumulate || !Document.IsCurrentPageTranslation(pageTarget, owner.Accumulate)) cancellation.Cancel(); }
        Document.Changed += CancelRemovedPage;
        ImportReport.IsVisible = false;
        ImportProgress.IsVisible = true;
        TranslationStatus.Text = "กำลังแปลข้อความที่เลือก · แก้งานหรือเปลี่ยนหน้าได้";
        RefreshTranslationState();
        try
        {
            var chunk = PageTranslation.Chunks(pageTarget.Frames).Single();
            var result = await _cloud.TranslateAsync(key, preferences.Model, chunk, preferences.Language, reference, false, cancellation.Token);
            if (Canvas.IsEditingSelection)
            {
                TranslationStatus.Text = "ได้รับผลแปลแล้ว · รอให้ปล่อยกรอบก่อนใช้ผล";
                await WaitForEditGestureAsync(cancellation.Token);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed || target.DocumentId != Document.DocumentId) return;
            if (ApplyPageTranslation(pageTarget, result, reference, preferences.Language, false, out var overflows))
                TranslationStatus.Text = overflows ? "แปลแล้ว · ข้อความยังล้นกรอบ · ขยายกรอบคำแปลหรือปรับขนาดอักษรก่อนส่งออก"
                    : "แปลแล้ว · แก้คำแปลได้ · Ctrl+Z เพื่อเลิกทำ";
            else TranslationStatus.Text = "ไม่ได้ใช้ผลแปล · ข้อความต้นทางเปลี่ยนไปแล้ว งานที่แก้ไว้ยังอยู่";
        }
        catch (OperationCanceledException)
        { if (!_closed && target.DocumentId == Document.DocumentId) TranslationStatus.Text = "ยกเลิกการแปลแล้ว · งานเดิมยังอยู่"; }
        catch (Exception ex) when (ex is TranslationException or InvalidDataException)
        { if (!_closed && target.DocumentId == Document.DocumentId) ShowTranslationError(ex.Message); }
        finally
        {
            Document.Changed -= CancelRemovedPage;
            _translationCancellation = null;
            if (!_closed)
            {
                ImportProgress.IsVisible = _fileOperation || _importing;
                RefreshTranslationState();
            }
        }
    }

    private void ShowTranslationError(string message)
    {
        ImportErrors.Text = message;
        ImportReport.IsVisible = true;
        TranslationStatus.Text = "แปลไม่สำเร็จ · งานเดิมยังอยู่";
    }
    private async Task WaitForEditGestureAsync(CancellationToken cancellationToken)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ended() => finished.TrySetResult();
        Canvas.EditGestureEnded += Ended;
        try
        {
            using var registration = cancellationToken.Register(() => finished.TrySetCanceled(cancellationToken));
            await finished.Task;
        }
        finally { Canvas.EditGestureEnded -= Ended; }
    }
    private void CancelTranslationClicked(object? sender, RoutedEventArgs e) { CancelTranslation(); CancelOcr(); _cleanCancellation?.Cancel(); _cleanBatchCancellation?.Cancel(); _detectionCancellation?.Cancel(); _fitCancellation?.Cancel(); }
    private void CancelTranslation() { _translationCancellation?.Cancel(); _batchCancellation?.Cancel(); }
    private static bool IsSettingsError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or Win32Exception or NotSupportedException;
    private static string SafeSettingsMessage(Exception ex) => ex is TranslationException ? ex.Message : "อ่านหรือบันทึกการตั้งค่าไม่สำเร็จ · ตรวจสิทธิ์ไฟล์และ Windows Credential Manager";
}
