using System.ComponentModel;
using System.Text.Json;
using Avalonia.Controls;
using Moxzk.Desktop.Editing;
using Avalonia.Interactivity;
using Avalonia.Input;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private static readonly HttpClient CloudHttp = GoogleApiClient.CreateHttpClient();
    private readonly TranslationSettingsStore _translationStore;
    private readonly GoogleApiClient _cloud;
    private TranslationPreferences _translationPreferences = new();
    private string? _translationSettingsError;
    private string[] _cloudModels = [];
    private CancellationTokenSource? _translationCancellation, _settingsCancellation;
    private bool _settingsSaving;
    private Control? _settingsPreviousFocus;
    private sealed record LanguageChoice(string Code, string Label)
    { public override string ToString() => Label; }
    private static readonly LanguageChoice[] LanguageChoices = [new("th", "ไทย"), new("en", "อังกฤษ"),
        new("ja", "ญี่ปุ่น"), new("zh", "จีน"), new("ko", "เกาหลี")];
    private void InitializeTranslation()
    {
        try { SetApplicationPreferences(_translationStore.LoadApplication()); _translationPreferences = _applicationPreferences.Google; }
        catch (Exception ex) when (IsSettingsError(ex)) { _translationSettingsError = "อ่านการตั้งค่าเดิมไม่ได้ · ตั้งค่าและบันทึกใหม่ได้"; }
        Processing.Gpu.GpuAcceleration.SetPreference(_applicationPreferences.GpuEnabled);
        CloudLanguageInput.ItemsSource = LanguageChoices;
        RefreshTranslationPreferences();
        ModelPicker.SelectionChanged += CloudModelChanged;
        CloudModelInput.SelectionChanged += (_, _) =>
        {
            if (CloudModelInput.SelectedItem is string model)
            {
                UpdateThinkingChoices(model, (CloudThinkingInput.SelectedItem as ThinkingChoice)?.Level ?? _translationPreferences.ThinkingLevel);
                _applicationSettingsWindow?.UpdateReadingLevels(model);
            }
        };
    }

    private void RefreshTranslationPreferences()
    {
        ModelPicker.ItemsSource = _cloudModels.Concat(string.IsNullOrEmpty(_translationPreferences.Model) ? [] : new[] { _translationPreferences.Model }).Distinct(StringComparer.Ordinal).ToArray();
        ModelPicker.SelectedItem = _translationPreferences.Model;
        var outputLanguage = LanguageChoices.First(l => l.Code == _translationPreferences.Language);
        SourceLanguageSummary.Text = $"อัตโนมัติ → {outputLanguage}";
        RefreshActiveGoogleProfile();
        RefreshDualSystemControls();
    }

    private void RefreshTranslationState()
    {
        var busy = IsProcessing;
        if (_applicationSettingsWindow is { IsVisible: true } settings) settings.SetProcessing(busy);
        RetranslateFrameButton.IsEnabled = TranslateButton.IsEnabled = IsGoogleApiEnabled && !busy && _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null && !_settingsSaving && !_fileOperation && !_importing && !ClosePrompt.IsVisible && Document.CaptureTranslationTarget() is not null;
        ToolTip.SetTip(TranslateButton, IsGoogleApiEnabled
            ? "แปลต้นฉบับที่เลือก"
            : "ปิด Google Gemini API อยู่ · เปิดใช้ที่แถบด้านบนหรือในการตั้งค่าก่อน");
        CancelProcessingButton.IsEnabled = busy;
        TranslationSettingsButton.IsEnabled = !_settingsSaving && !_fileOperation && !_importing && !ClosePrompt.IsVisible;
        AppSettingsButton.IsEnabled = TranslationSettingsButton.IsEnabled;
        GoogleProfileButton.IsEnabled = TranslationSettingsButton.IsEnabled;
        McpToggleButton.IsEnabled = TranslationSettingsButton.IsEnabled;
        GoogleApiToggleButton.IsEnabled = TranslationSettingsButton.IsEnabled;
        ModelPicker.IsEnabled = IsGoogleApiEnabled && TranslationSettingsButton.IsEnabled && ModelPicker.ItemCount > 0;
        RefreshOcrState();
        RefreshCleanState();
        RefreshPageCommands();
        RefreshBatchState();
        RefreshDetectionState();
        RefreshWorkflowState();
        RefreshAutomation();
        RefreshGuidedWorkflow();
    }

    private async void CloudModelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_settingsSaving || ModelPicker.SelectedItem is not string model || model == _translationPreferences.Model) return;
        _settingsSaving = true;
        RefreshTranslationState();
        try
        {
            var levels = GoogleApiClient.ThinkingLevels(model);
            var level = levels.Contains(_translationPreferences.ThinkingLevel) ? _translationPreferences.ThinkingLevel : levels.Contains("low") ? "low" : "default";
            var next = _translationPreferences with { Model = model, ThinkingLevel = level };
            await _translationStore.SaveAsync(next, null);
            SetApplicationPreferences(_translationStore.LoadApplication());
            if (level != _translationPreferences.ThinkingLevel)
                TranslationStatus.Text = "โมเดลใหม่ไม่รองรับระดับเดิม · ใช้ " + new ThinkingChoice(level);
            _translationPreferences = next;
        }
        catch (Exception ex) when (IsSettingsError(ex)) { ShowTranslationError(SafeSettingsMessage(ex)); }
        finally { RefreshTranslationPreferences(); _settingsSaving = false; RefreshTranslationState(); }
    }

    private void TranslationSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (_detectionTarget is not null || _cleanTarget is not null || _reviewOcrTarget is not null || _settingsSaving || _fileOperation || _importing || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || OcrPrompt.IsVisible) return;
        CommitPendingEdits();
        _settingsPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        ShowSettingsSurface(sender == AppSettingsButton, sender == AppSettingsButton ? null : SettingsWindow.GoogleCategoryIndex);
        GoogleApiEnabledInput.IsChecked = _applicationPreferences.GoogleApiEnabled;
        CloudKeyInput.Text = "";
        CloudModelInput.ItemsSource = _cloudModels.Contains(_translationPreferences.Model, StringComparer.Ordinal)
            ? _cloudModels : _cloudModels.Concat(string.IsNullOrEmpty(_translationPreferences.Model) ? [] : new[] { _translationPreferences.Model }).ToArray();
        CloudModelInput.SelectedItem = _translationPreferences.Model;
        CloudLanguageInput.SelectedItem = LanguageChoices.First(l => l.Code == _translationPreferences.Language);
        UpdateThinkingChoices(CloudModelInput.SelectedItem as string, _translationPreferences.ThinkingLevel);
        CloudSettingsStatus.Text = _translationSettingsError ?? "";
        OpenGoogleProfileDraft();
        TranslationPrompt.IsVisible = true;
        WorkspaceSurface.IsEnabled = false;
        if (_applicationSettingsWindow?.Categories.SelectedIndex == SettingsWindow.GoogleCategoryIndex) CloudProfileInput.Focus();
        else _applicationSettingsWindow?.Categories.Focus();
    }

    private void UpdateKeyState()
    {
        var editable = !IsProcessing && !_settingsSaving && _settingsCancellation is null;
        CloudProfileInput.IsEnabled = CloudProfileName.IsEnabled = TestTextButton.IsEnabled = editable;
        AddGoogleProfileButton.IsEnabled = editable && _googleProfileDrafts.Count < Settings.GoogleApiProfile.MaxProfiles;
        RenameGoogleProfileButton.IsEnabled = CloudKeyInput.IsEnabled = editable && !DraftUsesDevelopmentKey;
        DeleteGoogleProfileButton.IsEnabled = editable && !DraftUsesDevelopmentKey && _googleProfileDrafts.Count > 1;
        var deleting = _deletedKeyProfiles.Contains(_draftGoogleProfileId);
        var keyLength = deleting ? 0 : _translationStore.ReadKey(_draftGoogleProfileId)?.Length ?? 0;
        var saved = keyLength > 0;
        CloudKeyInput.PlaceholderText = saved ? new string(CloudKeyInput.PasswordChar, keyLength) : "วาง Google API key";
        DeleteCloudKeyButton.IsEnabled = editable && saved && !DraftUsesDevelopmentKey;
        CloudKeyState.Text = DraftUsesDevelopmentKey ? "ใช้ API key สำหรับทดสอบ · แก้ในไฟล์ .env แล้วเปิดแอปใหม่"
            : deleting ? "จะลบคีย์เดิมเมื่อบันทึก · วางคีย์ใหม่เพื่อใช้แทนได้"
            : saved ? "มี API key บันทึกไว้ · พิมพ์เพื่อเปลี่ยนคีย์" : "โปรไฟล์นี้ยังไม่มี API key";
    }

    private void UpdateThinkingChoices(string? model, string preferred)
    {
        ThinkingChoice[] choices = model is null ? [] : GoogleApiClient.ThinkingLevels(model).Select(level => new ThinkingChoice(level)).ToArray();
        CloudThinkingInput.ItemsSource = choices;
        CloudThinkingInput.SelectedItem = choices.FirstOrDefault(choice => choice.Level == preferred)
            ?? choices.FirstOrDefault(choice => choice.Level == "low") ?? choices.FirstOrDefault();
        CloudThinkingInput.IsEnabled = model is not null && _settingsCancellation is null && !_settingsSaving;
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
            var key = ReadDraftGoogleKey();
            var models = await _cloud.ListModelsAsync(key ?? "", cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!TranslationPrompt.IsVisible || _closed) return;
            var selected = CloudModelInput.SelectedItem as string;
            _googleModelLists[_draftGoogleProfileId] = models;
            _applicationSettingsWindow?.SetModels(models, selected ?? _translationPreferences.Model);
            CloudModelInput.ItemsSource = models;
            CloudModelInput.SelectedItem = selected is not null && models.Contains(selected, StringComparer.Ordinal) ? selected : null;
            CloudSettingsStatus.Text = models.Length == 0 ? "ไม่พบโมเดลแปลที่รองรับ · ตรวจสิทธิ์ของโปรเจกต์ แล้วลองโหลดใหม่" : "เลือกโมเดลแล้วบันทึก · แนะนำเริ่มทดสอบ gemini-4-hydrogen · รายชื่อไม่ยืนยันสิทธิ์หรือโควตาฟรี";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is TranslationException || IsSettingsError(ex)) {
            if (_closed || cancellation.IsCancellationRequested) return;
            CloudSettingsStatus.Text = SafeSettingsMessage(ex);
            NotifySettings(Controls.ToastActivity.Settings, Controls.ToastKind.Error, "โหลดรายชื่อโมเดล Google ไม่สำเร็จ", details: CloudSettingsStatus.Text);
        }
        finally { _settingsCancellation = null; if (!_closed) SetSettingsBusy(false); }
    }

    private async void SaveCloudSettingsClicked(object? sender, RoutedEventArgs e)
    {
        if (_settingsCancellation is not null || _settingsSaving) return;
        var model = CloudModelInput.SelectedItem as string ?? "";
        var language = CloudLanguageInput.SelectedItem as LanguageChoice ?? LanguageChoices.First(l => l.Code == _translationPreferences.Language);
        var thinking = CloudThinkingInput.SelectedItem as ThinkingChoice ?? new ThinkingChoice("low");
        _settingsSaving = true;
        SetSettingsBusy(true);
        try
        {
            var previousMcp = _applicationPreferences.McpEnabled;
            var previousGoogle = _applicationPreferences.GoogleApiEnabled;
            var preferences = new TranslationPreferences(model, language.Code, thinking.Level);
            var application = ReadGoogleProfileDraft(_applicationSettingsWindow!.ReadDraft(preferences)) with
            {
                GoogleApiEnabled = GoogleApiEnabledInput.IsChecked == true
            };
            await _translationStore.SaveProfilesAsync(application, _googleKeyDrafts, deletedKeys: _deletedKeyProfiles);
            _translationStore.SelectProfileForSession(_draftGoogleProfileId);
            _cloudModels = _googleModelLists.GetValueOrDefault(_draftGoogleProfileId, []);
            SetApplicationPreferences(application); ApplyRecoveryPreferences();
            if (previousGoogle && !application.GoogleApiEnabled || _deletedKeyProfiles.Any(id => !_googleKeyDrafts.ContainsKey(id)))
                CancelRunningGoogleOperations();
            if (application.McpEnabled != previousMcp) OnSetMcpHostEnabled(application.McpEnabled);
            Processing.Gpu.GpuAcceleration.SetPreference(application.GpuEnabled);
            _translationPreferences = preferences;
            _translationSettingsError = null;
            RefreshTranslationPreferences();
            HideTranslationSettings();
            Notify(Controls.ToastActivity.Settings, Controls.ToastKind.Success, "บันทึกการตั้งค่าแล้ว");
        }
        catch (Exception ex) when (ex is TranslationException || IsSettingsError(ex))
        {
            var message = ex is InvalidDataException ? ex.Message : SafeSettingsMessage(ex);
            CloudSettingsStatus.Text = message;
            NotifySettings(Controls.ToastActivity.Settings, Controls.ToastKind.Error, "บันทึกการตั้งค่าไม่สำเร็จ", details: message);
        }
        finally { _settingsSaving = false; if (!_closed) { SetSettingsBusy(false); RefreshTranslationState(); } }
    }

    private void SetSettingsBusy(bool busy)
    {
        DeleteGoogleProfileButton.IsEnabled = false;
        GoogleApiEnabledInput.IsEnabled = !busy;
        LoadCloudModelsButton.IsEnabled = SaveCloudSettingsButton.IsEnabled = CloudKeyInput.IsEnabled =
            CloudModelInput.IsEnabled = CloudLanguageInput.IsEnabled = DeleteCloudKeyButton.IsEnabled = !busy;
        CloudProfileInput.IsEnabled = CloudProfileName.IsEnabled =
            AddGoogleProfileButton.IsEnabled = RenameGoogleProfileButton.IsEnabled = TestTextButton.IsEnabled = !busy && !IsProcessing;
        CloudThinkingInput.IsEnabled = !busy && CloudModelInput.SelectedItem is string;
        _applicationSettingsWindow?.SetBusy(busy, IsProcessing);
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
        CloudKeyDeleteConfirmation.IsVisible = false;
        CloudKeyInput.Text = "";
        _googleKeyDrafts.Clear();
        _deletedKeyProfiles.Clear();
        TranslationPrompt.IsVisible = false;
        _applicationSettingsWindow?.Hide();
        WorkspaceSurface.IsEnabled = true;
        if (_settingsPreviousFocus?.Focus() != true) Canvas.Focus();
        RefreshTranslationPreferences();
        RefreshTranslationState();
    }

    private void DeleteCloudKeyClicked(object? sender, RoutedEventArgs e)
    {
        if (!DeleteCloudKeyButton.IsEnabled) return;
        var profile = _googleProfileDrafts.Single(item => item.Id == _draftGoogleProfileId);
        CloudKeyDeleteQuestion.Text = $"ลบ API key ที่บันทึกไว้ของโปรไฟล์ “{profile.Name}” เมื่อกดบันทึกหรือไม่?";
        CloudKeyDeleteConfirmation.IsVisible = true;
        CancelCloudKeyDeleteButton.Focus();
    }

    private void CancelCloudKeyDeleteClicked(object? sender, RoutedEventArgs e)
    {
        CloudKeyDeleteConfirmation.IsVisible = false;
        DeleteCloudKeyButton.Focus();
    }

    private void ConfirmCloudKeyDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (!CloudKeyDeleteConfirmation.IsVisible || !DeleteCloudKeyButton.IsEnabled) return;
        CloudKeyDeleteConfirmation.IsVisible = false;
        _deletedKeyProfiles.Add(_draftGoogleProfileId);
        _googleKeyDrafts.Remove(_draftGoogleProfileId);
        CloudKeyInput.Text = "";
        UpdateKeyState();
        CloudKeyInput.Focus();
        CloudSettingsStatus.Text = "";
    }

    private void KeepTranslationClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        Document.KeepTranslation();
    }

    private async void TranslateClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        if (Document.SelectedTranslationChanged)
        {
            var target = Document.CaptureTranslationTarget();
            if (target is null || !await ConfirmWorkspaceActionAsync("แปลใหม่เฉพาะกรอบนี้",
                "ส่งข้อมูลตามการตั้งค่า Google และแทนที่คำแปลเฉพาะกรอบที่เลือก โดยคงตำแหน่งและรูปแบบเดิม", "แปลและแทนที่") ||
                target != Document.CaptureTranslationTarget() || !Document.SelectedTranslationChanged) return;
        }
        await TranslateSelectedAsync();
    }

    public async Task TranslateSelectedAsync(CancellationToken cancellationToken = default)
    {
        if (IsProcessing || _detectionTarget is not null || _cleanTarget is not null || _reviewOcrTarget is not null || _settingsSaving || _fileOperation || _importing || _closed || ClosePrompt.IsVisible || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || OcrPrompt.IsVisible) return;
        if (!IsGoogleApiEnabled)
        {
            Notify(Controls.ToastActivity.Translate, Controls.ToastKind.Information, "ปิด Google Gemini API อยู่", "เปิดใช้ Google Gemini API ที่แถบด้านบนหรือในการตั้งค่าก่อน");
            return;
        }
        CommitPendingEdits();
        var target = Document.CaptureTranslationTarget();
        if (target is null) { Notify(Controls.ToastActivity.Translate, Controls.ToastKind.Information, "ไม่มีกรอบพร้อมแปล", "เลือกกรอบและใส่ต้นฉบับก่อนแปล"); return; }
        var pageTarget = PageTranslation.Capture(Document.DocumentId, Document.Pages, target.PageId, target.RegionId ?? target.TextId);
        var owner = Document.Story;
        var preferences = _translationPreferences;
        var settings = _applicationPreferences;
        var imageMode = GuidedRecipe.Images;
        var inputPage = Document.Pages.First(p => p.Id == target.PageId);
        var imageStamp = imageMode == Processing.ImageInputMode.Page
            ? Imaging.GoogleImageInput.Stamp(inputPage, TranslationVisualRegions(inputPage, pageTarget.Frames), overview: true) : "";
        var reference = PageTranslation.Reference(Document.Pages, owner, target.PageId, preferences.Language);
        string? key;
        try { key = ReadActiveGoogleKey(); }
        catch (Exception ex) when (IsSettingsError(ex)) { ShowTranslationError(SafeSettingsMessage(ex)); return; }
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(_translationPreferences.Model) || _translationSettingsError is not null)
        { TranslationSettingsClicked(null, new RoutedEventArgs()); return; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _translationCancellation = cancellation;
        void CancelRemovedPage() { if (target.TextId is { } tid &&
            Document.Pages.FirstOrDefault(p => p.Id == target.PageId)?.TranslationSources.GetValueOrDefault(tid) != inputPage.TranslationSources.GetValueOrDefault(tid) ||
            Document.Story.Accumulate != owner.Accumulate || !Document.IsCurrentPageTranslation(pageTarget, owner.Accumulate) ||
            imageStamp.Length > 0 && (Document.Pages.FirstOrDefault(p => p.Id == target.PageId) is not { } current ||
                Imaging.GoogleImageInput.Stamp(current, TranslationVisualRegions(current, pageTarget.Frames), overview: true) != imageStamp)) cancellation.Cancel(); }
        Document.Changed += CancelRemovedPage;
        ImportProgress.IsVisible = true;
        TranslationStatus.Text = "กำลังแปลข้อความที่เลือก · แก้งานหรือเปลี่ยนหน้าได้";
        RefreshTranslationState();
        try
        {
            var chunk = PageTranslation.Chunks(pageTarget.Frames).Single();
            var visual = imageMode == Processing.ImageInputMode.Page ? await Imaging.GoogleImageInput.PreparePageAsync(inputPage!, TranslationVisualRegions(inputPage!, chunk),
                settings.ImageRequestMiB, cancellation.Token) : null;
            var result = await _cloud.TranslateAsync(key, preferences.Model, chunk, preferences.Language, reference, false, preferences.ThinkingLevel, cancellation.Token,
                visual, TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
            var appearances = await Imaging.AutomaticLettering.PrepareAsync(inputPage, result.Translations, cancellation.Token,
                settings.DefaultFontFamily, Imaging.McpLettering.ProtectedWords(reference, result.Memory), context: Document.DialogueContext);
            if (Canvas.IsEditingSelection)
            {
                TranslationStatus.Text = "ได้รับผลแปลแล้ว · รอให้ปล่อยกรอบก่อนใช้ผล";
                await WaitForEditGestureAsync(cancellation.Token);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed || target.DocumentId != Document.DocumentId) return;
            if (ApplyPageTranslation(pageTarget, result, reference, preferences.Language, false, settings.DefaultFontFamily, out var overflows, appearances: appearances))
                Notify(Controls.ToastActivity.Translate, overflows ? Controls.ToastKind.Warning : Controls.ToastKind.Success,
                    "แปลข้อความแล้ว", overflows ? "มีข้อความล้นกรอบ" : "Ctrl+Z เพื่อเลิกทำ",
                    overflows ? "เพิ่มความกว้าง/สูงในตำแหน่งและขนาด หรือปรับขนาดอักษรก่อนส่งออก" : null);
            else NotifyObsolete(Controls.ToastActivity.Translate, "ไม่ได้ใช้ผลแปล", "ต้นฉบับเปลี่ยนระหว่างแปล ข้อความที่แก้ไว้ยังอยู่");
        }
        catch (OperationCanceledException)
        {
            if (!_closed && target.DocumentId == Document.DocumentId)
            {
                if (Document.IsCurrentPageTranslation(pageTarget, owner.Accumulate))
                    Notify(Controls.ToastActivity.Translate, Controls.ToastKind.Stopped, "หยุดแปลแล้ว");
                else NotifyObsolete(Controls.ToastActivity.Translate, "ไม่ได้ใช้ผลแปล", "ต้นฉบับหรือกรอบเปลี่ยน ข้อความที่แก้ไว้ยังอยู่");
            }
        }
        catch (Exception ex) when (ex is TranslationException or InvalidDataException)
        { if (!_closed && target.DocumentId == Document.DocumentId) ShowTranslationError(inputPage.Name + " · " + (ex is TranslationException ? ex.Message : FileToastDetails(ex))); }
        finally
        {
            Document.Changed -= CancelRemovedPage;
            _translationCancellation = null;
            if (!_closed)
            {
                if (target.DocumentId == Document.DocumentId) ClearProcessingToastStatus();
                ImportProgress.IsVisible = _fileOperation || _importing;
                RefreshTranslationState();
            }
        }
    }

    private void ShowTranslationError(string message)
    {
        Notify(Controls.ToastActivity.Translate, Controls.ToastKind.Error, "แปลไม่สำเร็จ", "งานเดิมยังอยู่", message);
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
    private void CancelTranslationClicked(object? sender, RoutedEventArgs e) { CancelTranslation(); _detectionBatchCancellation?.Cancel(); CancelOcr(); _cleanCancellation?.Cancel(); _cleanBatchCancellation?.Cancel(); _detectionCancellation?.Cancel(); _fitCancellation?.Cancel(); }
    private void CancelTranslation() { _automationCancellation?.Cancel(); _translationCancellation?.Cancel(); _batchCancellation?.Cancel(); }
    private static bool IsSettingsError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or Win32Exception or NotSupportedException;
    private static string SafeSettingsMessage(Exception ex) => ex is TranslationException ? ex.Message : "อ่านหรือบันทึกการตั้งค่าไม่สำเร็จ · ตรวจสิทธิ์ไฟล์และ Windows Credential Manager";
}
