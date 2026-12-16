using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Media;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private async Task CheckAutomationCoverageAsync()
    {
        if (IsProcessing || _automationRun is not { } run || _automationWindow is not { } window ||
            window.SelectedJobIndex is var index && (index < 0 || index >= run.Jobs.Count)) return;
        var job = run.Jobs[window.SelectedJobIndex];
        if (job.State != WorkflowJobState.Applied || Document.Pages.FirstOrDefault(p => p.Id == job.PageId) is not { } page) return;
        var settings = run.Settings;
        var key = ReadRunGoogleKey(run) ?? throw new TranslationException("ตั้งคีย์ให้โปรไฟล์ API ของรอบนี้ก่อนตรวจตกหล่น");
        var target = new DetectionTarget(Document.DocumentId, page);
        using var cancellation = new CancellationTokenSource(); _automationCancellation = cancellation;
        void Invalidate() { if (!Document.IsCurrentDetectionTarget(target)) cancellation.Cancel(); }
        Document.Changed += Invalidate; RefreshTranslationState(); window.Hint("กำลังตรวจหน้าต้นฉบับด้วย Google");
        try
        {
            await LocalDetection.EnsureModelAsync(cancellation.Token);
            var detected = await LocalDetection.DetectAsync(page, cancellation.Token);
            var candidates = detected.Take(64).Select(b => b.ToSourceRegion()).ToArray();
            var full = new SourceRegion(Guid.NewGuid(), 0, 0, page.PixelWidth, page.PixelHeight);
            var visual = await GoogleImageInput.PrepareAsync(page, [full], false, settings.ImageRequestMiB, cancellation.Token);
            var result = await _cloud.CheckCoverageAsync(key, settings.EffectiveReadingModel, page, candidates, visual,
                settings.ReadingThinking, TimeSpan.FromSeconds(settings.RequestTimeoutSeconds), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!Document.IsCurrentDetectionTarget(target) || run != _automationRun) return;
            var payload = job.DraftHash.Length > 0 ? LoadAutomationDraft(job) : new WorkflowPayload();
            await SaveAutomationDraftAsync(job, payload with { MissingCandidates = candidates.Where(c => result.CandidateIds.Contains(c.Id)).ToArray(), Unlocated = result.Unlocated });
            await CheckpointAutomationAsync();
        }
        catch (OperationCanceledException) { window.Hint("หยุดตรวจตกหล่นแล้ว"); }
        catch (Exception ex) when (ex is DetectionException or TranslationException or HttpRequestException || IsSettingsError(ex))
        {
            var message = ex switch
            {
                DetectionException or TranslationException => ex.Message,
                HttpRequestException => "ดาวน์โหลดโมเดลตรวจจับไม่สำเร็จ · ตรวจการเชื่อมต่อ",
                _ => FileToastDetails(ex)
            };
            window.Hint(message);
            NotifyWorkflow(run, ToastKind.Error, "ตรวจข้อความตกหล่นไม่สำเร็จ", page.Name, message);
            return;
        }
        finally { Document.Changed -= Invalidate; _automationCancellation = null; RefreshTranslationState(); }
        await ShowAutomationReviewAsync(window.SelectedJobIndex);
        window.Hint("ข้อเสนอจากภาพ · ตรวจตำแหน่งก่อนเพิ่มกรอบ · ไม่รับรองว่าพบครบ");
    }

    private void BuildAutomationCoverageReview(PageDocument page, WorkflowPayload payload)
    {
        var window = _automationWindow!;
        if (payload.MissingCandidates.Length == 0 && payload.Unlocated.Length == 0) return;
        var target = new DetectionTarget(Document.DocumentId, page);
        foreach (var child in window.ReviewBody.Children) child.IsEnabled = false;
        window.ReviewBody.IsEnabled = _automationCancellation is null;
        window.ReviewBody.Children.Add(new TextBlock { Text = "ข้อเสนอข้อความตกหล่น", FontSize = 18 });
        if (payload.MissingCandidates.Length > 0)
        {
            var preview = new DetectionPreview { Height = 240 }; preview.SetPage(page);
            preview.SetCandidates(payload.MissingCandidates.Select(r => (new DetectedRegion(r.X, r.Y, r.Width, r.Height, 1), true)).ToArray(), 0);
            _automationReviewResources.Add(preview); window.ReviewBody.Children.Add(preview);
            var choices = payload.MissingCandidates.Select((r, i) => new CheckBox { Content = $"กรอบที่เสนอ {i + 1}", IsChecked = false }).ToArray();
            foreach (var choice in choices) window.ReviewBody.Children.Add(choice);
            var add = new Button { Content = "เพิ่มกรอบที่เลือก" };
            add.Click += async (_, _) => await AutomationActionAsync(async () =>
            {
                var selected = payload.MissingCandidates.Where((_, i) => choices[i].IsChecked == true).ToImmutableArray();
                if (selected.IsEmpty || !Document.TryAddDetectedRegions(target, selected)) { window.Hint("เลือกและตรวจกรอบ · หากหน้าเปลี่ยนให้ตรวจใหม่"); return; }
                await SaveAutomationDraftAsync(_automationReviewJob!, payload with { MissingCandidates = [] }); await CheckpointAutomationAsync();
                window.Hint("เพิ่มกรอบแล้ว · กลับหน้าทำงานเพื่อตรวจและปรับกรอบ แล้วอ่านต้นฉบับจากกรอบใหม่");
                add.IsEnabled = false;
            });
            window.ReviewBody.Children.Add(add);
        }
        foreach (var note in payload.Unlocated)
            window.ReviewBody.Children.Add(new TextBlock { Text = "ต้องลากกรอบเอง · " + note, TextWrapping = TextWrapping.Wrap });
    }
}
