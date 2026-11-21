using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private async Task<OcrSuggestion> ReadRegionAsync(PageDocument page, SourceRegion region, AppPreferences settings, CancellationToken token)
    {
        if (settings.Workflow.Reader == ReadingEngine.Local) return await LocalOcr.ReadAsync(page, region, token);
        var visual = await GoogleImageInput.PrepareAsync(page, [region], settings.Workflow.ReadOverview, settings.ImageRequestMiB, token);
        var key = _translationStore.ReadKey() ?? throw new TranslationException("ยังไม่มี Google key · เปิด Settings");
        var readings = await _cloud.ReadRegionsAsync(key, settings.EffectiveReadingModel, [region], visual, settings.ReadingThinking, token,
            TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
        var reading = readings.Single();
        return new(reading.Text, visual.Parts.First(p => !p.Overview).Png);
    }

    private async Task TestSettingsAsync(bool image)
    {
        if (_settingsCancellation is not null || IsProcessing) return;
        using var cancellation = new CancellationTokenSource(); _settingsCancellation = cancellation;
        SetSettingsBusy(true); CloudSettingsStatus.Text = "กำลังทดสอบ Google · Cancel หยุดได้ / Testing…";
        try
        {
            var google = new TranslationPreferences(CloudModelInput.SelectedItem as string ?? "",
                (CloudLanguageInput.SelectedItem as LanguageChoice)?.Code ?? "th",
                (CloudThinkingInput.SelectedItem as ThinkingChoice)?.Level ?? "default");
            var settings = _applicationSettingsWindow!.ReadDraft(google); settings.Validate();
            var key = string.IsNullOrWhiteSpace(CloudKeyInput.Text) ? _translationStore.ReadKey() : CloudKeyInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(key)) throw new TranslationException("ใส่ Google key ก่อนทดสอบ / Enter a key first.");
            var started = System.Diagnostics.Stopwatch.StartNew();
            if (image)
            {
                if (Document.SelectedPage is not { } page || Document.SourceOfSelection is not { } region)
                    throw new TranslationException("เลือกกรอบต้นฉบับใน workspace ก่อนเปิด Settings / Select a source region first.");
                var visual = await GoogleImageInput.PrepareAsync(page, [region], settings.Workflow.ReadOverview, settings.ImageRequestMiB, cancellation.Token);
                var result = await _cloud.ReadRegionsAsync(key, settings.EffectiveReadingModel, [region], visual, settings.ReadingThinking, cancellation.Token,
                    TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
                CloudSettingsStatus.Text = $"อ่านภาพสำเร็จ / Image test · {started.Elapsed.TotalSeconds:0.0}s · {result[0].Status}\n{result[0].Text}";
            }
            else
            {
                var id = Guid.NewGuid();
                var frame = new DialogueFrame(id, "Hello, thank you for your help.", "", true, new(Document.DocumentId, Guid.NewGuid(), id, "Hello, thank you for your help.", ""));
                var reference = new TranslationReference(new(), "", [], "", "");
                var result = await _cloud.TranslateAsync(key, google.Model, [frame], google.Language, reference, false, google.ThinkingLevel, cancellation.Token,
                    timeout: TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
                CloudSettingsStatus.Text = $"แปลข้อความสำเร็จ / Text test · {started.Elapsed.TotalSeconds:0.0}s\n{result.Translations[0].Text}";
            }
        }
        catch (OperationCanceledException) { CloudSettingsStatus.Text = "ยกเลิกการทดสอบ / Cancelled"; }
        catch (Exception ex) when (IsSettingsError(ex) || ex is TranslationException or ArgumentException)
        { CloudSettingsStatus.Text = ex is TranslationException ? ex.Message : "ทดสอบไม่สำเร็จ / Test failed"; }
        finally { _settingsCancellation = null; SetSettingsBusy(false); }
    }
}
