using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private async Task<OcrSuggestion> ReadRegionAsync(PageDocument page, SourceRegion region, AppPreferences settings, CancellationToken token, bool showEmpty = false)
    {
        if (settings.Workflow.Reader != ReadingEngine.Google)
            return await LocalOcr.ReadLocalAsync(page, region, settings.Workflow.Reader, showEmpty, token);
        var visual = await GoogleImageInput.PrepareAsync(page, [region], settings.Workflow.ReadOverview, settings.ImageRequestMiB, token);
        var key = _translationStore.ReadKey(_translationStore.EffectiveProfileId(settings.ActiveGoogleProfileId))
            ?? throw new TranslationException("ยังไม่มี Google API key · เปิดการตั้งค่าเพื่อเพิ่มคีย์");
        var readings = await _cloud.ReadRegionsAsync(key, settings.EffectiveReadingModel, [region], visual, settings.ReadingThinking, token,
            TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
        var reading = readings.Single();
        return new(reading.Text, visual.Parts.First(p => !p.Overview).Png);
    }

    private async void TestTextSettingsClicked(object? sender, RoutedEventArgs e) => await TestSettingsAsync(image: false);

    private async Task TestSettingsAsync(bool image)
    {
        if (_settingsCancellation is not null || _settingsSaving || IsProcessing) return;
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation;
        SetSettingsBusy(true); CloudSettingsStatus.Text = "กำลังทดสอบ Google · กดยกเลิกเพื่อหยุด";
        try
        {
            var google = new TranslationPreferences(CloudModelInput.SelectedItem as string ?? "",
                (CloudLanguageInput.SelectedItem as LanguageChoice)?.Code ?? "th",
                (CloudThinkingInput.SelectedItem as ThinkingChoice)?.Level ?? "default");
            var settings = _applicationSettingsWindow!.ReadDraft(google); settings.Validate();
            var key = ReadDraftGoogleKey();
            if (string.IsNullOrWhiteSpace(key)) throw new TranslationException("ใส่ Google API key ก่อนทดสอบ");
            var started = System.Diagnostics.Stopwatch.StartNew();
            if (image)
            {
                if (Document.SelectedPage is not { } page || Document.SourceOfSelection is not { } region)
                    throw new TranslationException("เลือกกรอบต้นฉบับบนหน้าทำงานก่อนเปิดการตั้งค่า");
                var visual = await GoogleImageInput.PrepareAsync(page, [region], settings.Workflow.ReadOverview, settings.ImageRequestMiB, cancellation.Token);
                var result = await _cloud.ReadRegionsAsync(key, settings.EffectiveReadingModel, [region], visual, settings.ReadingThinking, cancellation.Token,
                    TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
                CloudSettingsStatus.Text = $"อ่านภาพสำเร็จ · {started.Elapsed.TotalSeconds:0.0} วินาที · {WorkflowWindow.ReadingStatus(result[0].Status)}\n{result[0].Text}";
            }
            else
            {
                var id = Guid.NewGuid();
                var frame = new DialogueFrame(id, "Hello, thank you for your help.", "", true, new(Document.DocumentId, Guid.NewGuid(), id, "Hello, thank you for your help.", ""));
                var reference = new TranslationReference(new(), "", [], "", "");
                var result = await _cloud.TranslateAsync(key, google.Model, [frame], google.Language, reference, false, google.ThinkingLevel, cancellation.Token,
                    timeout: TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
                CloudSettingsStatus.Text = $"แปลข้อความสำเร็จ · {started.Elapsed.TotalSeconds:0.0} วินาที\n{result.Translations[0].Text}";
            }
        }
        catch (OperationCanceledException) { CloudSettingsStatus.Text = "ยกเลิกการทดสอบ"; }
        catch (Exception ex) when (IsSettingsError(ex) || ex is TranslationException or ArgumentException)
        {
            if (_closed || cancellation.IsCancellationRequested) return;
            CloudSettingsStatus.Text = ex switch
            {
                TranslationException or InvalidDataException => ex.Message,
                ArgumentException => "ค่าทดสอบไม่ถูกต้อง · ตรวจโมเดลและตัวเลือกในการตั้งค่า",
                _ => SafeSettingsMessage(ex)
            };
            NotifySettings(Controls.ToastActivity.Settings, Controls.ToastKind.Error,
                image ? "ทดสอบอ่านภาพ Google ไม่สำเร็จ" : "ทดสอบแปลข้อความ Google ไม่สำเร็จ", details: CloudSettingsStatus.Text);
        }
        finally { _settingsCancellation = null; SetSettingsBusy(false); }
    }
}
